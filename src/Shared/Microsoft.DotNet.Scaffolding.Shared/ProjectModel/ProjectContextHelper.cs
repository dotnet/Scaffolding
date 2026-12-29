// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGeneration.Utils;

namespace Microsoft.DotNet.Scaffolding.Shared
{
    public static class ProjectContextHelper
    {
        private const string EntityFrameworkCore = "Microsoft.EntityFrameworkCore";
        private const string AspNetCoreIdentity = "Microsoft.AspNetCore.Identity";

        private const string TargetsProperty = "targets";
        private const string PackageFoldersProperty = "packageFolders";
        private const string DependencyProperty = "dependencies";
        private const string TypeProperty = "type";

        internal static IEnumerable<DependencyDescription> GetPackageDependencies(string projectAssetsFile, string tfm, string tfmMoniker)
        {
            Requires.NotNullOrEmpty(projectAssetsFile, nameof(projectAssetsFile));
            Requires.NotNullOrEmpty(tfm, nameof(tfm));
            if (!File.Exists(projectAssetsFile))
            {
                throw new InvalidOperationException(string.Format(MessageStrings.ProjectAssetsFileNotFound, projectAssetsFile));
            }

            var targetFramework = tfm;
            var targetFrameworkMoniker = tfmMoniker;
            if (string.IsNullOrEmpty(targetFrameworkMoniker))
            {
                // Visual Studio can send the framework moniker in place of the short TFM.
                targetFrameworkMoniker = tfm;
                targetFramework = ProjectModelHelper.GetShortTfm(tfm) ?? tfm;
            }

            var legacyTargetFramework = targetFramework;
            if (legacyTargetFramework.EndsWith("-windows", StringComparison.OrdinalIgnoreCase))
            {
                legacyTargetFramework = $"{legacyTargetFramework}7.0";
            }

            try
            {
                using var document = JsonDocument.Parse(File.ReadAllText(projectAssetsFile));
                var root = document.RootElement;
                if (root.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty(TargetsProperty, out var targets) || targets.ValueKind != JsonValueKind.Object ||
                    !root.TryGetProperty(PackageFoldersProperty, out var packageFolders) || packageFolders.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException(string.Format(MessageStrings.InvalidProjectAssetsFile, projectAssetsFile));
                }

                if (!targets.TryGetProperty(targetFramework, out var packages) &&
                    !targets.TryGetProperty(legacyTargetFramework, out packages) &&
                    !targets.TryGetProperty(targetFrameworkMoniker, out packages))
                {
                    throw new InvalidOperationException(string.Format(MessageStrings.ProjectAssetsTargetNotFound, projectAssetsFile, tfm));
                }

                if (packages.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidOperationException(string.Format(MessageStrings.InvalidProjectAssetsFile, projectAssetsFile));
                }

                root.TryGetProperty("libraries", out var libraries);
                if (libraries.ValueKind != JsonValueKind.Undefined && libraries.ValueKind != JsonValueKind.Object)
                {
                    throw new JsonException();
                }

                return DeserializePackages(packages, packageFolders, targetFrameworkMoniker, libraries);
            }
            catch (JsonException ex)
            {
                throw new InvalidOperationException(string.Format(MessageStrings.InvalidProjectAssetsFile, projectAssetsFile), ex);
            }
        }

