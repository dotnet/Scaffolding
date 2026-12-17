// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.Extensions.ProjectModel;
using Newtonsoft.Json;
using Xunit;

namespace Microsoft.DotNet.Scaffolding.Shared.Tests
{
    public class ProjectModelHelperTests
    {
        [Theory]
        [InlineData(new object[] {
            new string[] { ".NETCoreApp,Version=v3.1", ".NETCoreApp,Version=v5.0", ".NETCoreApp,Version=v6.0", ".NETCoreApp, Version = v2.1", ".NETCoreApp,Version=v7.0" },
            new string[] { "netcoreapp3.1", "net5.0", "net6.0", "netcoreapp2.1", "net7.0" }
        })]
        public void GetShortTfmTests(string[] tfmMonikers, string[] shortTfms)
        {
            for (int i = 0; i < tfmMonikers.Length; i++)
            {
                string tfmMoniker = tfmMonikers[i];
                string shortTfm = ProjectModelHelper.GetShortTfm(tfmMoniker);
                Assert.Equal(shortTfm, shortTfms[i]);
            }
        }

        [Fact]
        public void ResolveProjectPathsHonorsCustomProperties()
        {
            var directory = Path.GetTempPath();
            var project = Path.Combine(directory, "Test.csproj");

            var paths = ProjectModelHelper.ResolveProjectPaths(project,
                """
                {"Properties":{"MSBuildProjectExtensionsPath":"custom intermediate","ProjectAssetsFile":"custom assets/project.assets.json"}}
                """, new ConsoleLogger());

            Assert.Equal(Path.Combine(directory, "custom intermediate"), paths.ExtensionsPath);
            Assert.Equal(Path.Combine(directory, "custom assets", "project.assets.json"), paths.AssetsFile);
        }

        [Theory]
        [InlineData("MSBuild evaluation warning", "MSBuild evaluation finished")]
        [InlineData("Warning {not JSON} {}", "Finished {diagnostic}")]
        public void ResolveProjectPathsIgnoresTextAroundProperties(string before, string after)
        {
            var directory = Path.GetTempPath();
            var project = Path.Combine(directory, "Test.csproj");

            var paths = ProjectModelHelper.ResolveProjectPaths(project,
                $$$"""
                {{{before}}}
                {"Properties":{"MSBuildProjectExtensionsPath":"custom intermediate","ProjectAssetsFile":"custom assets/project.assets.json"}}
                {{{after}}}
                """, new ConsoleLogger());

            Assert.Equal(Path.Combine(directory, "custom intermediate"), paths.ExtensionsPath);
            Assert.Equal(Path.Combine(directory, "custom assets", "project.assets.json"), paths.AssetsFile);
        }

        [Fact]
        public void ResolveProjectPathsHonorsAbsolutePathsWithTrailingSeparator()
        {
            var directory = Path.GetTempPath();
            var project = Path.Combine(directory, "Test.csproj");
            var extensionsPath = Path.Combine(directory, "custom intermediate") + Path.DirectorySeparatorChar;
            var assetsFile = Path.Combine(extensionsPath, "project.assets.json");
            var output = JsonConvert.SerializeObject(new
            {
                Properties = new { MSBuildProjectExtensionsPath = extensionsPath, ProjectAssetsFile = assetsFile }
            });

            var paths = ProjectModelHelper.ResolveProjectPaths(project, output, new ConsoleLogger());

            Assert.Equal(extensionsPath, paths.ExtensionsPath);
            Assert.Equal(assetsFile, paths.AssetsFile);
        }

        [Fact]
        public void ResolveProjectPathsKeepsDefaultObjPaths()
        {
            var directory = Path.GetTempPath();
            var project = Path.Combine(directory, "Test.csproj");

            var paths = ProjectModelHelper.ResolveProjectPaths(project,
                """
                {"Properties":{"MSBuildProjectExtensionsPath":"obj","ProjectAssetsFile":"obj/project.assets.json"}}
                """, new ConsoleLogger());

            Assert.Equal(Path.Combine(directory, "obj"), paths.ExtensionsPath);
            Assert.Equal(Path.Combine(directory, "obj", "project.assets.json"), paths.AssetsFile);
        }

        [Theory]
        [InlineData("""{"Properties":{"MSBuildProjectExtensionsPath":"custom intermediate","ProjectAssetsFile":""}}""")]
        [InlineData("""{"Properties":{"MSBuildProjectExtensionsPath":"custom intermediate"}}""")]
        public void ResolveProjectPathsUsesCustomExtensionsPathForMissingAssetsFile(string output)
        {
            var directory = Path.GetTempPath();
            var project = Path.Combine(directory, "Test.csproj");

            var paths = ProjectModelHelper.ResolveProjectPaths(project, output, new ConsoleLogger());

            Assert.Equal(Path.Combine(directory, "custom intermediate"), paths.ExtensionsPath);
            Assert.Equal(Path.Combine(directory, "custom intermediate", "project.assets.json"), paths.AssetsFile);
        }

