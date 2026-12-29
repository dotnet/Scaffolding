// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Xunit;

namespace Microsoft.DotNet.Scaffolding.Shared.Tests
{
    public class ProjectContextHelperTests : IDisposable
    {
        private const string PackageName = "Microsoft.EntityFrameworkCore.TestProvider";
        private const string Version = "1.0.0";
        private const string Tfm = "net9.0";
        private const string Moniker = ".NETCoreApp,Version=v9.0";
        private static readonly string AssemblyAsset = $"lib/{Tfm}/{PackageName}.dll";
        private readonly string _root = Directory.CreateTempSubdirectory("ScaffoldingPackageTests-").FullName;

        [Theory]
        [InlineData("net10.0-windows", false)]
        [InlineData("net10.0-windows", true)]
        [InlineData("net10.0-windows7.0", false)]
        [InlineData(".NETCoreApp,Version=v10.0", false)]
        public void GetPackageDependencies_ResolvesWindowsTarget(string assetsTarget, bool includeLegacyTarget)
        {
            var targets = new Dictionary<string, object>
            {
                [assetsTarget] = new Dictionary<string, object>
                {
                    [$"{PackageName}/{Version}"] = new { type = "package" }
                }
            };
            if (includeLegacyTarget)
            {
                targets["net10.0-windows7.0"] = new Dictionary<string, object>
                {
                    ["Other.Package/2.0.0"] = new { type = "package" }
                };
            }
            var assetsFile = Path.Combine(_root, "project.assets.json");
            File.WriteAllText(assetsFile, JsonSerializer.Serialize(new
            {
                targets,
                packageFolders = new Dictionary<string, object>()
            }));

            var dependency = Assert.Single(ProjectContextHelper.GetPackageDependencies(
                assetsFile, "net10.0-windows", ".NETCoreApp,Version=v10.0"));

            Assert.Equal(PackageName, dependency.Name);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GetPackageDependencies_SearchesPackageFoldersInOrder(bool inFirstFolder)
        {
            var first = Path.Combine(_root, "first");
            var second = Path.Combine(_root, "second");
            if (inFirstFolder)
            {
                CreatePackage(first, AssemblyAsset);
            }
            CreatePackage(second, AssemblyAsset);
            var assetsFile = WriteAssets(new[] { first, second });

            var dependency = Assert.Single(ProjectContextHelper.GetPackageDependencies(assetsFile, Tfm, Moniker));

            Assert.True(dependency.Resolved);
            Assert.Equal(PackagePath(inFirstFolder ? first : second), dependency.Path, ignoreCase: true);
            var transitiveDependency = Assert.Single(dependency.Dependencies);
            Assert.Equal("Example.Dependency", transitiveDependency.Name);
            Assert.Equal("2.0.0", transitiveDependency.Version);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void GetScaffoldingAssemblies_UsesSelectedAssets(bool runtimeOnly)
        {
            var selected = runtimeOnly ? AssemblyAsset : $"ref/{Tfm}/{PackageName}.dll";
            CreatePackage(_root, selected, $"lib/net8.0/{PackageName}.dll", $"tools/{PackageName}.dll");
            var assetsFile = WriteAssets(
                new[] { _root },
                compileAssets: new[] { runtimeOnly ? $"ref/{Tfm}/_._" : selected },
                runtimeAssets: new[] { AssemblyAsset });
            var dependencies = ProjectContextHelper.GetPackageDependencies(assetsFile, Tfm, Moniker);

            var assembly = Assert.Single(ProjectContextHelper.GetScaffoldingAssemblies(dependencies));

            Assert.Equal(Path.Combine(PackagePath(_root), Normalize(selected)), assembly.ResolvedPath, ignoreCase: true);
        }

        [Fact]
        public void GetScaffoldingAssemblies_ReportsUnresolvedPackage()
        {
            var assetsFile = WriteAssets(new[] { _root });
            var dependencies = ProjectContextHelper.GetPackageDependencies(assetsFile, Tfm, Moniker).ToArray();

            Assert.False(Assert.Single(dependencies).Resolved);
            var error = Assert.Throws<InvalidOperationException>(
                () => ProjectContextHelper.GetScaffoldingAssemblies(dependencies).ToArray());
            Assert.Contains(PackageName, error.Message);
            Assert.Contains(Version, error.Message);
            Assert.Contains("dotnet restore", error.Message);
        }

        [Fact]
        public void GetScaffoldingAssemblies_ReportsMissingSelectedAssembly()
        {
            CreatePackage(_root, $"lib/net8.0/{PackageName}.dll");
            var assetsFile = WriteAssets(new[] { _root });
            var dependencies = ProjectContextHelper.GetPackageDependencies(assetsFile, Tfm, Moniker);

            var error = Assert.Throws<InvalidOperationException>(
                () => ProjectContextHelper.GetScaffoldingAssemblies(dependencies).ToArray());

            Assert.Contains(Normalize(AssemblyAsset), error.Message);
            Assert.Contains("dotnet restore", error.Message);
        }

        [Fact]
        public void GetPackageDependencies_ReportsMissingAssetsFile()
        {
            var assetsFile = Path.Combine(_root, "missing.assets.json");

            var error = Assert.Throws<InvalidOperationException>(
                () => ProjectContextHelper.GetPackageDependencies(assetsFile, Tfm, Moniker));

            Assert.Contains(assetsFile, error.Message);
            Assert.Contains("dotnet restore", error.Message);
        }

        [Theory]
        [InlineData("{")]
        [InlineData("{\"targets\":{\"net9.0\":{\"Example/1.0.0\":{\"type\":\"package\",\"dependencies\":[]}}},\"packageFolders\":{}}")]
        [InlineData("{\"targets\":{\"net9.0\":{\"Example/1.0.0\":{\"type\":\"package\",\"dependencies\":null}}},\"packageFolders\":{}}")]
        public void GetPackageDependencies_ReportsInvalidAssetsFile(string contents)
        {
            var assetsFile = Path.Combine(_root, "project.assets.json");
            File.WriteAllText(assetsFile, contents);

            var error = Assert.Throws<InvalidOperationException>(
                () => ProjectContextHelper.GetPackageDependencies(assetsFile, Tfm, Moniker));

            Assert.Contains(assetsFile, error.Message);
            Assert.Contains("dotnet restore", error.Message);
        }

        [Theory]
        [InlineData(false, false)]
        [InlineData(true, false)]
        [InlineData(false, true)]
        public void AddPackageDependencies_PreservesExistingReferencesAndProjectCapabilities(bool packageDirectoryExists, bool extensionless)
        {
            if (packageDirectoryExists)
            {
                CreatePackage(_root);
            }
            var assetsFile = WriteAssets(new[] { _root });
            var existing = new ResolvedReference(
                (extensionless ? PackageName : $"{PackageName}.dll").ToUpperInvariant(),
                Path.Combine(_root, "existing.dll"));
            File.Copy(typeof(ProjectContextHelperTests).Assembly.Location, existing.ResolvedPath);
            var unrelated = new ResolvedReference("Other.dll", Path.Combine(_root, "Other.dll"));
            var context = new CommonProjectContext
            {
                TargetFramework = Tfm,
                TargetFrameworkMoniker = Moniker,
                CompilationAssemblies = new[] { unrelated, existing },
                ProjectCapabilities = new[] { "AspNetCore", "RazorComponents" },
                PackagesDirectory = _root
            };

            var updated = context.AddPackageDependencies(assetsFile);

            var references = updated.CompilationAssemblies.ToArray();
            Assert.Equal(2, references.Length);
            Assert.Same(unrelated, references[0]);
            Assert.Same(existing, references[1]);
            Assert.Equal(context.ProjectCapabilities, updated.ProjectCapabilities);
            Assert.Equal(context.PackagesDirectory, updated.PackagesDirectory);
            Assert.Single(updated.PackageDependencies);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void AddPackageDependencies_ReplacesMissingReference(bool extensionless)
        {
            CreatePackage(_root, AssemblyAsset);
            var assetsFile = WriteAssets(new[] { _root });
            var stale = new ResolvedReference(
                extensionless ? PackageName : $"{PackageName}.dll", Path.Combine(_root, "missing.dll"));
            var context = new CommonProjectContext
            {
                TargetFramework = Tfm,
                TargetFrameworkMoniker = Moniker,
                CompilationAssemblies = new[] { stale }
            };

            var updated = context.AddPackageDependencies(assetsFile);

            var reference = Assert.Single(updated.CompilationAssemblies);
            Assert.Equal(Path.Combine(PackagePath(_root), Normalize(AssemblyAsset)), reference.ResolvedPath, ignoreCase: true);
        }

        [Fact]
        public void GetPackageDependencies_UsesLibraryPathForPrereleasePackage()
        {
            const string version = "1.0.0-Preview.1";
            const string libraryPath = "restored.provider/1.0.0-preview.1";
            var directory = Path.Combine(_root, Normalize(libraryPath));
            Directory.CreateDirectory(Path.Combine(directory, Normalize($"lib/{Tfm}")));
            var assembly = Path.Combine(directory, Normalize(AssemblyAsset));
            File.WriteAllText(assembly, string.Empty);
            var assets = new
            {
                targets = new Dictionary<string, object>
                {
                    [Tfm] = new Dictionary<string, object>
                    {
                        [$"{PackageName}/{version}"] = new
                        {
                            type = "package",
                            compile = new Dictionary<string, object> { [AssemblyAsset] = new { } }
                        }
                    }
                },
                libraries = new Dictionary<string, object>
                {
                    [$"{PackageName}/{version}"] = new { path = libraryPath }
                },
                packageFolders = new Dictionary<string, object> { [_root] = new { } }
            };
            var assetsFile = Path.Combine(_root, "project.assets.json");
            File.WriteAllText(assetsFile, JsonSerializer.Serialize(assets));

            var dependency = Assert.Single(ProjectContextHelper.GetPackageDependencies(assetsFile, Tfm, Moniker));

            Assert.Equal(version, dependency.Version);
            Assert.True(dependency.Resolved);
            Assert.Equal(directory, dependency.Path);
            Assert.Equal(assembly, Assert.Single(ProjectContextHelper.GetScaffoldingAssemblies(new[] { dependency })).ResolvedPath);
        }

        private string WriteAssets(
            string[] packageFolders,
            string[] compileAssets = null,
            string[] runtimeAssets = null)
        {
            var library = new
            {
                type = "package",
                compile = (compileAssets ?? new[] { AssemblyAsset }).ToDictionary(asset => asset, asset => new { }),
                runtime = (runtimeAssets ?? Array.Empty<string>()).ToDictionary(asset => asset, asset => new { }),
                dependencies = new Dictionary<string, string> { ["Example.Dependency"] = "2.0.0" }
            };
            var assets = new
            {
                targets = new Dictionary<string, object>
                {
                    [Tfm] = new Dictionary<string, object> { [$"{PackageName}/{Version}"] = library }
                },
                packageFolders = packageFolders.ToDictionary(folder => folder, folder => new { })
            };
            var path = Path.Combine(_root, "project.assets.json");
            File.WriteAllText(path, JsonSerializer.Serialize(assets));
            return path;
        }

        private static void CreatePackage(string folder, params string[] assets)
        {
            Directory.CreateDirectory(PackagePath(folder));
            foreach (var asset in assets)
            {
                var path = Path.Combine(PackagePath(folder), Normalize(asset));
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, string.Empty);
            }
        }

        private static string PackagePath(string folder) => Path.Combine(folder, PackageName.ToLowerInvariant(), Version);

        private static string Normalize(string asset) => asset.Replace('/', Path.DirectorySeparatorChar);

        public void Dispose()
        {
            Directory.Delete(_root, recursive: true);
        }
    }
}
