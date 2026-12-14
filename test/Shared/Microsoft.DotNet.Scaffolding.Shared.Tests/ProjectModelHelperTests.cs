// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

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

        [Fact]
        public void ResolveProjectPathsIgnoresTextAroundProperties()
        {
            var directory = Path.GetTempPath();
            var project = Path.Combine(directory, "Test.csproj");

            var paths = ProjectModelHelper.ResolveProjectPaths(project,
                """
                MSBuild evaluation warning
                {"Properties":{"MSBuildProjectExtensionsPath":"custom intermediate","ProjectAssetsFile":"custom assets/project.assets.json"}}
                MSBuild evaluation finished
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
