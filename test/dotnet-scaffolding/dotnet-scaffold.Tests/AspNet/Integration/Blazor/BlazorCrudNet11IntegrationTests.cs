// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Threading.Tasks;
using Microsoft.DotNet.Tools.Scaffold.Tests.Helpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Integration.Blazor;

public class BlazorCrudNet11IntegrationTests : BlazorCrudIntegrationTestsBase
{
    protected override string TargetFramework => "net11.0";
    protected override string TestClassName => nameof(BlazorCrudNet11IntegrationTests);

    [Fact]
    public async Task Scaffold_BlazorCrud_RestoreFailureStopsBeforeGeneratingFiles()
    {
        using var project = new BlazorTestProject(TargetFramework);
        project.AddWebAssemblyClient("11.0.*-*", usesInteractiveServer: false);
        File.WriteAllText(Path.Combine(project.ProjectDirectory, "TestModel.cs"),
            ScaffoldCliHelper.GetModelClassContent("TestProject", "TestModel"));
        File.WriteAllText(project.ProjectPath, File.ReadAllText(project.ProjectPath).Replace(
            "</Project>", """
            <ItemGroup>
              <PackageReference Include="Scaffolding.Missing.RestoreRegression" Version="1.0.0" />
            </ItemGroup>
            </Project>
            """));
        File.WriteAllText(Path.Combine(project.ProjectDirectory, "NuGet.config"),
            "<configuration><packageSources><clear /></packageSources></configuration>");
        var programPath = Path.Combine(project.ProjectDirectory, "Program.cs");
        var originalProgram = File.ReadAllText(programPath);
        var originalProject = File.ReadAllText(project.ProjectPath);

        var (exitCode, output, error) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework, "blazor-crud",
            "--project", project.ProjectPath,
            "--model", "TestModel",
            "--dataContext", "TestDbContext",
            "--dbProvider", "sqlite-efcore",
            "--page", "CRUD",
            "--prerelease");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("Unable to restore", output + error);
        Assert.Equal(originalProgram, File.ReadAllText(programPath));
        Assert.Equal(originalProject, File.ReadAllText(project.ProjectPath));
        Assert.False(Directory.Exists(Path.Combine(project.ProjectDirectory, "Components", "Pages", "TestModelPages")));
        Assert.False(File.Exists(Path.Combine(project.ProjectDirectory, "Data", "TestDbContext.cs")));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scaffold_BlazorCrud_PreservesWebAssemblyInteractivity(bool restoreFirst)
    {
        using var project = new BlazorTestProject(TargetFramework);
        project.AddWebAssemblyClient("11.0.*-*", usesInteractiveServer: false);
        File.WriteAllText(Path.Combine(project.ProjectDirectory, "TestModel.cs"),
            ScaffoldCliHelper.GetModelClassContent("TestProject", "TestModel"));
        File.AppendAllText(Path.Combine(project.ProjectDirectory, "Components", "_Imports.razor"),
            "@using TestProject.Components.Layout\n");
        Assert.False(File.Exists(Path.Combine(project.ProjectDirectory, "obj", "project.assets.json")));
        if (restoreFirst)
        {
            var (exitCode, output, error) = await ScaffoldCliHelper.RunBuildForFrameworkAsync(project.ProjectDirectory, TargetFramework);
            Assert.True(exitCode == 0, $"Project should build before scaffolding.\n{output}\n{error}");
        }

        var (cliExitCode, cliOutput, cliError) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework, "blazor-crud",
            "--project", project.ProjectPath,
            "--model", "TestModel",
            "--dataContext", "TestDbContext",
            "--dbProvider", "sqlite-efcore",
            "--page", "CRUD",
            "--prerelease");
        Assert.True(cliExitCode == 0, $"CLI scaffold should succeed.\n{cliOutput}\n{cliError}");

        var program = File.ReadAllText(Path.Combine(project.ProjectDirectory, "Program.cs"));
        Assert.Contains("AddInteractiveWebAssemblyComponents()", program);
        Assert.Contains("AddInteractiveWebAssemblyRenderMode()", program);
        Assert.DoesNotContain("AddInteractiveServerComponents()", program);
        Assert.DoesNotContain("AddInteractiveServerRenderMode()", program);
        Assert.True(File.Exists(Path.Combine(project.ProjectDirectory, "Components", "Pages", "TestModelPages", "Index.razor")));

