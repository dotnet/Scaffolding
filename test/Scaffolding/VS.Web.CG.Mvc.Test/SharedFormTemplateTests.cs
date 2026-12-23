// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Razor.Hosting;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.Extensions.Internal;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGeneration.DotNet;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating.Compilation;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Controller;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.View;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class SharedFormTemplateTests
    {
        // AppContext.TargetFrameworkName can describe the test runner rather than the installed runtime.
        private static string RuntimeTargetFramework => $"net{Environment.Version.Major}.{Environment.Version.Minor}";

        [Theory]
        [InlineData("ProductsController", "Products")]
        [InlineData(null, "Product")]
        public async Task ControllerDetectsPartialCollisionBeforeEfScaffolding(string controllerName, string viewFolder)
        {
            using var files = new TemporaryFileProvider();
            var output = Path.Combine(files.Root, "Areas", "Catalog", "Views", viewFolder);
            Directory.CreateDirectory(output);
            var partial = Path.Combine(output, "_FormFields.cshtml");
            File.WriteAllText(partial, "Customized");
            var modelTypes = new Mock<IModelTypesLocator>();
            modelTypes.Setup(locator => locator.GetType("Product")).Returns(new[] { CreateModel().ModelType });
            var generator = new ControllerWithContextGenerator(
                CreateProjectContext(files.Root, "5"), new ApplicationInfo("TestApp", files.Root), modelTypes.Object,
                new Mock<IEntityFrameworkService>(MockBehavior.Strict).Object,
                new Mock<ICodeGeneratorActionsService>(MockBehavior.Strict).Object,
                Mock.Of<IServiceProvider>(), Mock.Of<ILogger>(), SimulationModeFileSystem.Instance);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => generator.Generate(new CommandLineGeneratorModel
            {
                ControllerName = controllerName,
                ModelClass = "Product",
                DataContextClass = "ProductContext",
                RelativeFolderPath = Path.Combine("Areas", "Catalog", "Controllers")
            }));

            Assert.Contains(partial, error.Message);
            Assert.Equal("Customized", File.ReadAllText(partial));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ControllerRejectsMissingOrMalformedFormFieldsBeforeWriting(bool malformedOverride)
        {
            using var files = new TemporaryFileProvider();
            using var package = new TemporaryFileProvider();
            var context = CreateProjectContext(files.Root, "5", package.Root);
            var packagedTemplate = Path.Combine(package.Root, "Templates", "ViewGenerator", "_FormFields.cshtml");
            if (malformedOverride)
            {
                var localTemplates = Path.Combine(files.Root, "Templates", "ViewGenerator");
                Directory.CreateDirectory(localTemplates);
                File.WriteAllText(Path.Combine(localTemplates, "_FormFields.cshtml"),
                    "@inherits Microsoft.VisualStudio.Web.CodeGeneration.Templating.RazorTemplateBase\n@{ int value = ; }");
            }
            else
            {
                File.Delete(packagedTemplate);
            }

            var application = new ApplicationInfo("TestApp", files.Root);
            var fileSystem = new SimulationModeFileSystem();
            var compilation = new RoslynCompilationService(application, new DefaultAssemblyLoadContext(), context);
            var actions = new CodeGeneratorActionsService(new RazorTemplating(compilation), new FilesLocator(), fileSystem);
            var modelTypes = new Mock<IModelTypesLocator>();
            modelTypes.Setup(locator => locator.GetType("Product")).Returns(new[] { CreateModel().ModelType });
            var efService = new Mock<IEntityFrameworkService>(MockBehavior.Strict);
            var generator = new ControllerWithContextGenerator(context, application, modelTypes.Object, efService.Object,
                actions, Mock.Of<IServiceProvider>(), Mock.Of<ILogger>(), fileSystem);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => generator.Generate(new CommandLineGeneratorModel
            {
                ControllerName = "ProductsController",
                ModelClass = "Product",
                DataContextClass = "ProductContext",
                RelativeFolderPath = "Controllers",
                Force = true
            }));

            Assert.Contains("_FormFields.cshtml", error.Message);
            if (malformedOverride)
            {
                Assert.Contains("CS1525", error.Message);
            }
            efService.VerifyNoOtherCalls();
            Assert.Empty(fileSystem.FileSystemChanges);
        }

        [Fact]
        public async Task ExistingSharedPartialRequiresForce()
        {
            using var files = new TemporaryFileProvider();
            var scaffolder = CreateScaffolder(files.Root, "5");
            var output = Path.Combine(files.Root, "Views", "Products");
            Directory.CreateDirectory(output);
            var partial = Path.Combine(output, "_FormFields.cshtml");
            File.WriteAllText(partial, "Customized");
            var views = new Dictionary<string, string> { ["Create"] = "Create", ["Edit"] = "Edit" };
            var options = new ViewGeneratorModel { BootstrapVersion = "5" };
            var model = CreateModel();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(
                () => scaffolder.GenerateViews(views, options, model, output));
            Assert.Contains(partial, error.Message);
            Assert.Equal("Customized", File.ReadAllText(partial));
            Assert.False(File.Exists(Path.Combine(output, "Create.cshtml")));
            Assert.False(File.Exists(Path.Combine(output, "Edit.cshtml")));

            options.Force = true;
            await scaffolder.GenerateViews(views, options, model, output);
            Assert.Contains("@model Example.Product", File.ReadAllText(partial));
        }

        [Theory]
        [InlineData("4")]
        [InlineData("5")]
        public async Task CrudViewsShareFormFields(string bootstrapVersion)
        {
            using var files = new TemporaryFileProvider();
            var scaffolder = CreateScaffolder(files.Root, bootstrapVersion);
            var output = Path.Combine(files.Root, "Views", "Products");
            await scaffolder.GenerateViews(
                new Dictionary<string, string> { ["Create"] = "Create", ["Edit"] = "Edit" },
                new ViewGeneratorModel { BootstrapVersion = bootstrapVersion, UseDefaultLayout = true },
                CreateModel(), output);

            var create = File.ReadAllText(Path.Combine(output, "Create.cshtml"));
            var edit = File.ReadAllText(Path.Combine(output, "Edit.cshtml"));
            Assert.Contains("<form asp-action=\"Create\">", create);
            Assert.Contains("<form asp-action=\"Edit\">", edit);
            Assert.Contains("<partial name=\"_FormFields.cshtml\"", create);
            Assert.Contains("<partial name=\"_FormFields.cshtml\"", edit);
            Assert.Contains("[\"IsEditForm\"] = false", create);
            Assert.Contains("[\"IsEditForm\"] = true", edit);
            Assert.DoesNotContain("asp-for=\"Name\"", create);
            Assert.DoesNotContain("asp-for=\"Name\"", edit);

            var fields = File.ReadAllText(Path.Combine(output, "_FormFields.cshtml"));
            Assert.Contains("@model Example.Product", fields);
            Assert.Contains("<input asp-for=\"Name\"", fields);
            Assert.Contains("@Html.DisplayNameFor(model => model.IsActive)", fields);
            Assert.Contains("@if (isEdit)", fields);
            Assert.Contains("<input type=\"hidden\" asp-for=\"Id\"", fields);
            Assert.DoesNotContain("<input asp-for=\"Id\"", fields);
            Assert.Contains("asp-items=\"ViewBag.CategoryId\"", fields);
            Assert.Contains("asp-validation-for=\"CategoryId\"", fields);

            AssertFormClasses(create + edit + fields, bootstrapVersion);
            await BuildAndRunGeneratedViews(files);
        }

        private static void AssertFormClasses(string view, string bootstrapVersion)
        {
            string groupClass = bootstrapVersion == "4" ? "form-group" : "mb-3";
            string labelClass = bootstrapVersion == "4" ? "control-label" : "form-label";
            Assert.DoesNotContain(bootstrapVersion == "4" ? "mb-3" : "form-group", view);
            Assert.DoesNotContain(bootstrapVersion == "4" ? "form-label" : "control-label", view);
            Assert.Contains($"<div class=\"{groupClass}\">", view);
            Assert.Contains($"<div class=\"{groupClass} form-check\">", view);
            Assert.Contains($"<label asp-for=\"Name\" class=\"{labelClass}\"></label>", view);
            Assert.Contains($"<label asp-for=\"CategoryId\" class=\"{labelClass}\"></label>", view);
            Assert.Contains("class=\"form-check-label\"", view);
        }

        private static async Task BuildAndRunGeneratedViews(TemporaryFileProvider files)
        {
            files.Add("GeneratedViews.csproj", $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>{RuntimeTargetFramework}</TargetFramework>
                    <LangVersion>8.0</LangVersion>
                    <NuGetAudit>false</NuGetAudit>
                  </PropertyGroup>
                  <ItemGroup>
                    <Content Remove="Templates\**" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(files.Root, "Views", "_ViewImports.cshtml"),
                "@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers");
            files.Add("Program.cs", """"
                using System;
                using System.Collections.Generic;
                using System.Linq;
                using System.Net;
                using System.Net.Http;
                using System.Text.RegularExpressions;
                using System.Threading.Tasks;
                using Microsoft.AspNetCore.Builder;
                using Microsoft.AspNetCore.Hosting;
                using Microsoft.AspNetCore.Http;
                using Microsoft.AspNetCore.Mvc;
                using Microsoft.AspNetCore.Mvc.Rendering;
                using Microsoft.Extensions.DependencyInjection;
                using Microsoft.Extensions.Logging;

                internal static class Program
                {
                    public static async Task Main(string[] args)
                    {
                        var builder = WebApplication.CreateBuilder(args);
                        builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
                        builder.Logging.ClearProviders();
                        builder.Services.AddControllersWithViews();
                        await using var app = builder.Build();
                        app.Use(async (context, next) =>
                        {
                            try { await next(context); }
                            catch (InvalidOperationException ex) when (ex.Message.Contains("IsEditForm"))
                            {
                                context.Response.StatusCode = 500;
                                await context.Response.WriteAsync(ex.Message);
                            }
                        });
                        app.MapDefaultControllerRoute();
                        await app.StartAsync();
                        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
                        foreach (var action in new[] { "Create", "Edit" })
                        {
                            await VerifyForm(client, action);
                        }
                        foreach (var action in new[] { "MissingMode", "InvalidMode" })
                        {
                            using var response = await client.GetAsync("/Products/" + action);
                            if (response.StatusCode != HttpStatusCode.InternalServerError ||
                                !(await response.Content.ReadAsStringAsync()).Contains("IsEditForm"))
                            {
                                throw new InvalidOperationException($"{action} should reject missing or invalid IsEditForm.");
                            }
                        }
                        await app.StopAsync();
                    }

                    private static async Task VerifyForm(HttpClient client, string action)
                    {
                        var isEdit = action == "Edit";
                        var path = "/Products/" + action;
                        var html = await client.GetStringAsync(path);
                        var id = HiddenValue(html, "Id");
                        if (!html.Contains($"action=\"{path}\" method=\"post\"") ||
                            !html.Contains("name=\"Name\"") || !html.Contains("name=\"IsActive\"") ||
                            !html.Contains("value=\"1\">Fruit</option>") ||
                            id != (isEdit ? "1" : "") ||
                            html.Contains("data-valmsg-for=\"CategoryId\"") != isEdit)
                        {
                            throw new InvalidOperationException($"Unexpected form fields for {action}.");
                        }

                        var token = HiddenValue(html, "__RequestVerificationToken");
                        if (token.Length == 0)
                        {
                            throw new InvalidOperationException($"Missing antiforgery token for {action}.");
                        }
                        var fields = new Dictionary<string, string>
                        {
                            ["__RequestVerificationToken"] = token,
                            ["Name"] = "Pear",
                            ["IsActive"] = "true",
                            ["CategoryId"] = "1"
                        };
                        if (isEdit)
                        {
                            fields["Id"] = id;
                        }
                        using var content = new FormUrlEncodedContent(fields);
                        using var response = await client.PostAsync(path, content);
                        response.EnsureSuccessStatusCode();
                        if (await response.Content.ReadAsStringAsync() != $"{action}:{(isEdit ? 1 : 0)}:Pear:True:1")
                        {
                            throw new InvalidOperationException($"Incorrect model binding for {action}.");
                        }
                    }

                    private static string HiddenValue(string html, string name)
                    {
                        var input = Regex.Match(html, $@"<input\b(?=[^>]*\btype=""hidden"")(?=[^>]*\bname=""{name}"")[^>]*>");
                        return WebUtility.HtmlDecode(Regex.Match(input.Value, @"\bvalue=""([^""]*)""").Groups[1].Value);
                    }
                }

                namespace Example
                {
                    public class ProductsController : Controller
                    {
                        public IActionResult Create() => Form(null);
                        public IActionResult Edit() => Form(new Product { Id = 1, Name = "Apple", CategoryId = 1 });
                        [HttpPost, ValidateAntiForgeryToken]
                        public IActionResult Create(Product product) => Submitted("Create", product);
                        [HttpPost, ValidateAntiForgeryToken]
                        public IActionResult Edit(Product product) => Submitted("Edit", product);
                        public IActionResult MissingMode() => PartialView("_FormFields");
                        public IActionResult InvalidMode()
                        {
                            ViewData["IsEditForm"] = "true";
                            return PartialView("_FormFields");
                        }

                        private IActionResult Form(Product product)
                        {
                            ViewBag.CategoryId = new SelectList(new[] { new { Id = 1, Name = "Fruit" } }, "Id", "Name");
                            return View(product);
                        }

                        private IActionResult Submitted(string action, Product product) => ModelState.IsValid
                            ? Content($"{action}:{product.Id}:{product.Name}:{product.IsActive}:{product.CategoryId}")
                            : (IActionResult)BadRequest(ModelState);
                    }

                    public class Product
                    {
                        public int Id { get; set; }
                        public string Name { get; set; }
                        public bool IsActive { get; set; }
                        public int CategoryId { get; set; }
                    }
                }
                """");

            var startInfo = new ProcessStartInfo(DotNetMuxer.MuxerPathOrDefault())
            {
                WorkingDirectory = files.Root,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            startInfo.ArgumentList.Add("run");
            using var process = Process.Start(startInfo);
            var output = process.StandardOutput.ReadToEndAsync();
            var errors = process.StandardError.ReadToEndAsync();
            using var timeout = new System.Threading.CancellationTokenSource(TimeSpan.FromMinutes(2));
            try
            {
                await process.WaitForExitAsync(timeout.Token);
            }
            catch (OperationCanceledException)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }
                throw;
            }

            Assert.True(process.ExitCode == 0, (await output) + Environment.NewLine + (await errors));
        }

        [Theory]
        [InlineData("Create", null, false)]
        [InlineData("Edit", null, false)]
        [InlineData("Create", "4", false)]
        [InlineData("Edit", "4", false)]
        [InlineData("Create", "5", false)]
        [InlineData("Edit", "5", false)]
        [InlineData("Create", "4", true)]
        [InlineData("Edit", "4", true)]
        [InlineData("Create", "5", true)]
        [InlineData("Edit", "5", true)]
        public async Task StandaloneViewKeepsInlineFields(string templateName, string bootstrapVersion, bool useNet8Templates)
        {
            using var files = new TemporaryFileProvider();
            var scaffolder = CreateScaffolder(files.Root, bootstrapVersion ?? "5", useNet8Templates: useNet8Templates);
            var output = Path.Combine(files.Root, "ProductForm.cshtml");
            await scaffolder.GenerateView(
                new ViewGeneratorModel { ViewName = "ProductForm", TemplateName = templateName, BootstrapVersion = bootstrapVersion },
                CreateModel(), output);

            var view = File.ReadAllText(output);
            Assert.Contains("<form asp-action=\"ProductForm\">", view);
            Assert.Contains("<input asp-for=\"Name\"", view);
            Assert.Contains("asp-items=\"ViewBag.CategoryId\"", view);
            Assert.DoesNotContain("_FormFields", view);
            Assert.False(File.Exists(Path.Combine(files.Root, "_FormFields.cshtml")));
            Assert.Equal(templateName == "Edit", view.Contains("type=\"hidden\" asp-for=\"Id\"", StringComparison.Ordinal));
            Assert.Equal(templateName == "Edit", view.Contains("asp-validation-for=\"CategoryId\"", StringComparison.Ordinal));
            AssertFormClasses(view, bootstrapVersion);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public async Task ProjectLocalFormTemplatesDoNotRequireSharedFields(bool paired)
        {
            using var files = new TemporaryFileProvider();
            using var package = new TemporaryFileProvider();
            var scaffolder = CreateScaffolder(files.Root, "5", package.Root);
            var templates = Path.Combine(files.Root, "Templates", "ViewGenerator");
            Directory.CreateDirectory(templates);
            const string inlineCreate = "<input asp-for=\"CustomCreate\" />";
            const string inlineEdit = "<input asp-for=\"CustomEdit\" />";
            File.WriteAllText(Path.Combine(templates, "Create.cshtml"),
                "@inherits Microsoft.VisualStudio.Web.CodeGeneration.Templating.RazorTemplateBase\n" + inlineCreate);
            File.WriteAllText(Path.Combine(templates, "Edit.cshtml"),
                "@inherits Microsoft.VisualStudio.Web.CodeGeneration.Templating.RazorTemplateBase\n" + inlineEdit);
            File.WriteAllText(Path.Combine(templates, "_FormFields.cshtml"),
                "@inherits Microsoft.VisualStudio.Web.CodeGeneration.Templating.RazorTemplateBase\n" +
                "@{ throw new InvalidOperationException(\"The custom forms do not use this template.\"); }");

            var output = Path.Combine(files.Root, "Views", "Products");
            Directory.CreateDirectory(output);
            var partial = Path.Combine(output, "_FormFields.cshtml");
            File.WriteAllText(partial, "Existing custom partial");
            var model = CreateModel();

            if (paired)
            {
                await scaffolder.GenerateViews(
                    new Dictionary<string, string> { ["Create"] = "Create", ["Edit"] = "Edit" },
                    new ViewGeneratorModel { BootstrapVersion = "5" }, model, output);
            }
            else
            {
                foreach (var templateName in new[] { "Create", "Edit" })
                {
                    await scaffolder.GenerateView(
                        new ViewGeneratorModel { ViewName = templateName, TemplateName = templateName },
                        model, Path.Combine(output, templateName + ".cshtml"));
                }
            }

            Assert.Contains(inlineCreate, File.ReadAllText(Path.Combine(output, "Create.cshtml")));
            Assert.Contains(inlineEdit, File.ReadAllText(Path.Combine(output, "Edit.cshtml")));
            Assert.Equal("Existing custom partial", File.ReadAllText(partial));
        }

        [Fact]
        public async Task BuiltInCreateKeepsInlineFieldsWhenEditIsOverridden()
        {
            using var files = new TemporaryFileProvider();
            using var package = new TemporaryFileProvider();
            var scaffolder = CreateScaffolder(files.Root, "5", package.Root);
            var templates = Path.Combine(files.Root, "Templates", "ViewGenerator");
            Directory.CreateDirectory(templates);
            File.WriteAllText(Path.Combine(templates, "Edit.cshtml"),
                "@inherits Microsoft.VisualStudio.Web.CodeGeneration.Templating.RazorTemplateBase\n" +
                "<input asp-for=\"CustomEdit\" />");
            var output = Path.Combine(files.Root, "Views", "Products");

            await scaffolder.GenerateViews(
                new Dictionary<string, string> { ["Create"] = "Create", ["Edit"] = "Edit" },
                new ViewGeneratorModel { BootstrapVersion = "5" }, CreateModel(), output);

            var create = File.ReadAllText(Path.Combine(output, "Create.cshtml"));
            Assert.Contains("<input asp-for=\"Name\"", create);
            Assert.DoesNotContain("_FormFields.cshtml", create);
            Assert.Contains("<input asp-for=\"CustomEdit\"", File.ReadAllText(Path.Combine(output, "Edit.cshtml")));
            Assert.False(File.Exists(Path.Combine(output, "_FormFields.cshtml")));
        }

        private static ModelTypeAndContextModel CreateModel()
        {
            var metadata = new Mock<IModelMetadata>();
            metadata.Setup(m => m.Properties).Returns(new[]
            {
                new PropertyMetadata(typeof(Product).GetProperty(nameof(Product.Id))) { IsPrimaryKey = true, IsAutoGenerated = true },
                new PropertyMetadata(typeof(Product).GetProperty(nameof(Product.Name))),
                new PropertyMetadata(typeof(Product).GetProperty(nameof(Product.IsActive))),
                new PropertyMetadata(typeof(Product).GetProperty(nameof(Product.CategoryId))) { IsForeignKey = true }
            });
            return new ModelTypeAndContextModel
            {
                ModelType = new ModelType { Name = "Product", FullName = "Example.Product" },
                ContextProcessingResult = new ContextProcessingResult { ModelMetadata = metadata.Object }
            };
        }

        private static EFModelBasedViewScaffolder CreateScaffolder(string root, string bootstrapVersion, string packageRoot = null, bool useNet8Templates = false)
        {
            var context = CreateProjectContext(root, bootstrapVersion, packageRoot, useNet8Templates);
            var application = new ApplicationInfo("TestApp", root);
            var fileSystem = new DefaultFileSystem();
            var compilation = new RoslynCompilationService(application, new DefaultAssemblyLoadContext(), context);
            var actions = new CodeGeneratorActionsService(new RazorTemplating(compilation), new FilesLocator(), fileSystem);
            return new EFModelBasedViewScaffolder(context, application, Mock.Of<IModelTypesLocator>(),
                Mock.Of<IEntityFrameworkService>(), actions, Mock.Of<IServiceProvider>(), Mock.Of<ILogger>(), fileSystem);
        }

        private static CommonProjectContext CreateProjectContext(string root, string bootstrapVersion, string packageRoot = null, bool useNet8Templates = false)
        {
            var repo = GetRepositoryRoot();
            var source = useNet8Templates
                ? Path.Combine(repo.FullName, "src", "dotnet-scaffolding", "dotnet-scaffold", "AspNet", "Templates", "net8.0", "Views", $"Bootstrap{bootstrapVersion}")
                : Path.Combine(repo.FullName, "src", "Scaffolding", "VS.Web.CG.Mvc", "Templates", "ViewGenerator", $"Bootstrap{bootstrapVersion}");
            var templateRoot = packageRoot ?? root;
            var destination = bootstrapVersion == "4"
                ? Path.Combine(templateRoot, "Templates", "ViewGenerator_Versioned", "Bootstrap4")
                : Path.Combine(templateRoot, "Templates", "ViewGenerator");
            Directory.CreateDirectory(destination);
            foreach (var template in Directory.GetFiles(source, "*.cshtml"))
            {
                File.Copy(template, Path.Combine(destination, Path.GetFileName(template)));
            }
            if (!useNet8Templates)
            {
                File.Copy(Path.Combine(source, "..", "Shared", "_FormFields.cshtml"), Path.Combine(destination, "_FormFields.cshtml"));
            }

            return new CommonProjectContext
            {
                PackageDependencies = packageRoot == null
                    ? Array.Empty<DependencyDescription>()
                    : new[] { new DependencyDescription(Constants.ThisAssemblyName, "1.0.0", packageRoot, RuntimeTargetFramework, DependencyType.Package, true) },
                CompilationAssemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                    .Split(Path.PathSeparator)
                    .Append(typeof(RazorCompiledItemAttribute).Assembly.Location)
                    .Distinct()
                    .Select(path => new ResolvedReference(Path.GetFileNameWithoutExtension(path), path))
            };
        }

        private static DirectoryInfo GetRepositoryRoot()
        {
            var repo = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(repo.FullName, "All.sln")))
            {
                repo = repo.Parent ?? throw new DirectoryNotFoundException("Could not locate All.sln.");
            }

            return repo;
        }

        private class Product
        {
            public int Id { get; set; }
            public string Name { get; set; }
            public bool IsActive { get; set; }
            public int CategoryId { get; set; }
        }
    }
}