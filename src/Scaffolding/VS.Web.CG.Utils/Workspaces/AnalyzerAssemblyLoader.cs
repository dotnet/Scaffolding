// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Utils
{
    /// <summary>
    /// Loads analyzer and source generator assemblies of the scaffolded project.
    /// Each analyzer gets its own load context so analyzer dependencies do not conflict with
    /// the scaffolder's own dependencies, while compiler assemblies are shared with the host.
    /// </summary>
    internal sealed class AnalyzerAssemblyLoader : IAnalyzerAssemblyLoader
    {
        private static readonly StringComparer FilePathComparer =
            Path.DirectorySeparatorChar == '\\' ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal;

        private static readonly HashSet<string> SharedCompilerAssemblies = new(StringComparer.OrdinalIgnoreCase)
        {
            typeof(Compilation).Assembly.GetName().Name,
            typeof(CSharpCompilation).Assembly.GetName().Name,
        };

        private readonly ConcurrentDictionary<string, AnalyzerLoadContext> _contexts =
            new ConcurrentDictionary<string, AnalyzerLoadContext>(FilePathComparer);

        private readonly ConcurrentDictionary<string, ConcurrentDictionary<string, byte>> _dependencyLocations =
            new ConcurrentDictionary<string, ConcurrentDictionary<string, byte>>(StringComparer.OrdinalIgnoreCase);

        // Roslyn swallows generator load/execution failures inside a workspace (CS8784/CS8785 are never part of
        // the compilation's diagnostics), so failures are reported through this callback to keep them visible.
        private readonly Action<string> _reportFailure;
        private readonly ConcurrentDictionary<string, byte> _reportedFailures =
            new ConcurrentDictionary<string, byte>(StringComparer.Ordinal);

        public AnalyzerAssemblyLoader(Action<string> reportFailure = null)
        {
            _reportFailure = reportFailure;
        }

        private void ReportFailure(string message)
        {
            if (_reportFailure != null && _reportedFailures.TryAdd(message, 0))
            {
                _reportFailure(message);
            }
        }

        public void AddDependencyLocation(string fullPath)
        {
            if (string.IsNullOrWhiteSpace(fullPath))
            {
                throw new ArgumentException("An analyzer dependency path is required.", nameof(fullPath));
            }

            var dependencyPath = Path.GetFullPath(fullPath);
            var assemblyName = Path.GetFileNameWithoutExtension(dependencyPath);
            var locations = _dependencyLocations.GetOrAdd(
                assemblyName,
                _ => new ConcurrentDictionary<string, byte>(FilePathComparer));
            locations.TryAdd(dependencyPath, 0);
        }

        public Assembly LoadFromPath(string fullPath)
        {
            var analyzerPath = Path.GetFullPath(fullPath);
            AddDependencyLocation(analyzerPath);
            var context = _contexts.GetOrAdd(analyzerPath, path => new AnalyzerLoadContext(this, path));

            try
            {
                return context.LoadFromAssemblyPath(analyzerPath);
            }
            catch (Exception ex) when (ex is FileNotFoundException || ex is FileLoadException || ex is BadImageFormatException)
            {
                var message = $"Unable to load source generator '{analyzerPath}': {ex.Message}";
                ReportFailure(message);
                throw new InvalidOperationException(message, ex);
            }
        }

        private Assembly ResolveDependency(AssemblyName requestedName, string analyzerPath, AnalyzerLoadContext loadContext)
        {
            var dependencyName = requestedName.Name;
            if (string.IsNullOrEmpty(dependencyName))
            {
                return null;
            }

            if (SharedCompilerAssemblies.Contains(dependencyName))
            {
                try
                {
                    return AssemblyLoadContext.Default.LoadFromAssemblyName(requestedName);
                }
                catch (Exception ex) when (ex is FileNotFoundException || ex is FileLoadException || ex is BadImageFormatException)
                {
                    var message = $"Could not load compiler dependency '{requestedName.FullName}' required by source generator '{analyzerPath}': {ex.Message}";
                    ReportFailure(message);
                    throw new FileLoadException(message, dependencyName + ".dll", ex);
                }
            }

            var analyzerDirectory = Path.GetDirectoryName(analyzerPath);
            var localCandidate = Path.Combine(analyzerDirectory, dependencyName + ".dll");
            var candidatePaths = new HashSet<string>(FilePathComparer);
            if (File.Exists(localCandidate))
            {
                candidatePaths.Add(localCandidate);
            }

            if (_dependencyLocations.TryGetValue(dependencyName, out var registeredLocations))
            {
                foreach (var path in registeredLocations.Keys)
                {
                    if (File.Exists(path))
                    {
                        candidatePaths.Add(path);
                    }
                }
            }

            string bestPath = null;
            AssemblyName bestName = null;
            // Version matching can replace the local candidate, but an identity tie cannot.
            foreach (var candidatePath in candidatePaths
                .OrderByDescending(path => FilePathComparer.Equals(path, localCandidate))
                .ThenBy(path => path, FilePathComparer))
            {
                AssemblyName candidateName;
                try
                {
                    candidateName = AssemblyName.GetAssemblyName(candidatePath);
                }
                catch (BadImageFormatException)
                {
                    continue;
                }
                catch (FileNotFoundException)
                {
                    continue;
                }
                catch (FileLoadException)
                {
                    continue;
                }

                if (!IsCompatibleAssembly(requestedName, candidateName))
                {
                    continue;
                }

                if (bestName is null || IsBetterMatch(requestedName, candidateName, bestName))
                {
                    bestPath = candidatePath;
                    bestName = candidateName;
                }
            }

            if (bestPath != null)
            {
                try
                {
                    return loadContext.LoadFromAssemblyPath(bestPath);
                }
                catch (Exception ex) when (ex is FileNotFoundException || ex is FileLoadException || ex is BadImageFormatException)
                {
                    var message = $"Unable to load dependency '{requestedName.FullName}' for source generator '{analyzerPath}' from '{bestPath}': {ex.Message}";
                    ReportFailure(message);
                    throw new FileLoadException(message, bestPath, ex);
                }
            }

            try
            {
                return AssemblyLoadContext.Default.LoadFromAssemblyName(requestedName);
            }
            catch (FileNotFoundException ex)
            {
                var message = $"Could not resolve dependency '{requestedName.FullName}' for source generator '{analyzerPath}'.";
                ReportFailure(message);
                throw new FileNotFoundException(message, dependencyName + ".dll", ex);
            }
            catch (FileLoadException ex)
            {
                var message = $"Unable to resolve dependency '{requestedName.FullName}' for source generator '{analyzerPath}': {ex.Message}";
                ReportFailure(message);
                throw new FileLoadException(message, dependencyName + ".dll", ex);
            }
        }

        private static bool IsCompatibleAssembly(AssemblyName requestedName, AssemblyName candidateName)
        {
            if (!string.Equals(requestedName.Name, candidateName.Name, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (requestedName.Version != null &&
                (candidateName.Version == null || candidateName.Version < requestedName.Version))
            {
                return false;
            }

            if (!string.Equals(requestedName.CultureName ?? string.Empty, candidateName.CultureName ?? string.Empty, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            var requestedToken = requestedName.GetPublicKeyToken() ?? Array.Empty<byte>();
            var candidateToken = candidateName.GetPublicKeyToken() ?? Array.Empty<byte>();
            if (requestedToken.Length != candidateToken.Length)
            {
                return false;
            }

            for (var index = 0; index < requestedToken.Length; index++)
            {
                if (requestedToken[index] != candidateToken[index])
                {
                    return false;
                }
            }

            return true;
        }

        private static bool IsBetterMatch(AssemblyName requestedName, AssemblyName candidateName, AssemblyName currentBestName)
        {
            var requestedVersion = requestedName.Version;
            var candidateVersion = candidateName.Version;
            var bestVersion = currentBestName.Version;

            if (candidateVersion == requestedVersion && bestVersion != requestedVersion)
            {
                return true;
            }

            if (bestVersion == requestedVersion && candidateVersion != requestedVersion)
            {
                return false;
            }

            if (candidateVersion == null)
            {
                return false;
            }

            return bestVersion == null || candidateVersion > bestVersion;
        }

        private sealed class AnalyzerLoadContext : AssemblyLoadContext
        {
            private readonly AnalyzerAssemblyLoader _loader;
            private readonly string _analyzerPath;

            public AnalyzerLoadContext(AnalyzerAssemblyLoader loader, string analyzerPath)
                : base(name: $"ScaffoldingAnalyzer:{analyzerPath}")
            {
                _loader = loader;
                _analyzerPath = analyzerPath;
            }

            protected override Assembly Load(AssemblyName assemblyName)
            {
                return _loader.ResolveDependency(assemblyName, _analyzerPath, this);
            }
        }
    }
}
