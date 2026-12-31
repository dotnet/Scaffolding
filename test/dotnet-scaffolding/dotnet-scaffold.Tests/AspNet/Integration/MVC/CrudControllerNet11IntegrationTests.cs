// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.DotNet.Tools.Scaffold.Tests.Helpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Integration.MVC;

public class CrudControllerNet11IntegrationTests : CrudControllerIntegrationTestsBase
{
    protected override string TargetFramework => "net11.0";
    protected override string TestClassName => nameof(CrudControllerNet11IntegrationTests);

    [Fact]
    public async Task Scaffold_MvcControllerCrud_Net11_CliInvocation()
    {
        var projectContent = ProjectContent.Replace(
            "</PropertyGroup>",
            "    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>\n  </PropertyGroup>");
        File.WriteAllText(_testProjectPath, projectContent);

        // Write NuGet.config with preview feeds so net11.0 packages can be resolved
        File.WriteAllText(Path.Combine(_testProjectDir, "NuGet.config"), ScaffoldCliHelper.PreviewNuGetConfig);
        File.WriteAllText(Path.Combine(_testProjectDir, "Program.cs"), ScaffoldCliHelper.GetMinimalProgramCs());
        var modelsDir = Path.Combine(_testProjectDir, "Models");
        Directory.CreateDirectory(modelsDir);
        File.WriteAllText(Path.Combine(modelsDir, "TestModel.cs"), ScaffoldCliHelper.GetModelClassContent("TestProject", "TestModel"));

        var (beforeExitCode, _, beforeError) = await RunBuildAsync(_testProjectDir);
        Assert.True(beforeExitCode == 0, $"Project should build before scaffolding. Error: {beforeError}");

        var (cliExitCode, cliOutput, cliError) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework,
            "mvccontroller-crud",
            "--project", _testProjectPath,
            "--model", "TestModel",
            "--controller", "TestController",
            "--dataContext", "TestDbContext",
            "--dbProvider", "sqlite-efcore",
            "--views",
            "--prerelease");
        Assert.True(cliExitCode == 0, $"CLI scaffold should succeed.\nOutput: {cliOutput}\nError: {cliError}");

        Assert.DoesNotContain("An error occurred", cliOutput);
        Assert.DoesNotContain("Failed", cliOutput);
        Assert.True(File.Exists(Path.Combine(_testProjectDir, "Controllers", "TestController.cs")),
            "Controller file 'Controllers/TestController.cs' should be created.");
        Assert.True(File.Exists(Path.Combine(_testProjectDir, "Data", "TestDbContext.cs")),
            "DbContext file 'Data/TestDbContext.cs' should be created.");
        var viewsDir = Path.Combine(_testProjectDir, "Views", "Test");
        Assert.True(Directory.Exists(viewsDir), "Views/Test directory should be created.");
        Assert.False(Directory.Exists(Path.Combine(_testProjectDir, "Views", "TestModel")));
        foreach (var view in new[] { "Create.cshtml", "Delete.cshtml", "Details.cshtml", "Edit.cshtml", "Index.cshtml" })
        {
            Assert.True(File.Exists(Path.Combine(viewsDir, view)), $"View '{view}' should be created.");
        }
        Assert.True(File.Exists(Path.Combine(_testProjectDir, "Views", "Shared", "_ValidationScriptsPartial.cshtml")),
            "_ValidationScriptsPartial.cshtml should be created.");
        var programContent = File.ReadAllText(Path.Combine(_testProjectDir, "Program.cs"));
        Assert.Contains("TestDbContext", programContent);