        var (afterExitCode, afterOutput, afterError) = await ScaffoldCliHelper.RunBuildForFrameworkAsync(project.ProjectDirectory, TargetFramework);
        Assert.True(afterExitCode == 0, $"Project should build after scaffolding.\n{afterOutput}\n{afterError}");
    }

    [Fact]
    public async Task Scaffold_BlazorCrud_Net11_CliInvocation()
    {
        var projectContent = ProjectContent.Replace(
            "</PropertyGroup>",
            "    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>\n  </PropertyGroup>");
        File.WriteAllText(_testProjectPath, projectContent);
        File.WriteAllText(Path.Combine(_testProjectDir, "Program.cs"), ScaffoldCliHelper.GetBlazorProgramCs("TestProject"));
        var modelsDir = Path.Combine(_testProjectDir, "Models");
        Directory.CreateDirectory(modelsDir);
        File.WriteAllText(Path.Combine(modelsDir, "TestModel.cs"), @"namespace TestProject.Models;

public class TestModel
{
    public int Id { get; set; }
    public EmploymentType EmploymentType { get; set; }
    public EmploymentType? OptionalEmploymentType { get; set; }
}

public enum EmploymentType
{
    Permanent,
    Contract
}
");

        // Set up Blazor project structure required for scaffolded code to compile
        var componentsDir = Path.Combine(_testProjectDir, "Components");
        Directory.CreateDirectory(componentsDir);
        File.WriteAllText(Path.Combine(componentsDir, "_Imports.razor"), ScaffoldCliHelper.GetBlazorImportsRazor());
        File.WriteAllText(Path.Combine(componentsDir, "App.razor"), ScaffoldCliHelper.GetBlazorAppRazor());
        File.WriteAllText(Path.Combine(componentsDir, "Routes.razor"), ScaffoldCliHelper.GetBlazorRoutesRazor());

        // Write NuGet.config with preview feeds so net11.0 packages can be resolved
        File.WriteAllText(Path.Combine(_testProjectDir, "NuGet.config"), ScaffoldCliHelper.PreviewNuGetConfig);

        var (beforeExitCode, beforeOutput, beforeError) = await RunBuildAsync(_testProjectDir);
        Assert.True(beforeExitCode == 0, $"Project should build before scaffolding.\nOutput: {beforeOutput}\nError: {beforeError}");

        var (cliExitCode, cliOutput, cliError) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework,
            "blazor-crud",
            "--project", _testProjectPath,
            "--model", "TestModel",
            "--dataContext", "TestDbContext",
            "--dbProvider", "sqlite-efcore",
            "--page", "CRUD",
            "--prerelease");
        Assert.True(cliExitCode == 0, $"CLI scaffold should succeed.\nOutput: {cliOutput}\nError: {cliError}");

        // Assert — expected files were created.
        var blazorPagesDir = Path.Combine(_testProjectDir, "Components", "Pages", "TestModelPages");
        Assert.True(Directory.Exists(blazorPagesDir),
            $"Components/Pages/TestModelPages directory should be created.\nOutput: {cliOutput}\nError: {cliError}");
        foreach (var page in new[] { "Create.razor", "Delete.razor", "Details.razor", "Edit.razor", "Index.razor" })
        {
            Assert.True(File.Exists(Path.Combine(blazorPagesDir, page)), $"Blazor page '{page}' should be created.");
        }

        var createContent = File.ReadAllText(Path.Combine(blazorPagesDir, "Create.razor"));
        Assert.Contains("<InputSelect id=\"employmenttype\"", createContent);
        Assert.Contains("<InputSelect id=\"optionalemploymenttype\"", createContent);

        var editContent = File.ReadAllText(Path.Combine(blazorPagesDir, "Edit.razor")).Replace("\r\n", "\n");
        Assert.Contains("[SupplyParameterFromForm]\n    private TestModel? TestModel", editContent);
        Assert.Contains("[PersistentState]\n    public TestModel? TestModelState", editContent);
        Assert.Contains("TestModel ??= TestModelState ??= await context.", editContent);
        Assert.True(File.Exists(Path.Combine(_testProjectDir, "Data", "TestDbContext.cs")),
            "DbContext file 'Data/TestDbContext.cs' should be created.");
        var programContent = File.ReadAllText(Path.Combine(_testProjectDir, "Program.cs"));
        Assert.Contains("TestDbContext", programContent);

        // Assert no NuGet errors during scaffolding
        var combinedOutput = cliOutput + cliError;
        Assert.False(combinedOutput.Contains("error: NU"),
            $"Scaffolding should not produce NuGet errors for {TargetFramework}.\nOutput: {cliOutput}\nError: {cliError}");
        Assert.False(combinedOutput.Contains("Failed"),
            $"Scaffolding should not contain failures for {TargetFramework}.\nOutput: {cliOutput}\nError: {cliError}");

        // Verify project builds after scaffolding
        var (afterExitCode, afterOutput, afterError) = await RunBuildAsync(_testProjectDir);
        Assert.True(afterExitCode == 0, $"Project should still build after scaffolding.\nOutput: {afterOutput}\nError: {afterError}");
    }
}
