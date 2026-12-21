// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGeneration.Msbuild;
using Xunit;
using Xunit.Abstractions;


namespace Microsoft.VisualStudio.Web.CodeGeneration.MSBuild
{
    public class ProjectContextWriterTests : TestBase
    {
        static string testAppPath = Path.Combine("..", "TestApps", "ModelTypesLocatorTestClassLibrary");
        private ITestOutputHelper _outputHelper;
        private const string Net7CsprojVariabledCsproj = @"<Project Sdk=""Microsoft.NET.Sdk.Web"">
  <PropertyGroup>
    <Var1>$(Var2)$(Var3)</Var1>
    <Var2>net</Var2>
    <Var3>7.0</Var3>
    <TargetFramework>$(Var1)</TargetFramework>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
  </PropertyGroup>

</Project>
";
        public ProjectContextWriterTests(ITestOutputHelper outputHelper)
        {
            _outputHelper = outputHelper;
        }

        [Fact]
        public void TestProjectContextFromMsBuild()
        {
            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupEmptyCodeGenerationProject(fileProvider, _outputHelper);
                var path = Path.Combine(fileProvider.Root, MsBuildProjectStrings.RootProjectName);

                var projectContext = GetProjectContext(path, true);
                //we know the project name is Test so test some basic properties.
                Assert.Equal("Test.deps.json", projectContext.DepsFile, ignoreCase: true);
                Assert.Equal("Test.runtimeconfig.json", projectContext.RuntimeConfig, ignoreCase: true);
                Assert.False(string.IsNullOrEmpty(projectContext.TargetFramework));
                Assert.False(string.IsNullOrEmpty(projectContext.TargetFrameworkMoniker));
                Assert.True(projectContext.PackageDependencies.Any());
                Assert.True(projectContext.CompilationAssemblies.Any());
                Assert.True(projectContext.PackageDependencies.Where(x => x.Name.Equals("Microsoft.VisualStudio.Web.CodeGeneration.Design")).Any());
            }
        }

