// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.DotNet.Tools.Scaffold.Tests.Helpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Integration.Identity;

public class BlazorIdentityLayoutIntegrationTests : BlazorIdentityIntegrationTestsBase
{
    protected override string TargetFramework => "net8.0";
    protected override string TestClassName => nameof(BlazorIdentityLayoutIntegrationTests);

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Scaffold_BlazorIdentity_UsesExistingServerLayout(bool hasSharedLayout)
    {
        File.WriteAllText(_testProjectPath, ProjectContent);
        File.WriteAllText(Path.Combine(_testProjectDir, "NuGet.config"), ScaffoldCliHelper.StableNuGetConfig);
        File.WriteAllText(Path.Combine(_testProjectDir, "Program.cs"), """
            using TestProject.Components;

            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddRazorComponents().AddInteractiveServerComponents();
            var app = builder.Build();
            app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
            app.Run();
            """);
        ScaffoldCliHelper.SetupBlazorProjectStructure(_testProjectDir);
        if (hasSharedLayout)
        {
            var sharedDirectory = Directory.CreateDirectory(Path.Combine(_testProjectDir, "Shared"));
            File.WriteAllText(Path.Combine(sharedDirectory.FullName, "MainLayout.razor"),
                ScaffoldCliHelper.GetMainLayoutRazor());
        }

        var (exitCode, output, error) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework,
            "blazor-identity",
            "--project", _testProjectPath,
            "--dataContext", "TestDbContext",
            "--dbProvider", "sqlite-efcore");

        Assert.True(exitCode == 0, $"CLI scaffold should succeed.\nOutput: {output}\nError: {error}");
        Assert.Contains("@layout TestProject.Components.Layout.MainLayout",
            File.ReadAllText(Path.Combine(_testProjectDir, "Components", "Account", "Shared", "AccountLayout.razor")));
        Assert.True(File.Exists(Path.Combine(_testProjectDir, "Data", "ApplicationUser.cs")));
        Assert.True(File.Exists(Path.Combine(_testProjectDir, "Components", "Account", "Pages", "Login.razor")));

        var (buildExitCode, buildOutput, buildError) = await RunBuildAsync(_testProjectDir);
        Assert.True(buildExitCode == 0,
            $"Project should build after scaffolding.\nOutput: {buildOutput}\nError: {buildError}");
    }

    [Fact]
    public async Task Scaffold_BlazorIdentity_ClassicDottedNet8ProjectFailsWithoutMutations()
    {
        var projectDirectory = Directory.CreateDirectory(Path.Combine(_testDirectory, "Blazor.Identity")).FullName;
        var projectPath = Path.Combine(projectDirectory, "Blazor.Identity.csproj");
        File.WriteAllText(projectPath, ProjectContent.Replace("</Project>", """
              <ItemGroup>
                <PackageReference Include="Microsoft.AspNetCore.Identity.EntityFrameworkCore" Version="8.0.8" />
                <PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" Version="8.0.8" />
                <PackageReference Include="Microsoft.EntityFrameworkCore.Tools" Version="8.0.8" />
                <PackageReference Include="Microsoft.VisualStudio.Web.CodeGeneration.Design" Version="8.0.4" />
              </ItemGroup>
            </Project>
            """));
        File.WriteAllText(Path.Combine(projectDirectory, "Program.cs"), """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddRazorPages();
            builder.Services.AddServerSideBlazor();
            var app = builder.Build();
            app.MapBlazorHub();
            app.MapFallbackToPage("/_Host");
            app.Run();
            """);
        File.WriteAllText(Path.Combine(projectDirectory, "_Imports.razor"), """
            @using Microsoft.AspNetCore.Components
            @using Microsoft.AspNetCore.Components.Routing
            @using Blazor.Identity.Shared
            """);
        File.WriteAllText(Path.Combine(projectDirectory, "App.razor"), """
            <Router AppAssembly="typeof(Program).Assembly">
                <Found Context="routeData">
                    <RouteView RouteData="routeData" DefaultLayout="typeof(MainLayout)" />
                </Found>
            </Router>
            """);
        var sharedDirectory = Directory.CreateDirectory(Path.Combine(projectDirectory, "Shared"));
        File.WriteAllText(Path.Combine(sharedDirectory.FullName, "MainLayout.razor"),
            "@inherits LayoutComponentBase\n@Body");
        var pagesDirectory = Directory.CreateDirectory(Path.Combine(projectDirectory, "Pages"));
        File.WriteAllText(Path.Combine(pagesDirectory.FullName, "_Host.cshtml"), """
            @page "/"
            @namespace Blazor.Identity.Pages
            @addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers
            <component type="typeof(Blazor.Identity.App)" render-mode="ServerPrerendered" />
            """);
        var originalEntries = Directory.GetFileSystemEntries(_testDirectory, "*", SearchOption.AllDirectories)
            .OrderBy(path => path).ToArray();
        var originalFiles = Directory.GetFiles(_testDirectory, "*", SearchOption.AllDirectories)
            .ToDictionary(path => path, File.ReadAllText);

        var (exitCode, output, error) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework, "blazor-identity", "--project", projectPath,
            "--dataContext", "IdentityDataContext", "--dbProvider", "sqlite-efcore", "--overwrite");

        Assert.NotEqual(0, exitCode);
        Assert.Contains("Classic Blazor Server", output + error);
        Assert.Contains("AddRazorComponents and MapRazorComponents", output + error);
        Assert.Equal(originalEntries, Directory.GetFileSystemEntries(_testDirectory, "*", SearchOption.AllDirectories)
            .OrderBy(path => path).ToArray());
        foreach (var file in originalFiles)
        {
            Assert.Equal(file.Value, File.ReadAllText(file.Key));
        }
    }
}