        Assert.DoesNotContain("error: NU", cliOutput);
        var (afterExitCode, afterOutput, afterError) = await RunBuildAsync(_testProjectDir);
        Assert.True(afterExitCode == 0, $"Project should still build after scaffolding.\nOutput: {afterOutput}\nError: {afterError}");
    }

    [Fact]
    public async Task Scaffold_MvcControllerCrud_WithExistingDbContextAndDefaultConnection_DoesNotAddUnusedConnectionString()
    {
        var projectContent = ProjectContent.Replace(
            "</PropertyGroup>",
            "    <TreatWarningsAsErrors>false</TreatWarningsAsErrors>\n  </PropertyGroup>");
        File.WriteAllText(_testProjectPath, projectContent);
        File.WriteAllText(Path.Combine(_testProjectDir, "NuGet.config"), ScaffoldCliHelper.PreviewNuGetConfig);

        var appSettingsPath = Path.Combine(_testProjectDir, "appsettings.json");
        const string expectedDefaultConnection = "Data Source=aspnet-TestProject.db";
        const string initialAppSettings = """
            {
              "ConnectionStrings": {
                "DefaultConnection": "Data Source=aspnet-TestProject.db"
              }
            }
            """;
        File.WriteAllText(appSettingsPath, initialAppSettings);

        var dataDir = Path.Combine(_testProjectDir, "Data");
        Directory.CreateDirectory(dataDir);
        File.WriteAllText(Path.Combine(dataDir, "ApplicationDbContext.cs"), """
            using Microsoft.EntityFrameworkCore;

            namespace TestProject.Data;

            public class ApplicationDbContext : DbContext
            {
                public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
                    : base(options)
                {
                }
            }
            """);

        var modelsDir = Path.Combine(_testProjectDir, "Models");
        Directory.CreateDirectory(modelsDir);
        File.WriteAllText(Path.Combine(modelsDir, "TestModel.cs"), ScaffoldCliHelper.GetModelClassContent("TestProject", "TestModel"));

        var programPath = Path.Combine(_testProjectDir, "Program.cs");
        File.WriteAllText(programPath, """
            using Microsoft.EntityFrameworkCore;
            using TestProject.Data;

            var builder = WebApplication.CreateBuilder(args);
            var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? throw new InvalidOperationException("Connection string 'DefaultConnection' not found.");
            builder.Services.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlite(connectionString));
            builder.Services.AddControllersWithViews();
            var app = builder.Build();
            app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
            app.Run();
            """);

        var (cliExitCode, cliOutput, cliError) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework,
            "mvccontroller-crud",
            "--project", _testProjectPath,
            "--model", "TestModel",
            "--controller", "TestController",
            "--dataContext", "ApplicationDbContext",
            "--dbProvider", "sqlite-efcore",
            "--views",
            "--prerelease");
        Assert.True(cliExitCode == 0, $"CLI scaffold should succeed.\nOutput: {cliOutput}\nError: {cliError}");

        Assert.True(File.Exists(Path.Combine(_testProjectDir, "Controllers", "TestController.cs")));
        Assert.True(Directory.Exists(Path.Combine(_testProjectDir, "Views", "Test")));

        using var settings = JsonDocument.Parse(File.ReadAllText(appSettingsPath));
        var connectionStrings = settings.RootElement.GetProperty("ConnectionStrings");
        Assert.True(connectionStrings.TryGetProperty("DefaultConnection", out var defaultConnection));
        Assert.Equal(expectedDefaultConnection, defaultConnection.GetString());
        Assert.False(connectionStrings.TryGetProperty("ApplicationDbContext", out _),
            "appsettings.json should not be modified with an unused 'ApplicationDbContext' connection string when startup already uses 'DefaultConnection'.");

        var programContent = File.ReadAllText(programPath);
        Assert.Contains("builder.Configuration.GetConnectionString(\"DefaultConnection\")", programContent);
        Assert.Contains("builder.Services.AddDbContext<ApplicationDbContext>", programContent);

        var (afterExitCode, afterOutput, afterError) = await RunBuildAsync(_testProjectDir);
        Assert.True(afterExitCode == 0, $"Project should still build after scaffolding.\nOutput: {afterOutput}\nError: {afterError}");
    }
}