        internal static IEnumerable<ResolvedReference> GetScaffoldingAssemblies(
            IEnumerable<DependencyDescription> dependencies,
            IEnumerable<ResolvedReference> existingReferences = null)
        {
            var compilationAssemblies = new List<ResolvedReference>();
            var existingAssemblyNames = new HashSet<string>(
                (existingReferences ?? Array.Empty<ResolvedReference>())
                    .Where(reference => File.Exists(reference.ResolvedPath))
                    .Select(reference => GetAssemblyName(reference.Name)),
                StringComparer.OrdinalIgnoreCase);
            foreach (var item in dependencies)
            {
                if (item.Type == DependencyType.Package &&
                    (item.Name.ContainsIgnoreCase(EntityFrameworkCore) || item.Name.ContainsIgnoreCase(AspNetCoreIdentity)))
                {
                    var requiredAssemblyPaths = item.CompilationAssemblyPaths
                        .Where(path => !existingAssemblyNames.Contains(GetAssemblyName(path)))
                        .ToArray();
                    if (item.CompilationAssemblyPaths.Count > 0 && requiredAssemblyPaths.Length == 0)
                    {
                        continue;
                    }

                    if (!item.Resolved || string.IsNullOrEmpty(item.Path))
                    {
                        throw new InvalidOperationException(string.Format(MessageStrings.ScaffoldingPackageNotFound, item.Name, item.Version));
                    }

                    foreach (var assemblyPath in requiredAssemblyPaths)
                    {
                        if (!File.Exists(assemblyPath))
                        {
                            throw new InvalidOperationException(string.Format(MessageStrings.ScaffoldingAssemblyNotFound, assemblyPath, item.Name, item.Version));
                        }

                        compilationAssemblies.Add(new ResolvedReference(Path.GetFileName(assemblyPath), assemblyPath));
                    }
                }
            }
            return compilationAssemblies;
        }

