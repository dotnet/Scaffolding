// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Metadata.Conventions;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGeneration.DotNet;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating.Compilation;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Controller;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Razor;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class IncludeTemplateTests
    {
        private static readonly string[] ReferencePaths =
            ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator);

        private static readonly CSharpCompilation GeneratedCodeCompilation = CSharpCompilation.Create(
            "GeneratedIncludes",
            references: ReferencePaths.Select(path => MetadataReference.CreateFromFile(path)),
            options: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        public static IEnumerable<object[]> IncludeTemplates()
        {
            foreach (var legacy in new[] { true, false })
            {
                var controller = legacy ? "ControllerGenerator" : "EfController";
                yield return new object[] { legacy, Path.Combine(controller, "MvcControllerWithContext.cshtml"), "Property" };

                var pages = legacy ? "RazorPageGenerator" : "RazorPages";
                foreach (var page in new[] { "List", "Details", "Edit", "Delete" })
                {
                    yield return new object[] { legacy, Path.Combine(pages, "Bootstrap4", page + "PageModel.cshtml"), "Property" };
                }

                yield return new object[] { legacy, Path.Combine(pages, "Bootstrap5", "ListPageModel.cshtml"), "Property" };
            }

            yield return new object[] { true, Path.Combine("RazorPageGenerator", "Bootstrap5", "ListPageModel.cshtml"), "Listing" };
        }

        [Theory]
        [MemberData(nameof(IncludeTemplates))]
        public async Task TemplatesGenerateCompilableNavigationIncludes(bool legacy, string templatePath, string modelName)
        {
            var repo = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(repo.FullName, "All.sln")))
            {
                repo = repo.Parent ?? throw new DirectoryNotFoundException("Could not locate All.sln.");
            }

            var root = legacy
                ? Path.Combine(repo.FullName, "src", "Scaffolding", "VS.Web.CG.Mvc", "Templates")
                : Path.Combine(repo.FullName, "src", "dotnet-scaffolding", "dotnet-scaffold", "AspNet", "Templates", "net8.0");
            var isController = Path.GetFileName(templatePath) == "MvcControllerWithContext.cshtml";

            var builder = new ModelBuilder(new ConventionSet());
            builder.Entity<City>().HasKey(city => city.Id);
            builder.Entity<City>().Property(city => city.Name);
            builder.Entity<Property>().HasKey(property => property.Id);
            builder.Entity<Property>().HasOne(property => property.City).WithMany()
                .HasForeignKey(property => property.CityId);
            var metadata = new ModelMetadata(builder.FinalizeModel().FindEntityType(typeof(Property)), typeof(CityBreaksContext));
            var modelType = new ModelType { Name = modelName, FullName = "Example." + modelName, Namespace = "Example" };
            object model = isController
                ? new ControllerWithContextTemplateModel(modelType, "Example.CityBreaksContext")
                {
                    ControllerName = "PropertiesController",
                    ControllerNamespace = "Example.Controllers",
                    ModelMetadata = metadata
                }
                : new RazorPageWithContextTemplateModel2(modelType, "Example.CityBreaksContext")
                {
                    NamespaceName = "Example.Pages",
                    PageModelClassName = "PropertyPageModel",
                    ViewDataTypeShortName = modelName,
                    ModelMetadata = metadata
                };

            var context = new CommonProjectContext
            {
                CompilationAssemblies = ReferencePaths.Select(path => new ResolvedReference(Path.GetFileNameWithoutExtension(path), path))
            };
            var compilation = new RoslynCompilationService(
                new ApplicationInfo("TestApp", repo.FullName), new DefaultAssemblyLoadContext(), context);
            var template = File.ReadAllText(Path.Combine(root, templatePath));
            var result = await new RazorTemplating(compilation).RunTemplateAsync(template, model);
            Assert.Null(result.ProcessingException);

            var fixture = CSharpSyntaxTree.ParseText($$"""
                using Microsoft.EntityFrameworkCore;

                namespace Example
                {
                    public class {{modelName}}
                    {
                        public int Id { get; set; }
                        public int CityId { get; set; }
                        public City City { get; set; }
                    }

                    public class City
                    {
                        public int Id { get; set; }
                        public string Name { get; set; }
                    }

                    public class CityBreaksContext : DbContext
                    {
                        public DbSet<{{modelName}}> Properties { get; set; }
                        public DbSet<City> Cities { get; set; }
                    }
                }
                """);
            var generated = CSharpSyntaxTree.ParseText(result.GeneratedText, path: templatePath);
            Assert.Empty(GeneratedCodeCompilation.AddSyntaxTrees(fixture, generated).GetDiagnostics()
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

            var parameter = modelName == "Property" ? "p" : "l";
            var include = $".Include({parameter} => {parameter}.City)";
            Assert.Equal(isController ? 3 : 1, result.GeneratedText.Split(include, StringSplitOptions.None).Length - 1);
        }

        [Theory]
        [InlineData("Acme.class", false, "Acme._class.Data", "Acme._class.Pages.Movies")]
        [InlineData("RazorPagesMovie", true, "RazorPagesMovie.Data2", "RazorPagesMovie.Pages.Movies")]
        public async Task RazorPagesWithNewContextGenerateCompilableNamespaces(
            string rootNamespace, bool namespaceCollision, string contextNamespace, string pageNamespace)
        {
            var repo = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(repo.FullName, "All.sln")))
            {
                repo = repo.Parent ?? throw new DirectoryNotFoundException("Could not locate All.sln.");
            }

            var templates = Path.Combine(repo.FullName, "src", "Scaffolding");
            var modelType = new ModelType { Name = "Movie", FullName = "RazorPagesMovie.Models.Movie", Namespace = "RazorPagesMovie.Models" };
            var locator = new Mock<IModelTypesLocator>();
            locator.Setup(l => l.GetType("Movie")).Returns(new[] { modelType });
            if (namespaceCollision)
            {
                foreach (var name in new[] { "RazorPagesMovie.Data", "RazorPagesMovie.Data1" })
                {
                    locator.Setup(l => l.GetType(name)).Returns(new[] { new ModelType { FullName = name } });
                }
            }

            var fixture = CSharpSyntaxTree.ParseText("""
                namespace RazorPagesMovie.Models
                {
                    public class Movie
                    {
                        public int Id { get; set; }
                        public string Title { get; set; }
                    }
                }
                """);
            var program = CSharpSyntaxTree.ParseText("""
                using System;
                using Microsoft.AspNetCore.Builder;
                using Microsoft.Extensions.Configuration;
                using Microsoft.Extensions.DependencyInjection;
                public class Program
                {
                    public static void Main(string[] args)
                    {
                        var builder = WebApplication.CreateBuilder(args);
                        builder.Services.AddRazorPages();
                    }
                }
                """);
            var generated = new List<SyntaxTree> { fixture };
            if (namespaceCollision)
            {
                generated.Add(CSharpSyntaxTree.ParseText(
                    "namespace RazorPagesMovie { public class Data { } public class Data1 { } }"));
            }

            var compilation = GeneratedCodeCompilation.AddSyntaxTrees(program);
            var programType = ModelType.FromITypeSymbol(compilation.GetTypeByMetadataName("Program"));
            var builder = new ModelBuilder(new ConventionSet());
            builder.Entity<Movie>().HasKey(movie => movie.Id);
            builder.Entity<Movie>().Property(movie => movie.Title);
            var metadata = new ModelMetadata(builder.FinalizeModel().FindEntityType(typeof(Movie)), typeof(MovieContext));
            var project = new CommonProjectContext
            {
                RootNamespace = rootNamespace,
                CompilationAssemblies = ReferencePaths.Select(path => new ResolvedReference(Path.GetFileNameWithoutExtension(path), path))
            };
            var app = new ApplicationInfo("RazorPagesMovie", repo.FullName);
            var templating = new RazorTemplating(new RoslynCompilationService(app, new DefaultAssemblyLoadContext(), project));
            var editor = new DbContextEditorServices(project, app, Mock.Of<IFilesLocator>(), templating, Mock.Of<IConnectionStringsWriter>());
            var efService = new Mock<IEntityFrameworkService>();
            efService.Setup(e => e.GetModelMetadata(It.IsAny<string>(), modelType, string.Empty, DbProvider.SqlServer, false))
                .Returns(async (string fullName, ModelType model, string area, DbProvider provider, bool useFactory) =>
                {
                    Assert.Equal(contextNamespace + ".RazorPagesMovieContext", fullName);
                    var contextModel = new NewDbContextTemplateModel(fullName, model, programType, false);
                    var result = await templating.RunTemplateAsync(
                        File.ReadAllText(Path.Combine(templates, "VS.Web.CG.EFCore", "Templates", "DbContext", "NewLocalDbContext.cshtml")),
                        contextModel);
                    Assert.Null(result.ProcessingException);
                    generated.Add(CSharpSyntaxTree.ParseText(result.GeneratedText));
                    var registration = editor.EditStartupForNewContext(programType, new Dictionary<string, string>
                    {
                        [nameof(NewDbContextTemplateModel.DbContextTypeName)] = contextModel.DbContextTypeName,
                        [nameof(NewDbContextTemplateModel.DbContextNamespace)] = contextModel.DbContextNamespace,
                        ["dataBaseName"] = "Movies",
                        ["databaseProvider"] = DbProvider.SqlServer.ToString(),
                        ["useTopLevelStatements"] = bool.FalseString
                    });
                    Assert.True(registration.Edited);
                    Assert.Contains("using " + contextNamespace + ";", registration.NewTree.ToString());
                    Assert.Contains("AddDbContext<RazorPagesMovieContext>", registration.NewTree.ToString());
                    generated.Add(registration.NewTree); 
                    return new ContextProcessingResult { ContextProcessingStatus = ContextProcessingStatus.ContextAdded, ModelMetadata = metadata };
                });
            var actions = new Mock<ICodeGeneratorActionsService>();
            var pageCount = 0;
            actions.Setup(a => a.AddFileFromTemplateAsync(It.IsAny<string>(), It.IsAny<string>(), It.IsAny<IEnumerable<string>>(), It.IsAny<object>()))
                .Returns(async (string output, string template, IEnumerable<string> folders, object model) =>
                {
                    var pageModel = Assert.IsType<RazorPageWithContextTemplateModel2>(model);
                    Assert.Equal(pageNamespace, pageModel.NamespaceName);
                    Assert.Equal(contextNamespace + ".RazorPagesMovieContext", pageModel.ContextTypeName);
                    if (output.EndsWith(".cs", StringComparison.Ordinal))
                    {
                        var result = await templating.RunTemplateAsync(
                            File.ReadAllText(Path.Combine(folders.Single(), "Bootstrap5", template)), model);
                        Assert.Null(result.ProcessingException);
                        generated.Add(CSharpSyntaxTree.ParseText(result.GeneratedText, path: output));
                        pageCount++;
                    }
                });
            var scaffolder = new NamespaceTestScaffolder(project, app, locator.Object, efService.Object, actions.Object,
                Path.Combine(templates, "VS.Web.CG.Mvc", "Templates", "RazorPageGenerator"));

            await scaffolder.GenerateViews(new RazorPageGeneratorModel
            {
                ModelClass = "Movie",
                DataContextClass = "RazorPagesMovieContext",
                DatabaseProviderString = "sqlserver",
                RelativeFolderPath = Path.Combine("Pages", "Movies")
            });

            Assert.Equal(5, pageCount);
            var generatedCompilation = GeneratedCodeCompilation.AddSyntaxTrees(generated);
            Assert.NotNull(generatedCompilation.GetTypeByMetadataName(contextNamespace + ".RazorPagesMovieContext"));
            Assert.Empty(generatedCompilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
            efService.VerifyAll();
        }

        private sealed class NamespaceTestScaffolder : EFModelBasedRazorPageScaffolder
        {
            private readonly string _templates;

            public NamespaceTestScaffolder(IProjectContext project, IApplicationInfo app, IModelTypesLocator locator,
                IEntityFrameworkService efService, ICodeGeneratorActionsService actions, string templates)
                : base(project, app, locator, efService, actions, Mock.Of<IServiceProvider>(), Mock.Of<ILogger>(), SimulationModeFileSystem.Instance)
            {
                _templates = templates;
            }

            public override IEnumerable<string> TemplateFolders => new[] { _templates };
        }

        private class Movie
        {
            public int Id { get; set; }
            public string Title { get; set; }
        }

        private class MovieContext : DbContext
        {
            public DbSet<Movie> Movie { get; set; }
        }

        private class Property
        {
            public int Id { get; set; }
            public int CityId { get; set; }
            public City City { get; set; }
        }

        private class City
        {
            public int Id { get; set; }
            public string Name { get; set; }
        }

        private class CityBreaksContext : DbContext
        {
            public DbSet<Property> Properties { get; set; }
            public DbSet<City> Cities { get; set; }
        }
    }
}