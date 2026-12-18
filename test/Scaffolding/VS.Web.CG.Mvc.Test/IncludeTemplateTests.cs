// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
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
                yield return new object[] { legacy, Path.Combine(controller, "MvcControllerWithContext.cshtml"), "Property", null };

                var pages = legacy ? "RazorPageGenerator" : "RazorPages";
                foreach (var page in new[] { "List", "Details", "Edit", "Delete" })
                {
                    yield return new object[] { legacy, Path.Combine(pages, "Bootstrap4", page + "PageModel.cshtml"), "Property", null };
                }

                yield return new object[] { legacy, Path.Combine(pages, "Bootstrap5", "ListPageModel.cshtml"), "Property", null };
            }

            yield return new object[] { true, Path.Combine("RazorPageGenerator", "Bootstrap5", "ListPageModel.cshtml"), "Listing", null };
        }

        [Theory]
        [MemberData(nameof(IncludeTemplates))]
        [InlineData(true, "ControllerGenerator/ApiControllerWithContext.cshtml", "Property", "view")]
        [InlineData(true, "ControllerGenerator/ApiControllerWithContext.cshtml", "Property", "table")]
        [InlineData(true, "ControllerGenerator/ApiControllerWithContext.cshtml", "Property", "private-view")]
        [InlineData(true, "ControllerGenerator/ApiControllerWithContext.cshtml", "Property", null)]
        public async Task TemplatesGenerateCompilableCode(bool legacy, string templatePath, string modelName, string keylessMapping)
        {
            var repo = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(repo.FullName, "All.sln")))
            {
                repo = repo.Parent ?? throw new DirectoryNotFoundException("Could not locate All.sln.");
            }

            var root = legacy
                ? Path.Combine(repo.FullName, "src", "Scaffolding", "VS.Web.CG.Mvc", "Templates")
                : Path.Combine(repo.FullName, "src", "dotnet-scaffolding", "dotnet-scaffold", "AspNet", "Templates", "net8.0");
            var isApi = Path.GetFileName(templatePath) == "ApiControllerWithContext.cshtml";
            var isController = isApi || Path.GetFileName(templatePath) == "MvcControllerWithContext.cshtml";

            var builder = new ModelBuilder(new ConventionSet());
            builder.Entity<City>().HasKey(city => city.Id);
            builder.Entity<City>().Property(city => city.Name);
            if (keylessMapping == null)
            {
                builder.Entity<Property>().HasKey(property => property.Id);
            }
            else if (keylessMapping is "view" or "private-view")
            {
                builder.Entity<Property>().HasNoKey().ToView("Properties");
            }
            else
            {
                builder.Entity<Property>().HasNoKey().ToTable("Properties");
            }
            builder.Entity<Property>().HasOne(property => property.City).WithMany()
                .HasForeignKey(property => property.CityId);
            var contextType = keylessMapping switch
            {
                "table" => typeof(KeylessContext),
                "private-view" => typeof(PrivateSetContext),
                _ => typeof(CityBreaksContext)
            };
            var metadata = new ModelMetadata(builder.FinalizeModel().FindEntityType(typeof(Property)), contextType);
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

            var setAccess = keylessMapping == "private-view" ? "private" : "public";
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
                        {{setAccess}} DbSet<{{modelName}}> Properties { get; set; }
                        public DbSet<City> Cities { get; set; }
                    }
                }
                """);
            var generated = CSharpSyntaxTree.ParseText(result.GeneratedText, path: templatePath);
            Assert.Empty(GeneratedCodeCompilation.AddSyntaxTrees(fixture, generated).GetDiagnostics()
                .Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

            if (isApi)
            {
                Assert.Contains("[HttpGet]", result.GeneratedText);
                var query = keylessMapping == null ? "Properties" : "Set<Property>()";
                Assert.Contains($"return await _context.{query}.ToListAsync();", result.GeneratedText);
                var attributes = generated.GetRoot().DescendantNodes()
                    .OfType<AttributeSyntax>()
                    .Select(attribute => attribute.ToString())
                    .Where(attribute => attribute.StartsWith("Http", StringComparison.Ordinal));
                Assert.Equal(keylessMapping == null
                    ? new[] { "HttpGet", "HttpGet(\"{id}\")", "HttpPut(\"{id}\")", "HttpPost", "HttpDelete(\"{id}\")" }
                    : new[] { "HttpGet" }, attributes);
                return;
            }

            var parameter = modelName == "Property" ? "p" : "l";
            var include = $".Include({parameter} => {parameter}.City)";
            Assert.Equal(isController ? 3 : 1, result.GeneratedText.Split(include, StringSplitOptions.None).Length - 1);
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

        private class KeylessContext : DbContext
        {
        }

        private class PrivateSetContext : DbContext
        {
            private DbSet<Property> Properties { get; set; }
        }
    }
}