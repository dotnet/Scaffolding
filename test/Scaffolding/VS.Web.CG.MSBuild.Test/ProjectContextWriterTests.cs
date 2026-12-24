// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Runtime.InteropServices;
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

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void TestProjectContextPreservesRazorComponentExclusions(bool excludeAfterResolution)
        {
            using var fileProvider = new TemporaryFileProvider();
            Directory.CreateDirectory(Path.Combine(fileProvider.Root, "Components"));
            Directory.CreateDirectory(Path.Combine(fileProvider.Root, "Samples"));
            fileProvider.Add(Path.Combine("Components", "Routes.razor"), "<h1>Routes</h1>");
            fileProvider.Add(Path.Combine("Samples", "Routes.razor"), "<h1>Sample routes</h1>");

            var exclusion = excludeAfterResolution
                ? """
                  <Target Name="ExcludeSampleRoutes" AfterTargets="ResolveRazorComponentInputs">
                    <ItemGroup>
                      <RazorComponent Remove="Samples\Routes.razor" />
                    </ItemGroup>
                  </Target>
                  """
                : """
                  <ItemGroup>
                    <Content Remove="Samples\**" />
                  </ItemGroup>
                  """;

            var projectContext = GetRazorTestProjectContext(fileProvider, exclusion);

            Assert.Equal(Path.Combine("Components", "Routes.razor"), Assert.Single(projectContext.RazorComponentItems));
        }

        [Theory]
        [InlineData("Microsoft.NET.Sdk", false)]
        [InlineData("Microsoft.NET.Sdk.Web", true)]
        public void TestProjectContextDistinguishesUnavailableRazorItemsFromResolvedEmptyList(
            string sdk, bool resolvesRazorItems)
        {
            using var fileProvider = new TemporaryFileProvider();
            fileProvider.Add("Routes.razor", "<h1>Routes</h1>");
            var content = resolvesRazorItems
                ? """<Content Remove="Routes.razor" />"""
                : """<Content Include="Routes.razor" />""";

            var projectContext = GetRazorTestProjectContext(fileProvider, $"<ItemGroup>{content}</ItemGroup>", sdk);

            if (resolvesRazorItems)
            {
                Assert.Empty(projectContext.RazorComponentItems);
            }
            else
            {
                Assert.Null(projectContext.RazorComponentItems);
            }
        }

        [Theory]
        [InlineData("Microsoft.NET.Sdk", false)]
        [InlineData("Microsoft.NET.Sdk.Razor", true)]
        public void TestProjectContextCollectsReferencedRazorItemsForLinkedRoutes(string referenceSdk, bool isRazorReference)
        {
            using var fileProvider = new TemporaryFileProvider();
            var routes = isRazorReference ? Path.Combine("Components", "Routes.razor") : "Routes.razor";
            var linkedRoutes = Path.Combine("Library", routes);
            Directory.CreateDirectory(Path.Combine(fileProvider.Root, Path.GetDirectoryName(linkedRoutes)));
            fileProvider.Add(linkedRoutes, "<h1>Routes</h1>");

            if (isRazorReference)
            {
                Directory.CreateDirectory(Path.Combine(fileProvider.Root, "Library", "Samples"));
                fileProvider.Add(Path.Combine("Library", "Samples", "Routes.razor"), "<h1>Sample routes</h1>");
            }

            var referenceItems = isRazorReference
                ? """
                  <FrameworkReference Include="Microsoft.AspNetCore.App" />
                  <Content Remove="Samples\**" />
                  """
                : """<Content Include="Routes.razor" />""";
            fileProvider.Add(Path.Combine("Library", "Library.csproj"), $"""
                <Project Sdk="{referenceSdk}">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    {referenceItems}
                  </ItemGroup>
                </Project>
                """);

            var projectContext = GetRazorTestProjectContext(fileProvider, $"""
                <ItemGroup>
                  <ProjectReference Include="Library\Library.csproj" BuildReference="false" />
                  <Content Remove="Library\**" />
                  <Content Include="{linkedRoutes}" Link="Components\Routes.razor" />
                </ItemGroup>
                """);

            Assert.Equal(linkedRoutes, Assert.Single(projectContext.RazorComponentItems));
            var reference = Assert.Single(projectContext.ProjectReferenceInformation);
            if (isRazorReference)
            {
                Assert.Equal(routes, Assert.Single(reference.RazorComponentItems));
            }
            else
            {
                Assert.Empty(reference.RazorComponentItems);
            }
        }

        private CommonProjectContext GetRazorTestProjectContext(
            TemporaryFileProvider fileProvider, string projectBody, string sdk = "Microsoft.NET.Sdk.Web")
        {
            var taskPath = Path.Combine("toolAssets", "net8.0", "Microsoft.VisualStudio.Web.CodeGeneration.Msbuild.dll");
            Directory.CreateDirectory(Path.Combine(fileProvider.Root, Path.GetDirectoryName(taskPath)));
            fileProvider.Copy(typeof(ProjectContextWriter).Assembly.Location, taskPath);
            fileProvider.Add("TestCodeGeneration.targets", MsBuildProjectStrings.ProjectContextWriterMsbuildHelperText);
            fileProvider.Add(MsBuildProjectStrings.RootProjectName, $"""
                <Project Sdk="{sdk}">
                  <Import Project="TestCodeGeneration.targets" />
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                  </PropertyGroup>
                  {projectBody}
                </Project>
                """);

            return Assert.IsType<CommonProjectContext>(GetProjectContext(
                Path.Combine(fileProvider.Root, MsBuildProjectStrings.RootProjectName), true));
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
