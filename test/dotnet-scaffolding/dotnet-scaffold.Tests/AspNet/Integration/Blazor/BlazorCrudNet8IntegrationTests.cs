// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.DotNet.Tools.Scaffold.Tests.Helpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Integration.Blazor;

public class BlazorCrudNet8IntegrationTests : BlazorCrudIntegrationTestsBase
{
    protected override string TargetFramework => "net8.0";
    protected override string TestClassName => nameof(BlazorCrudNet8IntegrationTests);

    private const string BuilderDeclaration = "var builder = WebApplication.CreateBuilder(args);";

    [Fact]
    public async Task Scaffold_BlazorCrud_Net8_CliInvocation()
    {
        var programContent = await ScaffoldBlazorCrudAndVerifyAsync(ScaffoldCliHelper.GetBlazorProgramCs("TestProject"));

        Assert.Contains("builder.Configuration.GetConnectionString", programContent);
        Assert.Contains("builder.Services.AddDbContextFactory<TestDbContext>", programContent);
    }

    [Theory]
    [InlineData("UnrelatedLookupBeforeDeclaration",
        "var reportingConnection = builder.Configuration.GetConnectionString(\"Reporting\");\nvar connectionString = builder.Configuration.GetConnectionString(\"TestDbContext\") ?? throw new InvalidOperationException(\"x\");")]
    [InlineData("ExplicitlyTypedDeclaration",
        "string connectionString = builder.Configuration.GetConnectionString(\"TestDbContext\") ?? throw new InvalidOperationException(\"x\");")]
    public async Task Scaffold_BlazorCrud_Net8_ExistingConnectionString(string scenario, string connectionStringStatements)
    {
        var originalProgramCs = ScaffoldCliHelper.GetBlazorProgramCs("TestProject");
        var programCs = originalProgramCs.Replace(BuilderDeclaration, BuilderDeclaration + "\n" + connectionStringStatements);
        Assert.NotEqual(originalProgramCs, programCs);

        var programContent = await ScaffoldBlazorCrudAndVerifyAsync(programCs);

        Assert.Equal(1, CountOccurrences(programContent, "AddDbContextFactory<TestDbContext>"));
        switch (scenario)
        {
            case "UnrelatedLookupBeforeDeclaration":
                var declarationIndex = programContent.IndexOf("var connectionString =", StringComparison.Ordinal);
                Assert.True(declarationIndex >= 0, $"Program.cs should keep the connectionString declaration.\n{programContent}");
                Assert.True(programContent.IndexOf("AddDbContextFactory<TestDbContext>", StringComparison.Ordinal) > declarationIndex,
                    $"AddDbContextFactory<TestDbContext> should be inserted after the connectionString declaration.\n{programContent}");
                break;
            case "ExplicitlyTypedDeclaration":
                Assert.Equal(1, CountOccurrences(programContent, "connectionString ="));
                break;
            default:
                throw new ArgumentOutOfRangeException(nameof(scenario), scenario, "Unknown scenario.");
        }
    }

    private async Task<string> ScaffoldBlazorCrudAndVerifyAsync(string programCs)
    {
        // Arrange — set up project with Blazor Program.cs, model class, and Blazor structure
        File.WriteAllText(_testProjectPath, ProjectContent);
        File.WriteAllText(Path.Combine(_testProjectDir, "NuGet.config"), ScaffoldCliHelper.StableNuGetConfig);
        File.WriteAllText(Path.Combine(_testProjectDir, "Program.cs"), programCs);
        var modelsDir = Path.Combine(_testProjectDir, "Models");
        Directory.CreateDirectory(modelsDir);
        File.WriteAllText(Path.Combine(modelsDir, "TestModel.cs"), ScaffoldCliHelper.GetModelClassContent("TestProject", "TestModel"));

        // Set up Blazor project structure required for scaffolded code to compile
        var componentsDir = Path.Combine(_testProjectDir, "Components");
        Directory.CreateDirectory(componentsDir);
        File.WriteAllText(Path.Combine(componentsDir, "_Imports.razor"), ScaffoldCliHelper.GetBlazorImportsRazor());
        File.WriteAllText(Path.Combine(componentsDir, "App.razor"), ScaffoldCliHelper.GetBlazorAppRazor());
        File.WriteAllText(Path.Combine(componentsDir, "Routes.razor"), ScaffoldCliHelper.GetBlazorRoutesRazor());

        // Verify project builds before scaffolding
        var (beforeExitCode, beforeOutput, beforeError) = await RunBuildAsync(_testProjectDir);
        Assert.True(beforeExitCode == 0,
            $"Project should build before scaffolding.\nOutput: {beforeOutput}\nError: {beforeError}");

        // Act — invoke CLI: dotnet scaffold aspnet blazor-crud
        var (cliExitCode, cliOutput, cliError) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework,
            "blazor-crud",
            "--project", _testProjectPath,
            "--model", "TestModel",
            "--dataContext", "TestDbContext",
            "--dbProvider", "sqlite-efcore",
            "--page", "CRUD");
        Assert.True(cliExitCode == 0, $"CLI scaffold should succeed.\nOutput: {cliOutput}\nError: {cliError}");

        // Assert — expected files were created.
        var blazorPagesDir = Path.Combine(_testProjectDir, "Components", "Pages", "TestModelPages");
        Assert.True(Directory.Exists(blazorPagesDir), $"Blazor pages directory '{blazorPagesDir}' should be created.");
        foreach (var page in new[] { "Create.razor", "Delete.razor", "Details.razor", "Edit.razor", "Index.razor" })
        {
            var pagePath = Path.Combine(blazorPagesDir, page);
            Assert.True(File.Exists(pagePath), $"Blazor page '{page}' should be created.");
            Assert.False(string.IsNullOrWhiteSpace(File.ReadAllText(pagePath)), $"Blazor page '{page}' should not be empty.");
        }

        Assert.True(File.Exists(Path.Combine(_testProjectDir, "Data", "TestDbContext.cs")),
            "DbContext file 'Data/TestDbContext.cs' should be created.");

        // Assert — no NuGet errors and project builds after scaffolding
        Assert.False(cliOutput.Contains("error: NU"),
            $"Scaffolding should not produce NuGet errors for {TargetFramework}.\nOutput: {cliOutput}");
        var (afterExitCode, afterOutput, afterError) = await RunBuildAsync(_testProjectDir);
        Assert.True(afterExitCode == 0,
            $"Project should still build after scaffolding.\nOutput: {afterOutput}\nError: {afterError}");

        return File.ReadAllText(Path.Combine(_testProjectDir, "Program.cs"));
    }

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
