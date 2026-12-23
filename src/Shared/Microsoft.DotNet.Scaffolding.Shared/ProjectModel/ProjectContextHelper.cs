// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Xml.Linq;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;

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

        internal static IEnumerable<DependencyDescription> GetPackageDependencies(
            string projectAssetsFile, string tfm, string tfmMoniker, ISet<string> existingAssemblyNames = null)
        {
            IList<DependencyDescription> packageDependencies = new List<DependencyDescription>();
            if (!string.IsNullOrEmpty(projectAssetsFile) && File.Exists(projectAssetsFile) && !string.IsNullOrEmpty(tfm))
            {
                //target framework moniker for the current project. We use this to get all targets for said moniker.
                var targetFramework = tfm;
                var targetFrameworkMoniker = tfmMoniker;
                if (string.IsNullOrEmpty(targetFrameworkMoniker))
                {
                    //if targetFrameworkMoniker is null, targetFramework is the TargetFrameworkMoniker (issue w/ IProjectContext sent from VS)
                    targetFrameworkMoniker = tfm;
                    targetFramework = ProjectModelHelper.GetShortTfm(tfm);
                }
                string json = File.ReadAllText(projectAssetsFile);
                if (!string.IsNullOrEmpty(json) && !string.IsNullOrEmpty(targetFrameworkMoniker))
                {
                    try
                    {
                        JsonDocument baseDocument = JsonDocument.Parse(json);
                        if (baseDocument != null)
                        {
                            JsonElement root = baseDocument.RootElement;
                            //"targets" gives us all top-level and transitive dependencies. "packageFolders" gives us the path where the dependencies are on disk.
                            if (root.TryGetProperty(TargetsProperty, out var targets) && root.TryGetProperty(PackageFoldersProperty, out var packageFolderPath))
                            {
                                if (targetFramework.EndsWith("-windows"))
                                {
                                    //tfm in project.assets.json is netX-windows7.0 instead of netX-windows
                                    targetFramework = $"{targetFramework}7.0";
                                }

                                if (targets.TryGetProperty(targetFramework, out var packages))
                                {
                                    packageDependencies = DeserializePackages(packages, packageFolderPath, targetFrameworkMoniker, existingAssemblyNames);
                                }
                                else if (targets.TryGetProperty(targetFrameworkMoniker, out var legacyPackages))
                                {
                                    packageDependencies = DeserializePackages(legacyPackages, packageFolderPath, targetFrameworkMoniker, existingAssemblyNames);
                                }
                            }
                        }
                    }
                    catch (JsonException)
                    {
                        Debug.Assert(false, "Completely empty json.");
                    }
                }
            }
            return packageDependencies;
        }

        internal static IEnumerable<ResolvedReference> GetScaffoldingAssemblies(
            IEnumerable<DependencyDescription> dependencies, ISet<string> existingAssemblyNames)
        {
            var compilationAssemblies = new List<ResolvedReference>();
            foreach (var item in dependencies)
            {
                //only add Microsoft.EntityFrameworkCore.* or Microsoft.AspNetCore.Identity.* assemblies. Any others might be duplicates which cause in-memory compilation errors and those are the assemblies we care about.
                if (item.Type == DependencyType.Package &&
                    (item.Name.ContainsIgnoreCase(EntityFrameworkCore) || item.Name.ContainsIgnoreCase(AspNetCoreIdentity)))
                {
                    foreach (var asset in item.CompilationAssets)
                    {
                        var name = Path.GetFileName(asset);
                        if (existingAssemblyNames.Contains(GetAssemblyName(name)))
                        {
                            continue;
                        }

                        if (!item.Resolved)
                        {
                            throw new InvalidOperationException(string.Format(MessageStrings.ScaffoldingPackageNotFound, item.Name, item.Version));
                        }

                        var resolvedPath = GetExistingAssetPath(item.Path, asset);
                        if (resolvedPath == null)
                        {
                            throw new InvalidOperationException(string.Format(MessageStrings.ScaffoldingAssemblyNotFound, asset, item.Name, item.Version));
                        }

                        compilationAssemblies.Add(new ResolvedReference(name, resolvedPath));
                    }
                }
            }
            return compilationAssemblies;
        }

        internal static ISet<string> GetExistingAssemblyNames(IEnumerable<ResolvedReference> references)
        {
            return new HashSet<string>(
                references.Where(reference => File.Exists(reference.ResolvedPath))
                    .Select(reference => GetAssemblyName(reference.Name)),
                StringComparer.OrdinalIgnoreCase);
        }

        private static string GetExistingAssetPath(string packagePath, string asset)
        {
            var resolvedPath = Path.GetFullPath(Path.Combine(packagePath, asset));
            var relativePath = Path.GetRelativePath(Path.GetFullPath(packagePath), resolvedPath);
            return !Path.IsPathRooted(relativePath) &&
                !relativePath.StartsWith($"..{Path.DirectorySeparatorChar}", StringComparison.Ordinal) &&
                File.Exists(resolvedPath) ? resolvedPath : null;
        }

        private static string GetAssemblyName(string name)
        {
            return name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)
                ? Path.GetFileNameWithoutExtension(name)
                : name;
        }

        internal static string GetPath(string nugetPath, Tuple<string, string> nameAndVersion)
        {
            string path = string.Empty;
            if (!string.IsNullOrEmpty(nugetPath) && !string.IsNullOrEmpty(nameAndVersion.Item1) && !string.IsNullOrEmpty(nameAndVersion.Item2))
            {
                var lowerName = nameAndVersion.Item1.ToLowerInvariant();
                path = Path.Combine(nugetPath, lowerName, nameAndVersion.Item2.ToLowerInvariant());
                if (!Directory.Exists(path))
                {
                    var originalPath = Path.Combine(nugetPath, nameAndVersion.Item1, nameAndVersion.Item2);
                    var mixedCasePath = Path.Combine(nugetPath, lowerName, nameAndVersion.Item2);
                    if (Directory.Exists(originalPath))
                    {
                        path = originalPath;
                    }
                    else if (Directory.Exists(mixedCasePath))
                    {
                        path = mixedCasePath;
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
            JsonElement packages, JsonElement packageFolderPath, string targetFrameworkMoniker, ISet<string> existingAssemblyNames = null)
        {
            IList<DependencyDescription> packageDependencies = new List<DependencyDescription>();
            var packageFolders = packageFolderPath.EnumerateObject()
                .Select(folder => folder.Name)
                .Where(folder => !string.IsNullOrEmpty(folder))
                .ToArray();
            var packagesEnumerator = packages.EnumerateObject();
            //populate are our own List<DependencyDescription> of all the dependencies we find.
            foreach (var package in packagesEnumerator)
            {
                var fullName = package.Name;
                if (!string.IsNullOrEmpty(fullName) && package.Value.TryGetProperty(TypeProperty, out var type))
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

                        var compilationAssets = Array.Empty<string>();
                        if (DependencyTypeEnum == DependencyType.Package &&
                            (nameAndVersion.Item1.ContainsIgnoreCase(EntityFrameworkCore) || nameAndVersion.Item1.ContainsIgnoreCase(AspNetCoreIdentity)))
                        {
                            var compileAssets = GetAssemblyAssets(package.Value, "compile");
                            compilationAssets = compileAssets.Length > 0
                                ? compileAssets
                                : GetAssemblyAssets(package.Value, "runtime");
                        }

                        var requiredAssets = compilationAssets.Where(asset =>
                            existingAssemblyNames?.Contains(GetAssemblyName(Path.GetFileName(asset))) != true).ToArray();
                        var packagePath = GetPackagePath(packageFolders, nameAndVersion, requiredAssets);
                        DependencyDescription dependency = new DependencyDescription(nameAndVersion.Item1,
                                                                                        nameAndVersion.Item2,
                                                                                        packagePath ?? string.Empty,
                                                                                        targetFrameworkMoniker,
                                                                                        DependencyTypeEnum,
                                                                                        DependencyTypeEnum != DependencyType.Package || packagePath != null)
                        {
                            CompilationAssets = compilationAssets
                        };

                        if (package.Value.TryGetProperty(DependencyProperty, out var dependencies))
                        {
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

        private static string GetPackagePath(IEnumerable<string> folders, Tuple<string, string> nameAndVersion, string[] requiredAssets)
        {
            string firstExistingPath = null;
            foreach (var folder in folders)
            {
                var packagePath = GetPath(folder, nameAndVersion);
                if (!Directory.Exists(packagePath))
                {
                    continue;
                }

                firstExistingPath ??= packagePath;
                if (requiredAssets.All(asset => GetExistingAssetPath(packagePath, asset) != null))
                {
                    return packagePath;
                }
            }

            // Retain a known directory so a missing assembly is reported separately from a missing package.
            return firstExistingPath;
        }

        private static string[] GetAssemblyAssets(JsonElement package, string propertyName)
        {
            return package.TryGetProperty(propertyName, out var assets)
                ? assets.EnumerateObject()
                    .Select(asset => asset.Name)
                    .Where(path => path.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                    .Select(path => path.Replace('/', Path.DirectorySeparatorChar))
                    .ToArray()
                : Array.Empty<string>();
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