        [Theory]
        [InlineData(true, true, "evaluated.json")]
        [InlineData(false, true, "evaluated.json")]
        [InlineData(false, false, "evaluated.json")]
        public void SelectProjectAssetsFileReturnsResolvedPathWithoutFallingBack(
            bool evaluatedExists, bool defaultAssetsExist, string expected)
        {
            var directory = Directory.CreateTempSubdirectory();
            try
            {
                var project = new CommonProjectContext { ProjectFullPath = Path.Combine(directory.FullName, "Test.csproj") };
                var evaluatedAssetsFile = Path.Combine(directory.FullName, "evaluated.json");
                if (evaluatedExists)
                {
                    File.WriteAllText(evaluatedAssetsFile, "{}");
                }

                if (defaultAssetsExist)
                {
                    Directory.CreateDirectory(Path.Combine(directory.FullName, "obj"));
                    File.WriteAllText(Path.Combine(directory.FullName, "obj", "project.assets.json"), "{}");
                }

                var selected = ProjectModelHelper.SelectProjectAssetsFile(project, evaluatedAssetsFile, new ConsoleLogger());

                Assert.Equal(Path.GetFullPath(expected, directory.FullName), selected);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [Fact]
        public void PreparePackageDependenciesIgnoresStaleObjAssetsWhenCustomAssetsFileIsMissing()
        {
            var directory = Directory.CreateTempSubdirectory();
            try
            {
                var project = new CommonProjectContext
                {
                    ProjectFullPath = Path.Combine(directory.FullName, "Test.csproj"),
                    TargetFramework = "net11.0",
                    TargetFrameworkMoniker = ".NETCoreApp,Version=v11.0",
                    CompilationAssemblies = Array.Empty<ResolvedReference>(),
                    PackageDependencies = Array.Empty<DependencyDescription>()
                };
                var staleAssetsFile = ProjectModelHelper.GetProjectAssetsFile(project);
                Directory.CreateDirectory(Path.GetDirectoryName(staleAssetsFile));
                var packageFolders = JsonConvert.SerializeObject(new Dictionary<string, object>
                {
                    [directory.FullName] = new { }
                });
                File.WriteAllText(staleAssetsFile, $$"""
                    {
                      "targets": { "net11.0": { "Stale.Package/1.0.0": { "type": "package" } } },
                      "packageFolders": {{packageFolders}}
                    }
                    """);
                var customAssetsFile = Path.Combine(directory.FullName, "custom", "project.assets.json");

                var result = project.PreparePackageDependencies(() => ProjectModelHelper.SelectProjectAssetsFile(
                    project, customAssetsFile, new ConsoleLogger()));

                Assert.Empty(result.PackageDependencies);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [Theory]
        [InlineData("Microsoft.EntityFrameworkCore")]
        [InlineData("Microsoft.AspNetCore.Identity.EntityFrameworkCore")]
        public void PreparePackageDependenciesKeepsIncomingPackagesAndAddsCompilationReference(string packageName)
        {
            var directory = Directory.CreateTempSubdirectory();
            try
            {
                var assemblyPath = Path.Combine(directory.FullName, $"{packageName}.dll");
                File.WriteAllText(assemblyPath, "");
                var package = new DependencyDescription(packageName, "1.0.0", directory.FullName, ".NETCoreApp,Version=v11.0", DependencyType.Package, true);
                var originalReference = new ResolvedReference("Existing.dll", Path.Combine(directory.FullName, "Existing.dll"));
                var project = new CommonProjectContext
                {
                    PackageDependencies = new[] { package },
                    CompilationAssemblies = new[] { originalReference }
                };

                var result = project.PreparePackageDependencies(() => throw new InvalidOperationException("Assets lookup should not run."));

                Assert.Same(package, Assert.Single(result.PackageDependencies));
                Assert.Contains(originalReference, result.CompilationAssemblies);
                Assert.Contains(result.CompilationAssemblies, reference => reference.ResolvedPath == assemblyPath);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void PreparePackageDependenciesReadsResolvedAssetsWhenIncomingPackagesAreMissing(bool useNull)
        {
            var directory = Directory.CreateTempSubdirectory();
            try
            {
                var project = new CommonProjectContext
                {
                    ProjectFullPath = Path.Combine(directory.FullName, "Test.csproj"),
                    TargetFramework = "net11.0",
                    TargetFrameworkMoniker = ".NETCoreApp,Version=v11.0",
                    CompilationAssemblies = Array.Empty<ResolvedReference>(),
                    PackageDependencies = useNull ? null : Array.Empty<DependencyDescription>()
                };
                var assetsFile = ProjectModelHelper.GetProjectAssetsFile(project);
                Directory.CreateDirectory(Path.GetDirectoryName(assetsFile));
                var packageFolders = JsonConvert.SerializeObject(new Dictionary<string, object>
                {
                    [directory.FullName] = new { }
                });
                File.WriteAllText(assetsFile, $$"""
                    {
                      "targets": { "net11.0": { "Fallback.Package/1.0.0": { "type": "package" } } },
                      "packageFolders": {{packageFolders}}
                    }
                    """);

                var result = project.PreparePackageDependencies(() => ProjectModelHelper.SelectProjectAssetsFile(
                    project, assetsFile, new ConsoleLogger()));

                Assert.Equal("Fallback.Package", Assert.Single(result.PackageDependencies).Name);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        [Theory]
        [InlineData("net11.0", true)]
        [InlineData("", false)]
        [InlineData(null, false)]
        [InlineData(".NETCoreApp,Version=v11.0", false)]
        public void IsShortTargetFrameworkOnlyAcceptsShortTfms(string targetFramework, bool expected)
        {
            Assert.Equal(expected, MsBuildProjectContextBuilder.IsShortTargetFramework(targetFramework));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("MSBuild diagnostic instead of properties")]
        [InlineData("""{"Properties":{"MSBuildProjectExtensionsPath":"","ProjectAssetsFile":" "}}""")]
        public void ResolveProjectPathsFallsBackToObj(string output)
        {
            var directory = Path.GetTempPath();
            var project = Path.Combine(directory, "Test.csproj");

            var paths = ProjectModelHelper.ResolveProjectPaths(project, output, new ConsoleLogger());

            Assert.Equal(Path.Combine(directory, "obj"), paths.ExtensionsPath);
            Assert.Equal(Path.Combine(directory, "obj", "project.assets.json"), paths.AssetsFile);
        }
    }
}
