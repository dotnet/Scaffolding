// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
using Microsoft.DotNet.Scaffolding.Shared;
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
                var directReference = Assert.Single(projectContext.ProjectReferences);
                Assert.EndsWith(
                    Path.Combine(MsBuildProjectStrings.LibraryProjectFolder, MsBuildProjectStrings.Library2ProjectName),
                    directReference,
                    StringComparison.OrdinalIgnoreCase);
                Assert.Equal(2, projectContext.ProjectReferenceInformation.Count());
                Assert.DoesNotContain(
                    projectContext.ProjectReferenceInformation,
                    reference => string.Equals(
                        reference.ProjectName,
                        Path.GetFileNameWithoutExtension(MsBuildProjectStrings.BuildOnlyProjectName),
                        StringComparison.OrdinalIgnoreCase));
                var referencedProject = projectContext.ProjectReferenceInformation.FirstOrDefault(x => x.CompilationItems.Contains("Blog.cs"));
                Assert.NotNull(referencedProject);
                Assert.Equal("Custom.Library.Root", referencedProject.RootNamespace);
                Assert.True(referencedProject.IsRazorProject);
                Assert.Contains(Path.Combine("Layout", "MainLayout.razor"), referencedProject.RazorComponentItems);
                Assert.Contains(
                    projectContext.ProjectReferenceInformation,
                    reference => string.Equals(
                        reference.ProjectName,
                        Path.GetFileNameWithoutExtension(MsBuildProjectStrings.ThemeProjectName),
                        StringComparison.OrdinalIgnoreCase));
            }
        }

        [Fact]
        public void TestProjectReferenceRootNamespaceUsesTargetConfiguration()
        {
            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupBuildPropertyReferencedProject(
                    fileProvider,
                    _outputHelper,
                    MsBuildProjectStrings.ConfigurationDependentRootNamespaceLibrary);
                var path = Path.Combine(fileProvider.Root, MsBuildProjectStrings.RootProjectFolder, MsBuildProjectStrings.RootProjectName);

                var projectContext = GetProjectContext(path, true, "Release");

                Assert.Equal("Release", projectContext.Configuration);
                var referencedProject = Assert.Single(projectContext.ProjectReferenceInformation);
                Assert.Equal("Release.Root", referencedProject.RootNamespace);
            }
        }

        [Fact]
        public void TestProjectReferenceRootNamespaceUsesTargetFramework()
        {
            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupBuildPropertyReferencedProject(
                    fileProvider,
                    _outputHelper,
                    MsBuildProjectStrings.TargetFrameworkDependentRootNamespaceLibrary);
                var path = Path.Combine(fileProvider.Root, MsBuildProjectStrings.RootProjectFolder, MsBuildProjectStrings.RootProjectName);

                var projectContext = GetProjectContext(path, true);

                Assert.Equal("net10.0", projectContext.TargetFramework);
                var referencedProject = Assert.Single(projectContext.ProjectReferenceInformation);
                Assert.Equal("Net10.Root", referencedProject.RootNamespace);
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