        [Fact]
        public void TestProjectContextWithReferencedModel()
        {
            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupReferencedCodeGenerationProject(fileProvider, _outputHelper);
                var path = Path.Combine(fileProvider.Root, MsBuildProjectStrings.RootProjectFolder, MsBuildProjectStrings.RootProjectName);

                var projectContext = GetProjectContext(path, true);
                //we know the project name is Test so test some basic properties.
                Assert.Equal("Test.deps.json", projectContext.DepsFile, ignoreCase: true);
                Assert.Equal("Test.runtimeconfig.json", projectContext.RuntimeConfig, ignoreCase: true);
                Assert.False(string.IsNullOrEmpty(projectContext.TargetFramework));
                Assert.False(string.IsNullOrEmpty(projectContext.TargetFrameworkMoniker));
                Assert.True(projectContext.PackageDependencies.Any());
                Assert.True(projectContext.CompilationAssemblies.Any());
                Assert.True(projectContext.PackageDependencies.Where(x => x.Name.Equals("Microsoft.VisualStudio.Web.CodeGeneration.Design")).Any());
                Assert.True(projectContext.ProjectReferences.Any());
                Assert.True(projectContext.ProjectReferenceInformation.Any());
                Assert.True(projectContext.ProjectReferenceInformation.FirstOrDefault(x => x.CompilationItems.Contains("Blog.cs")) != null);
            }
        }

        [Fact]
        public void TestProjectContextNullableDisabled()
        {
            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupCodeGenerationProjectNullableDisabled(fileProvider, _outputHelper);
                var path = Path.Combine(fileProvider.Root, MsBuildProjectStrings.RootProjectName2);

                var projectContext = GetProjectContext(path, true);
                Assert.NotNull(projectContext.Nullable);
                Assert.Equal("disable", projectContext.Nullable);
            }
        }

        [Fact]
        public void TestProjectContextNullableMissing()
        {
            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupCodeGenerationProjectNullableMissing(fileProvider, _outputHelper);
                var path = Path.Combine(fileProvider.Root, MsBuildProjectStrings.RootProjectName3);

                var projectContext = GetProjectContext(path, true);
                Assert.Null(projectContext.Nullable);
            }
        }

        [Fact]
        public void TestProjectContextNullableEnabled()
        {
            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupCodeGenerationProjectNullableEnabled(fileProvider, _outputHelper);
                var path = Path.Combine(fileProvider.Root, MsBuildProjectStrings.RootProjectName3);

                var projectContext = GetProjectContext(path, true);
                Assert.NotNull(projectContext.Nullable);
                Assert.Equal("enable", projectContext.Nullable);
            }
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public void AddPackageDependenciesHandlesIdentityOutsidePrimaryPackageFolder(bool identityInFallbackFolder)
        {
            using var fileProvider = new TemporaryFileProvider();
            var primaryFolder = Directory.CreateDirectory(Path.Combine(fileProvider.Root, "primary")).FullName;
            var fallbackFolder = Directory.CreateDirectory(Path.Combine(fileProvider.Root, "fallback")).FullName;
            var identityDll = Path.Combine(fallbackFolder, "microsoft.aspnetcore.identity", "2.2.0", "lib", "Microsoft.AspNetCore.Identity.dll");
            if (identityInFallbackFolder)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(identityDll));
                File.WriteAllText(identityDll, string.Empty);
            }

            const string assetsFileName = "project.assets.json";
            fileProvider.Add(assetsFileName, $$"""
                {
                  "targets": {
                    "net6.0": {
                      "Microsoft.AspNetCore.Identity/2.2.0": { "type": "package" }
                    }
                  },
                  "packageFolders": {
                    {{JsonSerializer.Serialize(primaryFolder)}}: {},
                    {{JsonSerializer.Serialize(fallbackFolder)}}: {}
                  }
                }
                """);
            var existingReference = new ResolvedReference("Existing.dll", Path.Combine(fileProvider.Root, "Existing.dll"));
            var context = new CommonProjectContext
            {
                TargetFramework = "net6.0",
                TargetFrameworkMoniker = ".NETCoreApp,Version=v6.0",
                CompilationAssemblies = new[] { existingReference }
            };

            var result = context.AddPackageDependencies(Path.Combine(fileProvider.Root, assetsFileName));

            Assert.NotNull(result.GetPackage("Microsoft.AspNetCore.Identity"));
            Assert.Equal(
                identityInFallbackFolder ? new[] { existingReference.ResolvedPath, identityDll } : new[] { existingReference.ResolvedPath },
                result.CompilationAssemblies.Select(reference => reference.ResolvedPath),
                OperatingSystem.IsWindows() ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        }

        [SkippableTheory]
        [InlineData("C:\\Users\\User\\.nuget\\packages\\", "X.Y.Z", "1.2.3", "C:\\Users\\User\\.nuget\\packages\\x.y.z\\1.2.3")]
        [InlineData("C:\\Users\\User\\.nuget\\", "X.Y.Z", "1.2.3", "C:\\Users\\User\\.nuget\\x.y.z\\1.2.3")]
        [InlineData("C:\\Users\\User\\.nuget\\packages\\", null, null, "")]
        [InlineData("C:\\Users\\User\\.nuget\\packages\\", "X.Y.Z", null, "")]
        [InlineData("C:\\Users\\User\\.nuget\\packages\\", null, "1.2.3", "")]
        [InlineData(null, "X.Y.Z", "1.2.3", "")]
        public void GetPathTestWindows(string nugetPath, string packageName, string version, string expectedPath)
        {
            Skip.If(!RuntimeInformation.IsOSPlatform(OSPlatform.Windows));
            using (var fileProvider = new TemporaryFileProvider())
            {
                Tuple<string, string> nameAndVersion = new Tuple<string, string>(packageName, version);
                Assert.Equal(expectedPath, ProjectContextHelper.GetPath(nugetPath, nameAndVersion));
            }
        }

        [SkippableTheory]
        [InlineData("/home/user/.nuget/packages/", "X.Y.Z", "1.2.3", "/home/user/.nuget/packages/x.y.z/1.2.3")]
        [InlineData("/home/user/.nuget/", "X.Y.Z", "1.2.3", "/home/user/.nuget/x.y.z/1.2.3")]
        [InlineData("/home/user/.nuget/packages/", null, null, "")]
        [InlineData("/home/user/.nuget/packages/", "X.Y.Z", null, "")]
        [InlineData("/home/user/.nuget/packages/", null, "1.2.3", "")]
        [InlineData(null, "X.Y.Z", "1.2.3", "")]
        public void GetPathTestOSX(string nugetPath, string packageName, string version, string expectedPath)
        {
            Skip.If(!RuntimeInformation.IsOSPlatform(OSPlatform.OSX) && !RuntimeInformation.IsOSPlatform(OSPlatform.Linux));
            using (var fileProvider = new TemporaryFileProvider())
            {
                Tuple<string, string> nameAndVersion = new Tuple<string, string>(packageName, version);
                Assert.Equal(expectedPath, ProjectContextHelper.GetPath(nugetPath, nameAndVersion));
            }
        }

        [Fact]
        public void GetXmlKeyValueTests()
        {
            var tfmValue = ProjectContextHelper.GetXmlKeyValue("TargetFramework", Net7CsprojVariabledCsproj);
            var var2Value = ProjectContextHelper.GetXmlKeyValue("Var2", Net7CsprojVariabledCsproj);
            var nullableValue = ProjectContextHelper.GetXmlKeyValue("Nullable", Net7CsprojVariabledCsproj);
            var implicitValue = ProjectContextHelper.GetXmlKeyValue("ImplicitUsings", Net7CsprojVariabledCsproj);
            var invalidValue = ProjectContextHelper.GetXmlKeyValue("bleh", Net7CsprojVariabledCsproj);
            var emptyValue = ProjectContextHelper.GetXmlKeyValue("", Net7CsprojVariabledCsproj);
            var nullValue = ProjectContextHelper.GetXmlKeyValue(null, Net7CsprojVariabledCsproj);

            Assert.Equal("$(Var1)", tfmValue, ignoreCase: true);
            Assert.Equal("net", var2Value, ignoreCase: true);
            Assert.Equal("enable", nullableValue, ignoreCase: true);
            Assert.Equal("enable", implicitValue, ignoreCase: true);
            Assert.Equal("", invalidValue, ignoreCase: true);
            Assert.Equal("", emptyValue, ignoreCase: true);
            Assert.Equal("", nullValue, ignoreCase: true);
        }
    }
}
