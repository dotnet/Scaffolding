// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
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
                new CommonProjectContext(), new ApplicationInfo("TestApp", files.Root), modelTypes.Object,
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

            await BuildAndRunGeneratedViews(files);
        }

        private static async Task BuildAndRunGeneratedViews(TemporaryFileProvider files)
        {
            files.Add("GeneratedViews.csproj", $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>{AppContext.TargetFrameworkName.Replace(".NETCoreApp,Version=v", "net")}</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <NuGetAudit>false</NuGetAudit>
                  </PropertyGroup>
                  <ItemGroup>
                    <Content Remove="Templates\**" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(files.Root, "Views", "_ViewImports.cshtml"),
                "@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers");
            files.Add("Program.cs", """
                using System.Net;
                using System.Text.RegularExpressions;
                using Example;
                using Microsoft.AspNetCore.Mvc;
                using Microsoft.AspNetCore.Mvc.Rendering;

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
                    var isEdit = action == "Edit";
                    var html = await client.GetStringAsync("/Products/" + action);
                    if (!html.Contains($"action=\"/Products/{action}\"") ||
                        !html.Contains("name=\"Name\"") || !html.Contains("name=\"IsActive\"") ||
                        !html.Contains("value=\"1\">Fruit</option>") ||
                        Regex.IsMatch(html, "<input type=\"hidden\"[^>]* name=\"Id\"") != isEdit ||
                        html.Contains("data-valmsg-for=\"CategoryId\"") != isEdit)
                    {
                        throw new InvalidOperationException($"Unexpected form fields for {action}.");
                    }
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

                namespace Example
                {
                    public class ProductsController : Controller
                    {
                        public IActionResult Create() => Form(null);
                        public IActionResult Edit() => Form(new Product { Id = 1, Name = "Apple", CategoryId = 1 });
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
                    }

                    public class Product
                    {
                        public int Id { get; set; }
                        public string Name { get; set; }
                        public bool IsActive { get; set; }
                        public int CategoryId { get; set; }
                    }
                }
                """);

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
        [InlineData("Create")]
        [InlineData("Edit")]
        public async Task StandaloneViewKeepsInlineFields(string templateName)
        {
            using var files = new TemporaryFileProvider();
            var scaffolder = CreateScaffolder(files.Root, "5");
            var output = Path.Combine(files.Root, "ProductForm.cshtml");
            await scaffolder.GenerateView(
                new ViewGeneratorModel { ViewName = "ProductForm", TemplateName = templateName },
                CreateModel(), output);

            var view = File.ReadAllText(output);
            Assert.Contains("<form asp-action=\"ProductForm\">", view);
            Assert.Contains("<input asp-for=\"Name\"", view);
            Assert.Contains("asp-items=\"ViewBag.CategoryId\"", view);
            Assert.DoesNotContain("_FormFields", view);
            Assert.False(File.Exists(Path.Combine(files.Root, "_FormFields.cshtml")));
            Assert.Equal(templateName == "Edit", view.Contains("type=\"hidden\" asp-for=\"Id\"", StringComparison.Ordinal));
            Assert.Equal(templateName == "Edit", view.Contains("asp-validation-for=\"CategoryId\"", StringComparison.Ordinal));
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

        private static EFModelBasedViewScaffolder CreateScaffolder(string root, string bootstrapVersion)
        {
            var repo = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(repo.FullName, "All.sln")))
            {
                repo = repo.Parent ?? throw new DirectoryNotFoundException("Could not locate All.sln.");
            }

            var source = Path.Combine(repo.FullName, "src", "Scaffolding", "VS.Web.CG.Mvc", "Templates", "ViewGenerator", $"Bootstrap{bootstrapVersion}");
            var destination = bootstrapVersion == "4"
                ? Path.Combine(root, "Templates", "ViewGenerator_Versioned", "Bootstrap4")
                : Path.Combine(root, "Templates", "ViewGenerator");
            Directory.CreateDirectory(destination);
            foreach (var template in Directory.GetFiles(source, "*.cshtml"))
            {
                File.Copy(template, Path.Combine(destination, Path.GetFileName(template)));
            }
            File.Copy(Path.Combine(source, "..", "Shared", "_FormFields.cshtml"), Path.Combine(destination, "_FormFields.cshtml"));

            var context = new CommonProjectContext
            {
                PackageDependencies = Array.Empty<DependencyDescription>(),
                CompilationAssemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                    .Split(Path.PathSeparator)
                    .Select(path => new ResolvedReference(Path.GetFileNameWithoutExtension(path), path))
            };
            var application = new ApplicationInfo("TestApp", root);
            var fileSystem = new DefaultFileSystem();
            var compilation = new RoslynCompilationService(application, new DefaultAssemblyLoadContext(), context);
            var actions = new CodeGeneratorActionsService(new RazorTemplating(compilation), new FilesLocator(), fileSystem);
            return new EFModelBasedViewScaffolder(context, application, Mock.Of<IModelTypesLocator>(),
                Mock.Of<IEntityFrameworkService>(), actions, Mock.Of<IServiceProvider>(), Mock.Of<ILogger>(), fileSystem);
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