        internal static string GetAssemblyName(string name)
        {
            var extension = Path.GetExtension(name);
            return string.Equals(extension, ".dll", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(extension, ".exe", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(name)
                : Path.GetFileName(name);
        }

        internal static string GetPath(string nugetPath, Tuple<string, string> nameAndVersion)
        {
            string path = string.Empty;
            if (!string.IsNullOrEmpty(nugetPath) && !string.IsNullOrEmpty(nameAndVersion.Item1) && !string.IsNullOrEmpty(nameAndVersion.Item2))
            {
                path = Path.Combine(nugetPath, nameAndVersion.Item1, nameAndVersion.Item2);
                if (!Directory.Exists(path))
                {
                    path = Path.Combine(nugetPath, nameAndVersion.Item1.ToLowerInvariant(), nameAndVersion.Item2);
                    if (!Directory.Exists(path))
                    {
                        path = Path.Combine(nugetPath, nameAndVersion.Item1.ToLowerInvariant(), nameAndVersion.Item2.ToLowerInvariant());
                    }
                }
            }

            return path;
        }

        internal static Tuple<string, string> GetName(string fullName)
        {
            Tuple<string, string> nameAndVersion = null;
            if (!string.IsNullOrEmpty(fullName))
            {
                string[] splitName = fullName.Split('/');
                if (splitName.Length > 1)
                {
                    nameAndVersion = new Tuple<string, string>(splitName[0], splitName[1]);
                }
            }
            return nameAndVersion;
        }

        internal static IList<DependencyDescription> DeserializePackages(
            JsonElement packages, JsonElement packageFolderPath, string targetFrameworkMoniker, JsonElement libraries = default)
        {
            IList<DependencyDescription> packageDependencies = new List<DependencyDescription>();
            var packagesEnumerator = packages.EnumerateObject();
            //populate are our own List<DependencyDescription> of all the dependencies we find.
            foreach (var package in packagesEnumerator)
            {
                var fullName = package.Name;
                if (package.Value.ValueKind != JsonValueKind.Object ||
                    !package.Value.TryGetProperty(TypeProperty, out var type) || type.ValueKind != JsonValueKind.String)
                {
                    throw new JsonException();
                }

                if (!string.IsNullOrEmpty(fullName))
                {
                    //fullName is in the format {Package Name}/{Version} for example "System.Text.MoreText/2.1.1" Split into tuple.
                    Tuple<string, string> nameAndVersion = GetName(fullName);
                    if (nameAndVersion != null)
                    {
                        var dependencyTypeValue = type.ToString();
                        var DependencyTypeEnum = DependencyType.Unknown;
                        if (Enum.TryParse<DependencyType>(dependencyTypeValue, true, out var dependencyType))
                        {
                            DependencyTypeEnum = dependencyType;
                        }

                        var packagePath = string.Empty;
                        if (DependencyTypeEnum == DependencyType.Package)
                        {
                            string libraryPath = null;
                            if (libraries.ValueKind == JsonValueKind.Object &&
                                libraries.TryGetProperty(fullName, out var library))
                            {
                                if (library.ValueKind != JsonValueKind.Object)
                                {
                                    throw new JsonException();
                                }
                                if (library.TryGetProperty("path", out var path))
                                {
                                    if (path.ValueKind != JsonValueKind.String)
                                    {
                                        throw new JsonException();
                                    }
                                    libraryPath = path.GetString();
                                }
                            }
                            foreach (var folder in packageFolderPath.EnumerateObject())
                            {
                                var candidate = string.IsNullOrEmpty(libraryPath)
                                    ? GetPath(folder.Name, nameAndVersion)
                                    : Path.Combine(folder.Name, libraryPath.Replace('/', Path.DirectorySeparatorChar));
                                if (Directory.Exists(candidate))
                                {
                                    packagePath = candidate;
                                    break;
                                }
                            }
                        }

                        DependencyDescription dependency = new DependencyDescription(nameAndVersion.Item1,
                                                                                        nameAndVersion.Item2,
                                                                                        packagePath,
                                                                                        targetFrameworkMoniker,
                                                                                        DependencyTypeEnum,
                                                                                        DependencyTypeEnum != DependencyType.Package || !string.IsNullOrEmpty(packagePath));
                        var compileAssets = GetAssemblyAssets(package.Value, "compile").ToArray();
                        // Design-time packages can expose assemblies only as runtime assets.
                        var assemblyAssets = compileAssets.Length > 0 ? compileAssets : GetAssemblyAssets(package.Value, "runtime");
                        dependency.CompilationAssemblyPaths = assemblyAssets
                            .Select(asset => Path.Combine(packagePath, asset.Replace('/', Path.DirectorySeparatorChar)))
                            .ToArray();
                        if (package.Value.TryGetProperty(DependencyProperty, out var dependencies))
                        {
                            if (dependencies.ValueKind != JsonValueKind.Object)
                            {
                                throw new JsonException();
                            }
                            var dependenciesList = dependencies.EnumerateObject();
                            //Add all transitive dependencies
                            foreach (var dep in dependenciesList)
                            {
                                if (!string.IsNullOrEmpty(dep.Name))
                                {
                                    Dependency transitiveDependency = new Dependency(dep.Name, dep.Value.ToString());
                                    dependency.AddDependency(transitiveDependency);
                                }
                            }
                        }
                        packageDependencies.Add(dependency);
                    }
                }
            }

            return packageDependencies;
        }

        private static IEnumerable<string> GetAssemblyAssets(JsonElement package, string propertyName)
        {
            if (!package.TryGetProperty(propertyName, out var assets))
            {
                return Array.Empty<string>();
            }

            if (assets.ValueKind != JsonValueKind.Object)
            {
                throw new JsonException();
            }

            return assets.EnumerateObject()
                .Select(asset => asset.Name)
                .Where(asset => asset.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
        }

        /// <summary>
        /// Returns the value given a key (aka a xml tag) from the given xml file
        /// </summary>
        /// <param name="variableKey">variable key or tags in the csproj file</param>
        /// <param name="xmlText">xml file text (mostly used for parsing csproj file)</param>
        /// <returns>empty or value from the parsing the elements of the xml file.</returns>
        internal static string GetXmlKeyValue(string variableKey, string xmlText)
        {
            string variableValue = string.Empty;
            if (!string.IsNullOrEmpty(xmlText) && !string.IsNullOrEmpty(variableKey))
            {
                //use XDocument to get all csproj elements.
                XDocument document = XDocument.Parse(xmlText);
                var docNodes = document.Root?.Elements();
                var allElements = docNodes?.SelectMany(x => x.Elements());
                if (allElements != null && allElements.Any())
                {
                    var varValueElement = allElements.FirstOrDefault(e => e.Name.LocalName.Equals(variableKey, StringComparison.OrdinalIgnoreCase));
                    if (varValueElement != null)
                    {
                        variableValue = varValueElement.Value;
                    }
                }
            }
            return variableValue;
        }
    }
}
