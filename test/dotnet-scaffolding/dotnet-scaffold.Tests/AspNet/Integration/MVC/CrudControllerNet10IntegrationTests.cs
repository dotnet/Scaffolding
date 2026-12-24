// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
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

    [Fact]
    public async Task Scaffold_ForeignKeys_RendersSelectListsAndSavesNullableForeignKeys()
    {
        File.WriteAllText(_testProjectPath, ProjectContent);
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
        var modelsDir = Path.Combine(_testProjectDir, "Models");
        Directory.CreateDirectory(modelsDir);
        // Nested principal type that never gets a DbSet; City has a required FK (Country) and an optional FK (Region).
        File.WriteAllText(Path.Combine(modelsDir, "Outer.cs"), """
            #nullable enable
            namespace TestProject.Models;

            public class Outer
            {
                public class Country
                {
                    public int Id { get; set; }
                    public string Name { get; set; } = string.Empty;
                }
            }
            """);
        File.WriteAllText(Path.Combine(modelsDir, "City.cs"), """
            #nullable enable
            namespace TestProject.Models;

            public class City
            {
                public int Id { get; set; }
                public string Name { get; set; } = string.Empty;
                public int CountryId { get; set; }
                public Outer.Country? Country { get; set; }
                public int? RegionId { get; set; }
                public Outer.Country? Region { get; set; }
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
            "--model", "City",
            "--controller", "CitiesController",
            "--dataContext", "AppDbContext",
            "--dbProvider", "sqlite-efcore",
            "--views");
        Assert.True(cliExitCode == 0, $"CLI scaffold should succeed.\nOutput: {cliOutput}\nError: {cliError}");
        Assert.DoesNotContain("An error occurred", cliOutput);
        Assert.DoesNotContain("Failed", cliOutput);

        var controllerContent = File.ReadAllText(Path.Combine(_testProjectDir, "Controllers", "CitiesController.cs"));
        foreach (var foreignKey in new[] { "CountryId", "RegionId" })
        {
            var selectList = $"new SelectList(_context.Set<global::TestProject.Models.Outer.Country>(), \"Id\", \"Name\", city.{foreignKey})";
            Assert.Equal(3, controllerContent.Split(selectList).Length - 1);
        }
        foreach (var view in new[] { "Create.cshtml", "Edit.cshtml" })
        {
            var viewContent = File.ReadAllText(Path.Combine(viewsDir, "Cities", view));
            Assert.Contains("<select asp-for=\"CountryId\" class=\"form-control\" asp-items=\"ViewBag.CountryId\"></select>", viewContent);
            var regionSelectStart = viewContent.IndexOf("<select asp-for=\"RegionId\" class=\"form-control\" asp-items=\"ViewBag.RegionId\">", StringComparison.Ordinal);
            Assert.True(regionSelectStart >= 0, $"{view} should render a select for RegionId.");
            var regionSelect = viewContent.Substring(regionSelectStart, viewContent.IndexOf("</select>", regionSelectStart, StringComparison.Ordinal) - regionSelectStart);
            Assert.Contains("<option value=\"\">", regionSelect);
            Assert.Equal(1, viewContent.Split("<option value=\"\">").Length - 1);
            Assert.DoesNotContain("asp-for=\"Country\"", viewContent);
            Assert.DoesNotContain("asp-for=\"Region\"", viewContent);
        }

        var (afterExitCode, afterOutput, afterError) = await RunBuildAsync(_testProjectDir);
        Assert.True(afterExitCode == 0, $"Scaffolded project should build.\nOutput: {afterOutput}\nError: {afterError}");

        var programContent = File.ReadAllText(programPath);
        Assert.Contains("app.Run();", programContent);
        // Host the app against a temporary SQLite database and drive the scaffolded forms over HTTP.
        File.WriteAllText(programPath, programContent.Replace("app.Run();", """
            int countryId, cityId;
            using (var scope = app.Services.CreateScope())
            {
                var context = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                await context.Database.EnsureCreatedAsync();
                var country = new TestProject.Models.Outer.Country { Name = "France" };
                var city = new TestProject.Models.City { Name = "Paris", Country = country, Region = country };
                context.AddRange(country, city);
                await context.SaveChangesAsync();
                (countryId, cityId) = (country.Id, city.Id);
            }
            int? GetCityRegionId(string name)
            {
                using var scope = app.Services.CreateScope();
                return scope.ServiceProvider.GetRequiredService<AppDbContext>()
                    .Set<TestProject.Models.City>().Single(c => c.Name == name).RegionId;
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
                async Task<string> GetAsync(string path)
                {
                    using var response = await client.GetAsync(path, timeout.Token);
                    var body = await response.Content.ReadAsStringAsync(timeout.Token);
                    return response.StatusCode == System.Net.HttpStatusCode.OK
                        ? body
                        : throw new InvalidOperationException($"GET {path} returned {response.StatusCode}: {body}");
                }
                async Task<string> PostAsync(string path, Dictionary<string, string> fields)
                {
                    var form = await GetAsync(path);
                    fields["__RequestVerificationToken"] = System.Text.RegularExpressions.Regex.Match(
                        form, "name=\"__RequestVerificationToken\" type=\"hidden\" value=\"([^\"]+)\"").Groups[1].Value;
                    using var response = await client.PostAsync(path, new FormUrlEncodedContent(fields), timeout.Token);
                    var body = await response.Content.ReadAsStringAsync(timeout.Token);
                    return response.StatusCode == System.Net.HttpStatusCode.OK
                        ? body
                        : throw new InvalidOperationException($"POST {path} returned {response.StatusCode}: {body}");
                }
                void AssertCountrySelected(string label, string body)
                {
                    var countrySelect = System.Text.RegularExpressions.Regex.Match(
                        body, "<select[^>]*name=\"CountryId\"[^>]*>(.*?)</select>", System.Text.RegularExpressions.RegexOptions.Singleline);
                    if (!countrySelect.Success ||
                        !countrySelect.Groups[1].Value.Contains($"<option selected=\"selected\" value=\"{countryId}\">France</option>"))
                    {
                        throw new InvalidOperationException($"{label} did not keep the selected CountryId: {body}");
                    }
                    Console.WriteLine($"FK_ACCEPTANCE {label} CountryId selected");
                }

                AssertCountrySelected("City Edit GET", await GetAsync($"/Cities/Edit/{cityId}"));
                AssertCountrySelected("City Create invalid POST", await PostAsync("/Cities/Create",
                    new() { ["Name"] = "", ["CountryId"] = countryId.ToString(), ["RegionId"] = "" }));
                AssertCountrySelected("City Edit invalid POST", await PostAsync($"/Cities/Edit/{cityId}",
                    new() { ["Id"] = cityId.ToString(), ["Name"] = "", ["CountryId"] = countryId.ToString(), ["RegionId"] = countryId.ToString() }));

                await PostAsync("/Cities/Create", new() { ["Name"] = "Lyon", ["CountryId"] = countryId.ToString(), ["RegionId"] = "" });
                if (GetCityRegionId("Lyon") is not null)
                {
                    throw new InvalidOperationException("City Create without a region did not save null.");
                }
                Console.WriteLine("FK_ACCEPTANCE City Create RegionId null");

                await PostAsync($"/Cities/Edit/{cityId}",
                    new() { ["Id"] = cityId.ToString(), ["Name"] = "Paris", ["CountryId"] = countryId.ToString(), ["RegionId"] = "" });
                if (GetCityRegionId("Paris") is not null)
                {
                    throw new InvalidOperationException("Clearing the region on City Edit did not save null.");
                }
                Console.WriteLine("FK_ACCEPTANCE City Edit RegionId null");
            }
            finally
            {
                await app.StopAsync();
                await app.DisposeAsync();
            }
            """));
        var (runtimeExitCode, runtimeOutput, runtimeError) = await ScaffoldCliHelper.RunDotNetAsync(
            _testProjectDir, "run", "--no-launch-profile");
        Assert.True(runtimeExitCode == 0, $"Scaffolded FK forms should work.\nOutput: {runtimeOutput}\nError: {runtimeError}");
        foreach (var marker in new[]
        {
            "City Edit GET CountryId selected", "City Create invalid POST CountryId selected", "City Edit invalid POST CountryId selected",
            "City Create RegionId null", "City Edit RegionId null"
        })
        {
            Assert.Contains($"FK_ACCEPTANCE {marker}", runtimeOutput);
        }
    }
}
