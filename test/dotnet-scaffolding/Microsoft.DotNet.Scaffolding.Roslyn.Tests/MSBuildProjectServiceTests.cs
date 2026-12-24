// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Roslyn.Services;
using Xunit;

namespace Microsoft.DotNet.Scaffolding.Roslyn.Tests;

public class MSBuildProjectServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(AppContext.BaseDirectory, nameof(MSBuildProjectServiceTests), Guid.NewGuid().ToString());
    private readonly string _projectPath;

    public MSBuildProjectServiceTests()
    {
        Directory.CreateDirectory(_directory);
        _projectPath = Path.Combine(_directory, "Server.csproj");
    }

    [Fact]
    public void TryGetProjectReferences_EvaluatesImportedPropertiesAndConditions()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "Imports"));
        File.WriteAllText(Path.Combine(_directory, "Imports", "References.props"), """
            <Project>
              <ItemGroup>
                <ProjectReference Include="$(ClientDirectory)/Client.csproj" Condition="'$(IncludeClient)' == 'true'" />
                <ProjectReference Include="Excluded.csproj" Condition="'$(IncludeClient)' != 'true'" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(_projectPath, """
            <Project>
              <PropertyGroup>
                <ClientDirectory>../RelocatedClient</ClientDirectory>
                <IncludeClient>true</IncludeClient>
              </PropertyGroup>
              <Import Project="Imports/References.props" />
            </Project>
            """);

        var service = new MSBuildProjectService(_projectPath);

        Assert.True(service.TryGetProjectReferences(out var references, out var error), error);
        Assert.Null(error);
        Assert.Equal(Path.GetFullPath(Path.Combine(_directory, "..", "RelocatedClient", "Client.csproj")), Assert.Single(references));
        Assert.True(
            service.TryGetEvaluatedProperties(["ClientDirectory", "IncludeClient"], out var properties, out error),
            error);
        Assert.Equal("../RelocatedClient", properties["ClientDirectory"]);
        Assert.Equal("true", properties["IncludeClient"]);
    }

    [Fact]
    public void TryGetCSharpSources_UsesTargetFrameworkImportsExclusionsAndParseOptions()
    {
        Directory.CreateDirectory(Path.Combine(_directory, "Samples"));
        File.WriteAllText(Path.Combine(_directory, "Hosting.cs"), "builder.Services.AddServerSideBlazor();");
        File.WriteAllText(Path.Combine(_directory, "Samples", "Excluded.cs"), "app.MapRazorComponents<App>();");
        var linkedSource = Path.Combine(_directory, "Linked.cs");
        File.WriteAllText(linkedSource, "app.MapBlazorHub();");
        File.WriteAllText(Path.Combine(_directory, "Sources.props"), """
            <Project>
              <ItemGroup>
                <Compile Include="**/*.cs" />
                <Compile Remove="Samples/**/*.cs;Linked.cs" />
                <Compile Include="$(MSBuildThisFileDirectory)Linked.cs" Condition="'$(TargetFramework)' == 'net8.0'" />
              </ItemGroup>
              <PropertyGroup Condition="'$(TargetFramework)' == 'net8.0'">
                <DefineConstants>CLASSIC_HOSTING;CUSTOM_SYMBOL</DefineConstants>
                <LangVersion>preview</LangVersion>
              </PropertyGroup>
            </Project>
            """);
        File.WriteAllText(_projectPath, """
            <Project>
              <PropertyGroup><TargetFrameworks>net9.0;net8.0</TargetFrameworks></PropertyGroup>
              <Import Project="Sources.props" />
            </Project>
            """);

        var service = new MSBuildProjectService(_projectPath);

        Assert.True(service.TryGetCSharpSources(out var sources, out var options, out var error), error);
        Assert.Equal(2, sources.Count);
        Assert.Contains(Path.Combine(_directory, "Hosting.cs"), sources);
        Assert.Contains(linkedSource, sources);
        Assert.DoesNotContain(Path.Combine(_directory, "Samples", "Excluded.cs"), sources);
        Assert.Contains("CLASSIC_HOSTING", options.PreprocessorSymbolNames);
        Assert.Contains("CUSTOM_SYMBOL", options.PreprocessorSymbolNames);
        Assert.Equal(LanguageVersion.Preview, options.LanguageVersion);
        Assert.False(Directory.Exists(Path.Combine(_directory, "obj")));
    }

    [Fact]
    public void TryGetEvaluatedItems_EvaluatesImportedConditionalItemsAndReportsDefiningFile()
    {
        var importPath = Path.Combine(_directory, "Packages.props");
        File.WriteAllText(importPath, """
            <Project>
              <ItemGroup>
                <PackageReference Include="Imported.Package" Condition="'$(UseImported)' == 'true'" />
                <PackageReference Include="Excluded.Package" Condition="'$(UseImported)' != 'true'" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(_projectPath, """
            <Project>
              <PropertyGroup><UseImported>true</UseImported></PropertyGroup>
              <Import Project="Packages.props" />
              <ItemGroup>
                <PackageReference Include="Direct.Package" />
                <Content Include="App.razor" />
              </ItemGroup>
            </Project>
            """);

        var service = new MSBuildProjectService(_projectPath);

        Assert.True(service.TryGetEvaluatedItems(["PackageReference"], out var items, out var error), error);
        Assert.Null(error);
        Assert.Collection(items,
            item => Assert.Equal(new EvaluatedProjectItem("PackageReference", "Imported.Package", importPath), item),
            item => Assert.Equal(new EvaluatedProjectItem("PackageReference", "Direct.Package", _projectPath), item));
    }

    [Theory]
    [InlineData("<Project><Import Project=\"Missing.props\" /></Project>", "Missing.props")]
    [InlineData("<Project Sdk=\"Scaffolding.Missing.Sdk\" />", "Scaffolding.Missing.Sdk")]
    public void TryGetProjectReferences_ReportsEvaluationFailure(string projectContent, string expectedDiagnostic)
    {
        File.WriteAllText(_projectPath, projectContent);
        var service = new MSBuildProjectService(_projectPath);

        // A prior permissive evaluation must not hide a required import or SDK failure.
        service.GetProjectCapabilities();

        Assert.False(service.TryGetProjectReferences(out var references, out var error));
        Assert.Empty(references);
        Assert.Contains(expectedDiagnostic, error);
        Assert.False(service.TryGetEvaluatedProperties(["RootNamespace"], out var properties, out error));
        Assert.Empty(properties);
        Assert.Contains(expectedDiagnostic, error);
        Assert.False(service.TryGetEvaluatedItems(["PackageReference"], out var items, out error));
        Assert.Empty(items);
        Assert.Contains(expectedDiagnostic, error);
        Assert.False(service.TryGetCSharpSources(out var sources, out _, out error));
        Assert.Empty(sources);
        Assert.Contains(expectedDiagnostic, error);

        File.WriteAllText(_projectPath, "<Project />");
        Assert.True(service.TryGetProjectReferences(out references, out error), error);
        Assert.Empty(references);
        Assert.Null(error);
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }
}
