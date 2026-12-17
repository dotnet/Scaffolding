// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Text.Json;
using System.Threading.Tasks;
using Microsoft.DotNet.Tools.Scaffold.Tests.Helpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Integration.MVC;

public class CrudControllerNet10IntegrationTests : CrudControllerIntegrationTestsBase
{
    protected override string TargetFramework => "net10.0";
    protected override string TestClassName => nameof(CrudControllerNet10IntegrationTests);

    [Theory]
    [InlineData(false, null)]
    [InlineData(true, null)]
    [InlineData(false, "@event")]
    public async Task Scaffold_ReferencedContext_ReusesOrAddsDbSetAndBuilds(bool qualifiedNames, string? entitySetName)
    {
        var libraryDirectory = Path.Combine(_testDirectory, "Library");
        Directory.CreateDirectory(libraryDirectory);
        File.WriteAllText(Path.Combine(_testDirectory, "NuGet.config"), ScaffoldCliHelper.StableNuGetConfig);
        File.WriteAllText(Path.Combine(libraryDirectory, "Library.csproj"), """
            <Project Sdk="Microsoft.NET.Sdk">
              <PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup>
              <ItemGroup><PackageReference Include="Microsoft.EntityFrameworkCore" Version="10.0.0" /></ItemGroup>
            </Project>
            """);
        var libraryContextPath = Path.Combine(libraryDirectory, "ContextSource.cs");
        string contextSource = $$"""
            namespace Library;
            public class Product { public int Id { get; set; } public string Name { get; set; } = ""; }
            public class Context : Microsoft.EntityFrameworkCore.DbContext
            {
                public Context(Microsoft.EntityFrameworkCore.DbContextOptions<Context> options) : base(options) { }
                {{(entitySetName is null ? "" : $"public Microsoft.EntityFrameworkCore.DbSet<Product> {entitySetName} {{ get; set; }} = default!;")}}
            }
            """;
        File.WriteAllText(libraryContextPath, contextSource);
        File.WriteAllText(_testProjectPath, ProjectContent.Replace("</Project>", """
            <ItemGroup><ProjectReference Include="..\Library\Library.csproj" /></ItemGroup>
            </Project>
            """));
        File.WriteAllText(Path.Combine(_testProjectDir, "NuGet.config"), ScaffoldCliHelper.StableNuGetConfig);
        File.WriteAllText(Path.Combine(_testProjectDir, "appsettings.json"), "{}");
        var programPath = Path.Combine(_testProjectDir, "Program.cs");
        File.WriteAllText(programPath, """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllersWithViews();
            var app = builder.Build();
            app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
            app.Run();
            """);
        var decoyPath = Path.Combine(_testProjectDir, "ContextSource.cs");
        string decoy = qualifiedNames
            ? """
                namespace Web { public class Context { } public class Product { } }
                public class Context { }
                public class Product { }
                """
            : "namespace Web { public class Unrelated { } }";
        File.WriteAllText(decoyPath, decoy);
        if (qualifiedNames)
        {
            File.WriteAllText(programPath, "using Web;" + System.Environment.NewLine + File.ReadAllText(programPath));
        }
        var (beforeExitCode, beforeOutput, beforeError) = await RunBuildAsync(_testProjectDir);
        Assert.True(beforeExitCode == 0, $"{beforeOutput}\n{beforeError}");

        var (exitCode, output, error) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework, "mvccontroller-crud", "--project", _testProjectPath,
            "--model", qualifiedNames ? "Library.Product" : "Product",
            "--controller", "ProductsController", "--dataContext", qualifiedNames ? "Library.Context" : "Context",
            "--dbProvider", "sqlite-efcore", "--views");

