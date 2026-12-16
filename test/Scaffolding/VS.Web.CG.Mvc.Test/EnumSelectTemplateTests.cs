// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGeneration.DotNet;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating.Compilation;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Razor;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.View;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class EnumSelectTemplateTests
    {
        private static string TestTargetFramework
        {
            get
            {
                var attribute = typeof(EnumSelectTemplateTests).Assembly.GetCustomAttribute<TargetFrameworkAttribute>()
                    ?? throw new InvalidOperationException("The test assembly has no target framework.");
                var version = new FrameworkName(attribute.FrameworkName).Version;
                return $"net{version.Major}.{version.Minor}";
            }
        }

        [Theory]
        [InlineData("4")]
        [InlineData("5")]
        public async Task CreateAndEditFormsRenderEnumOptions(string bootstrapVersion)
        {
            using var files = new TemporaryFileProvider();
            var scaffolder = CreateScaffolder(files.Root, bootstrapVersion);
            var output = Path.Combine(files.Root, "Views", "Products");
            await scaffolder.GenerateViews(
                new Dictionary<string, string> { ["Create"] = "Create", ["Edit"] = "Edit" },
                new ViewGeneratorModel { BootstrapVersion = bootstrapVersion, UseDefaultLayout = true },
                CreateModel(), output);

            await GenerateRazorPages(files, bootstrapVersion);
            await BuildAndRunGeneratedViews(files);
        }

        private static async Task BuildAndRunGeneratedViews(TemporaryFileProvider files)
        {
            files.Add("GeneratedViews.csproj", $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>{TestTargetFramework}</TargetFramework>
                    <ImplicitUsings>enable</ImplicitUsings>
                    <Nullable>enable</Nullable>
                    <WarningsAsErrors>CS8602</WarningsAsErrors>
                    <NuGetAudit>false</NuGetAudit>
                  </PropertyGroup>
                  <ItemGroup>
                    <Content Remove="Templates\**" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(files.Root, "Views", "_ViewImports.cshtml"),
                "@addTagHelper *, Microsoft.AspNetCore.Mvc.TagHelpers");
            File.Copy(Path.Combine(files.Root, "Views", "_ViewImports.cshtml"), Path.Combine(files.Root, "Pages", "_ViewImports.cshtml"));
            files.Add("Program.cs", """"
                using System.Net;
                using System.Text.RegularExpressions;
                using Example;
                using Microsoft.AspNetCore.Mvc;
                using Microsoft.AspNetCore.Mvc.RazorPages;

                var builder = WebApplication.CreateBuilder(args);
                builder.WebHost.ConfigureKestrel(options => options.Listen(IPAddress.Loopback, 0));
                builder.Logging.ClearProviders();
                builder.Services.AddControllersWithViews();
                builder.Services.AddRazorPages();
                await using var app = builder.Build();
                app.MapDefaultControllerRoute();
                app.MapRazorPages();
                await app.StartAsync();
                using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
                foreach (var action in new[] { "Create", "Edit", "EditWithValue" })
                {
                    var mvcPath = "/Products/" + action;
                    var selectedOption = action == "EditWithValue" ? "Laptop" : string.Empty;
                    AssertCategoryOptions(await client.GetStringAsync(mvcPath), "Category", mvcPath, selectedOption);
                    AssertCategoryOptions(await client.GetStringAsync("/" + action), "Product.Category", "/" + action, selectedOption);
                }
                await app.StopAsync();

                static void AssertCategoryOptions(string html, string field, string path, string selectedOption)
                {
                    var category = Regex.Match(html, $"""<select\b[^>]*\bname="{Regex.Escape(field)}"[^>]*>([\s\S]*?)</select>""");
                    var options = Regex.Matches(category.Groups[1].Value, """<option\b([^>]*)>([^<]*)</option>""");
                    var selected = options.SingleOrDefault(option => option.Groups[1].Value.Contains("selected=\"selected\""));
                    if (!options.Select(option => option.Groups[2].Value).SequenceEqual(new[] { "", "Mobile", "Laptop", "Tablet" }) ||
                        !options[0].Groups[1].Value.Contains("value=\"\"") ||
                        (selectedOption.Length == 0
                            ? selected is not null && selected.Groups[2].Value.Length != 0
                            : selected?.Groups[2].Value != selectedOption))
                    {
                        throw new InvalidOperationException($"Unexpected enum options for {path}: {category.Value}");
                    }
                }

                namespace Example
                {
                    public class CreateModel : PageModel
                    {
                        public Product Product { get; set; } = new();
                    }

                    public class EditModel : PageModel
                    {
                        public Product Product { get; set; } = new();
                    }

                    public class EditWithValueModel : PageModel
                    {
                        public Product Product { get; set; } = new() { Category = ProductCategories<int>.Kind.Laptop };
                    }

                    public class ProductsController : Controller
                    {
                        public IActionResult Create() => View();
                        public IActionResult Edit() => View(new Product { Id = 1 });
                        public IActionResult EditWithValue() => View("Edit", new Product { Id = 1, Category = ProductCategories<int>.Kind.Laptop });
                    }

                    public class Product
                    {
                        public int Id { get; set; }
                        public ProductCategories<int>.Kind? Category { get; set; }
                    }
                }

                public static class ProductCategories<T>
                {
                    public enum Kind
                    {
                        Mobile,
                        Laptop,
                        Tablet
                    }
                }
                """");

            var dotNetPath = GetDotNetPath();
            var startInfo = new ProcessStartInfo(dotNetPath)
            {
                WorkingDirectory = GetRepoRoot(),
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            startInfo.Environment["DOTNET_ROOT"] = Path.GetDirectoryName(dotNetPath);
            startInfo.ArgumentList.Add("run");
            startInfo.ArgumentList.Add("--project");
            startInfo.ArgumentList.Add(Path.Combine(files.Root, "GeneratedViews.csproj"));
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

        private static async Task GenerateRazorPages(TemporaryFileProvider files, string bootstrapVersion)
        {
            var application = new ApplicationInfo("TestApp", files.Root);
            var actions = CreateActions(application, CreateProjectContext(), new DefaultFileSystem());
            var source = Path.Combine(GetTemplateRoot(), "RazorPageGenerator", $"Bootstrap{bootstrapVersion}");
            var model = CreateModel();
            var pages = Path.Combine(files.Root, "Pages");
            Directory.CreateDirectory(pages);
            foreach (var page in new[] { "Create", "Edit", "EditWithValue" })
            {
                var template = page == "Create" ? "Create" : "Edit";
                var name = $"{page}.cshtml";
                await actions.AddFileFromTemplateAsync(Path.Combine(pages, name), $"{template}.cshtml", new[] { source },
                    new RazorPageWithContextTemplateModel(model.ModelType, "Example.ProductContext")
                    {
                        NamespaceName = "Example",
                        PageModelClassName = $"{page}Model",
                        RazorPageName = page,
                        ViewDataTypeShortName = model.ModelType.Name,
                        ModelMetadata = model.ContextProcessingResult.ModelMetadata
                    });
            }
        }

        private static ModelTypeAndContextModel CreateModel()
        {
            var metadata = new Mock<IModelMetadata>();
            metadata.Setup(m => m.Properties).Returns(new[]
            {
                new PropertyMetadata(typeof(Product).GetProperty(nameof(Product.Id))) { IsPrimaryKey = true, IsAutoGenerated = true },
                new PropertyMetadata(typeof(Product).GetProperty(nameof(Product.Category)))
            });
            return new ModelTypeAndContextModel
            {
                ModelType = new ModelType { Name = "Product", FullName = "Example.Product" },
                ContextProcessingResult = new ContextProcessingResult { ModelMetadata = metadata.Object }
            };
        }

        private static string GetRepoRoot()
        {
            var repo = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(repo.FullName, "All.sln")))
            {
                repo = repo.Parent ?? throw new DirectoryNotFoundException("Could not locate All.sln.");
            }

            return repo.FullName;
        }

        private static string GetTemplateRoot() =>
            Path.Combine(GetRepoRoot(), "src", "Scaffolding", "VS.Web.CG.Mvc", "Templates");

        private static string GetDotNetPath()
        {
            var repoRoot = GetRepoRoot();
            var runtimeRoot = Path.GetFullPath(Path.Combine(RuntimeEnvironment.GetRuntimeDirectory(), "..", "..", ".."));
            foreach (var directory in new[]
            {
                Environment.GetEnvironmentVariable("DOTNET_INSTALL_DIR"),
                Path.Combine(repoRoot, ".dotnet"),
                Environment.GetEnvironmentVariable("DOTNET_ROOT"),
                runtimeRoot
            })
            {
                if (string.IsNullOrEmpty(directory))
                {
                    continue;
                }

                var path = Path.Combine(directory, RuntimeInformation.IsOSPlatform(OSPlatform.Windows) ? "dotnet.exe" : "dotnet");
                if (File.Exists(path))
                {
                    return path;
                }
            }

            throw new FileNotFoundException("Could not locate the .NET host used by the repository.");
        }

        private static EFModelBasedViewScaffolder CreateScaffolder(string root, string bootstrapVersion)
        {
            var source = Path.Combine(GetTemplateRoot(), "ViewGenerator", $"Bootstrap{bootstrapVersion}");
            var destination = bootstrapVersion == "4"
                ? Path.Combine(root, "Templates", "ViewGenerator_Versioned", "Bootstrap4")
                : Path.Combine(root, "Templates", "ViewGenerator");
            Directory.CreateDirectory(destination);
            foreach (var template in Directory.GetFiles(source, "*.cshtml"))
            {
                File.Copy(template, Path.Combine(destination, Path.GetFileName(template)));
            }
            File.Copy(Path.Combine(source, "..", "Shared", "_FormFields.cshtml"), Path.Combine(destination, "_FormFields.cshtml"));

            var context = CreateProjectContext();
            var application = new ApplicationInfo("TestApp", root);
            var fileSystem = new DefaultFileSystem();
            return new EFModelBasedViewScaffolder(context, application, Mock.Of<IModelTypesLocator>(),
                Mock.Of<IEntityFrameworkService>(), CreateActions(application, context, fileSystem),
                Mock.Of<IServiceProvider>(), Mock.Of<ILogger>(), fileSystem);
        }

        private static CommonProjectContext CreateProjectContext() =>
            new CommonProjectContext
            {
                PackageDependencies = Array.Empty<DependencyDescription>(),
                CompilationAssemblies = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                    .Split(Path.PathSeparator)
                    .Select(path => new ResolvedReference(Path.GetFileNameWithoutExtension(path), path))
            };

        private static CodeGeneratorActionsService CreateActions(ApplicationInfo application, CommonProjectContext context, DefaultFileSystem fileSystem)
        {
            var compilation = new RoslynCompilationService(application, new DefaultAssemblyLoadContext(), context);
            return new CodeGeneratorActionsService(new RazorTemplating(compilation), new FilesLocator(), fileSystem);
        }

        private class Product
        {
            public int Id { get; set; }
            public DayOfWeek? Category { get; set; }
        }
    }
}