        Assert.True(exitCode == 0, $"{output}\n{error}");
        if (entitySetName is null)
        {
            Assert.Contains("DbSet<global::Library.Product>", File.ReadAllText(libraryContextPath));
        }
        else
        {
            Assert.Equal(contextSource, File.ReadAllText(libraryContextPath));
        }
        Assert.Equal(decoy, File.ReadAllText(decoyPath));
        Assert.False(File.Exists(Path.Combine(_testProjectDir, "Data", "Context.cs")));
        Assert.True(File.Exists(Path.Combine(_testProjectDir, "Controllers", "ProductsController.cs")));
        var controller = File.ReadAllText(Path.Combine(_testProjectDir, "Controllers", "ProductsController.cs"));
        Assert.Contains($"_context.{entitySetName ?? "Product"}.", controller);
        Assert.Contains("global::Library.Context _context", controller);
        Assert.Contains("] global::Library.Product product)", controller);
        var viewsDirectory = Path.Combine(_testProjectDir, "Views", "Products");
        Assert.Equal(5, Directory.GetFiles(viewsDirectory, "*.cshtml").Length);
        foreach (var view in new[] { "Create", "Delete", "Details", "Edit", "Index" })
        {
            Assert.Contains("Library.Product", File.ReadAllText(Path.Combine(viewsDirectory, $"{view}.cshtml")));
        }
        Assert.Contains("AddDbContext<global::Library.Context>", File.ReadAllText(programPath));
        Assert.Contains("GetConnectionString(\"Context\")", File.ReadAllText(programPath));
        var (afterExitCode, afterOutput, afterError) = await RunBuildAsync(_testProjectDir);
        Assert.True(afterExitCode == 0, $"{afterOutput}\n{afterError}");
    }

    [Theory]
    [InlineData("Store.Web", "Store.Web.Controllers", "Product", false, null)]
    [InlineData("Store-Web", "Store_Web.Controllers", "Product", false, null)]
    [InlineData("Collision", "_Collision.Controllers", "Id", true, null)]
    [InlineData("Product", "_Product.Controllers", "Product", true, null)]
    [InlineData("NonClass", "_NonClass.Controllers", "Product", false, "public struct NonClass { }")]
    [InlineData("Store.Web", "Store.Web._Controllers", "Product", false, "namespace Store.Web { public class Controllers { } }")]
    [InlineData("Contoso.Inventory", "Contoso.Inventory.Controllers", "Inventory", false, null)]
    public async Task Scaffold_ProductWithExistingContextAndCommentedSettings_Net10(
        string rootNamespace, string controllerNamespace, string modelName, bool globalTypeCollision, string? collisionSource)
    {
        string modelNamespace = modelName == "Inventory" ? "Contoso.Inventory.Models" : "Store.Web.Models";
        File.WriteAllText(_testProjectPath, $$"""
            <Project Sdk="Microsoft.NET.Sdk.Web">
              <PropertyGroup>
                <TargetFramework>net10.0</TargetFramework>
                <ImplicitUsings>enable</ImplicitUsings>
                <RootNamespace>{{rootNamespace}}</RootNamespace>
              </PropertyGroup>
              <ItemGroup>
                <PackageReference Include="Microsoft.EntityFrameworkCore.SqlServer" Version="10.0.10" />
                <PackageReference Include="Microsoft.EntityFrameworkCore.Design" Version="10.0.10" />
                <PackageReference Include="Microsoft.VisualStudio.Web.CodeGeneration.Design" Version="10.0.2" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(_testProjectDir, "Program.cs"), """
            using Microsoft.EntityFrameworkCore;
            using Store.Web.Data;
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllersWithViews();
            builder.Services.AddDbContext<AppDbContext>(options =>
                options.UseSqlServer(builder.Configuration.GetConnectionString("AppDbContext")));
            var app = builder.Build();
            app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
            app.Run();
            """);
        File.WriteAllText(Path.Combine(_testProjectDir, "Product.cs"), $$"""
            {{(globalTypeCollision && modelName == "Product" ? "" : $"namespace {modelNamespace};")}}
            public class {{modelName}}
            {
                [System.ComponentModel.DataAnnotations.Key]
                public int ProductId { get; set; }
                public string Name { get; set; } = "";
                public decimal Price { get; set; }
            }
            """);
        File.WriteAllText(Path.Combine(_testProjectDir, "AppDbContext.cs"), $$"""
            using Microsoft.EntityFrameworkCore;
            {{(globalTypeCollision && modelName == "Product" ? "" : $"using {modelNamespace};")}}
            namespace Store.Web.Data;
            public class AppDbContext(DbContextOptions<AppDbContext> options) : DbContext(options)
            {
                public DbSet<{{modelName}}> Products { get; set; }
            }
            """);
        if (globalTypeCollision && modelName != "Product")
        {
            File.WriteAllText(Path.Combine(_testProjectDir, "Collision.cs"), "public class Collision { }");
        }
        if (collisionSource is not null)
        {
            File.WriteAllText(Path.Combine(_testProjectDir, "NamespaceCollision.cs"), collisionSource);
        }
        File.WriteAllText(Path.Combine(_testProjectDir, "appsettings.json"), """
            {
              "AllowedHosts": "*", // valid ASP.NET Core configuration
            }
            """);

        var (beforeExit, beforeOutput, beforeError) = await RunBuildAsync(_testProjectDir);
        Assert.True(beforeExit == 0, $"Initial build failed:\n{beforeOutput}\n{beforeError}");

        var (exitCode, output, error) = await ScaffoldCliHelper.RunScaffoldAsync(
            ScaffoldCliHelper.GetTestTargetFramework(),
            "mvccontroller-crud",
            "--project", _testProjectPath,
            "--model", modelName,
            "--controller", "ProductsController",
            "--dataContext", "AppDbContext",
            "--dbProvider", "sqlserver-efcore",
            "--views");
        Assert.True(exitCode == 0, $"Scaffolding failed:\n{output}\n{error}");
        Assert.Contains("// valid ASP.NET Core configuration",
            File.ReadAllText(Path.Combine(_testProjectDir, "appsettings.json")));

        string controller = File.ReadAllText(Path.Combine(_testProjectDir, "Controllers", "ProductsController.cs"));
        Assert.Contains($"namespace {controllerNamespace};", controller);
        Assert.Contains("Details(int? id)", controller);
        Assert.Contains("m.ProductId == id", controller);
        foreach (string view in new[] { "Create", "Edit", "Details", "Delete", "Index" })
        {
            Assert.True(File.Exists(Path.Combine(_testProjectDir, "Views", "Products", $"{view}.cshtml")));
        }
        Assert.False(Directory.Exists(Path.Combine(_testProjectDir, "Views", "Product")));
        string index = File.ReadAllText(Path.Combine(_testProjectDir, "Views", "Products", "Index.cshtml"));
        Assert.Contains("asp-route-id=\"@item.ProductId\"", index);
        foreach (string view in new[] { "Edit", "Delete" })
        {
            string form = File.ReadAllText(Path.Combine(_testProjectDir, "Views", "Products", $"{view}.cshtml"));
            Assert.Contains($"asp-action=\"{view}\" asp-route-id=\"@Model.ProductId\"", form);
        }

        var (afterExit, afterOutput, afterError) = await RunBuildAsync(_testProjectDir);
        Assert.True(afterExit == 0, $"Generated project failed to build:\n{afterOutput}\n{afterError}");
    }

    [Fact]
    public async Task Scaffold_MvcControllerCrud_Net10_CliInvocation()
    {
        File.WriteAllText(_testProjectPath, ProjectContent);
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
            "--views");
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
    public async Task Scaffold_MovieWithPluralController_RendersViewsAndPreservesRouteKey()
    {
        File.WriteAllText(_testProjectPath, ProjectContent);
        File.WriteAllText(Path.Combine(_testProjectDir, "NuGet.config"), ScaffoldCliHelper.StableNuGetConfig);
        var appSettingsPath = Path.Combine(_testProjectDir, "appsettings.json");
        File.WriteAllText(appSettingsPath, "{}");
        var programPath = Path.Combine(_testProjectDir, "Program.cs");
        File.WriteAllText(programPath, """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddControllersWithViews();
            var app = builder.Build();
            app.MapControllerRoute("default", "{controller=Home}/{action=Index}/{id?}");
            app.Run();
            """);
        var modelsDir = Path.Combine(_testProjectDir, "Models");
        Directory.CreateDirectory(modelsDir);
        File.WriteAllText(Path.Combine(modelsDir, "Movie.cs"), """
            namespace TestProject.Models;

            public class Movie
            {
                [System.ComponentModel.DataAnnotations.Key]
                public int MovieId { get; set; }
                public int ID { get; set; }
                public string Title { get; set; } = string.Empty;
                public DateTime ReleaseDate { get; set; }
                public string Genre { get; set; } = string.Empty;
                public decimal Price { get; set; }
            }
            """);
        var viewsDir = Path.Combine(_testProjectDir, "Views");
        Directory.CreateDirectory(viewsDir);
        File.WriteAllText(Path.Combine(viewsDir, "_ViewImports.cshtml"),
            "@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers");

        var (beforeExitCode, beforeOutput, beforeError) = await RunBuildAsync(_testProjectDir);
        Assert.True(beforeExitCode == 0, $"Project should build before scaffolding.\nOutput: {beforeOutput}\nError: {beforeError}");

        var (cliExitCode, cliOutput, cliError) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework,
            "mvccontroller-crud",
            "--project", _testProjectPath,
            "--model", "Movie",
            "--controller", "MoviesController",
            "--dataContext", "ApplicationDbContext",
            "--dbProvider", "sqlite-efcore",
            "--views");
        Assert.True(cliExitCode == 0, $"CLI scaffold should succeed.\nOutput: {cliOutput}\nError: {cliError}");
        Assert.DoesNotContain("An error occurred", cliOutput);
        Assert.DoesNotContain("Failed", cliOutput);
        using var settings = JsonDocument.Parse(File.ReadAllText(appSettingsPath));
        Assert.False(string.IsNullOrEmpty(settings.RootElement.GetProperty("ConnectionStrings")
            .GetProperty("ApplicationDbContext").GetString()));
        var controllerPath = Path.Combine(_testProjectDir, "Controllers", "MoviesController.cs");
        Assert.True(File.Exists(controllerPath));
        Assert.Contains("public class MoviesController : global::Microsoft.AspNetCore.Mvc.Controller", File.ReadAllText(controllerPath));
        var movieViewsDir = Path.Combine(viewsDir, "Movies");
        Assert.True(Directory.Exists(movieViewsDir), "Views/Movies directory should be created.");
        Assert.False(Directory.Exists(Path.Combine(viewsDir, "Movie")));
        Assert.Equal(5, Directory.GetFiles(movieViewsDir, "*.cshtml").Length);
        foreach (var view in new[] { "Create", "Delete", "Details", "Edit", "Index" })
        {
            var viewPath = Path.Combine(movieViewsDir, $"{view}.cshtml");
            Assert.True(File.Exists(viewPath), $"View '{view}' should be created.");
            Assert.Contains("TestProject.Models.Movie", File.ReadAllText(viewPath));
        }

        var (afterExitCode, afterOutput, afterError) = await RunBuildAsync(_testProjectDir);
        Assert.True(afterExitCode == 0, $"Scaffolded project should build.\nOutput: {afterOutput}\nError: {afterError}");

        var programContent = File.ReadAllText(programPath);
        Assert.Contains("app.Run();", programContent);
        // Run real MVC requests using a temporary SQLite database and an OS-assigned port.
        File.WriteAllText(programPath, programContent.Replace("app.Run();", """
            using (var scope = app.Services.CreateScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                await context.Database.EnsureCreatedAsync();
                context.Set<TestProject.Models.Movie>().Add(new TestProject.Models.Movie
                {
                    MovieId = 7, ID = 42, Title = "Before", Genre = "Test",
                    ReleaseDate = new DateTime(2025, 1, 1), Price = 1
                });
                await context.SaveChangesAsync();
            }
            app.Urls.Add("http://127.0.0.1:0");
            using var timeout = new CancellationTokenSource(TimeSpan.FromSeconds(60));
            await app.StartAsync(timeout.Token);
            try
            {
                var server = app.Services.GetRequiredService<Microsoft.AspNetCore.Hosting.Server.IServer>();
                var addresses = server.Features.Get<Microsoft.AspNetCore.Hosting.Server.Features.IServerAddressesFeature>()
                    ?? throw new InvalidOperationException("The server did not publish its address.");
                using var handler = new HttpClientHandler { UseProxy = false };
                using var client = new HttpClient(handler) { BaseAddress = new Uri(addresses.Addresses.Single()) };
                foreach (var action in new[] { "Index", "Create" })
                {
                    var path = action == "Index" ? "/Movies" : "/Movies/Create";
                    using var response = await client.GetAsync(path, timeout.Token);
                    var body = await response.Content.ReadAsStringAsync(timeout.Token);
                    if (response.StatusCode != System.Net.HttpStatusCode.OK || !body.Contains($"<h1>{action}</h1>"))
                    {
                        throw new InvalidOperationException($"GET {path} returned {response.StatusCode}: {body}");
                    }
                    Console.WriteLine($"MVC_ACCEPTANCE {path} 200");
                }
                foreach (var action in new[] { "Edit", "Delete" })
                {
                    using var page = await client.GetAsync($"/Movies/{action}?id=7", timeout.Token);
                    page.EnsureSuccessStatusCode();
                    var html = await page.Content.ReadAsStringAsync(timeout.Token);
                    var form = System.Text.RegularExpressions.Regex.Match(html, "<form[^>]*action=\"([^\"]+)\"");
                    var token = System.Text.RegularExpressions.Regex.Match(html,
                        "name=\"__RequestVerificationToken\"[^>]*value=\"([^\"]+)\"");
                    var formAction = System.Net.WebUtility.HtmlDecode(form.Groups[1].Value);
                    if (formAction != $"/Movies/{action}/7" || !token.Success)
                    {
                        throw new InvalidOperationException($"Unexpected {action} form: {html}");
                    }
                    using var content = new FormUrlEncodedContent(new Dictionary<string, string>
                    {
                        ["MovieId"] = "7", ["ID"] = "42", ["Title"] = "After",
                        ["Genre"] = "Test", ["ReleaseDate"] = "2025-01-01", ["Price"] = "1",
                        ["__RequestVerificationToken"] = System.Net.WebUtility.HtmlDecode(token.Groups[1].Value)
                    });
                    using var response = await client.PostAsync(formAction, content, timeout.Token);
                    response.EnsureSuccessStatusCode();
                    using var scope = app.Services.CreateScope();
                    var context = scope.ServiceProvider.GetRequiredService<ApplicationDbContext>();
                    var entity = await context.Set<TestProject.Models.Movie>().FindAsync(7);
                    if (action == "Edit" ? entity?.Title != "After" || entity.ID != 42 : entity is not null)
                    {
                        throw new InvalidOperationException($"{action} did not operate on the route key.");
                    }
                    Console.WriteLine($"MVC_ACCEPTANCE {action} route=7 formId=42");
                }
                using var missing = await client.GetAsync("/Movie", timeout.Token);
                if (missing.StatusCode != System.Net.HttpStatusCode.NotFound)
                {
                    throw new InvalidOperationException($"GET /Movie returned {missing.StatusCode} instead of 404.");
                }
            }
            finally
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }
            """));
        var (runtimeExitCode, runtimeOutput, runtimeError) = await ScaffoldCliHelper.RunDotNetAsync(
            _testProjectDir, "run", "--no-launch-profile");
        Assert.True(runtimeExitCode == 0, $"Scaffolded MVC views should render.\nOutput: {runtimeOutput}\nError: {runtimeError}");
        Assert.Contains("MVC_ACCEPTANCE /Movies 200", runtimeOutput);
        Assert.Contains("MVC_ACCEPTANCE /Movies/Create 200", runtimeOutput);
        Assert.Contains("MVC_ACCEPTANCE Edit route=7 formId=42", runtimeOutput);
        Assert.Contains("MVC_ACCEPTANCE Delete route=7 formId=42", runtimeOutput);
        Assert.DoesNotContain("was not found", runtimeOutput);
    }
}
