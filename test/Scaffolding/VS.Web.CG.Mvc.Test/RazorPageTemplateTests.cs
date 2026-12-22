// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating.Compilation;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Razor;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Test
{
    public class RazorPageTemplateTests
    {
        [Theory]
        [InlineData("4", "Create")]
        [InlineData("4", "Delete")]
        [InlineData("4", "Details")]
        [InlineData("4", "Edit")]
        [InlineData("4", "List")]
        [InlineData("5", "Create")]
        [InlineData("5", "Delete")]
        [InlineData("5", "Details")]
        [InlineData("5", "Edit")]
        [InlineData("5", "List")]
        public async Task ModelPropertyCompilesWhenNamespaceMatchesModelName(string bootstrapVersion, string templateName)
        {
            var platformAssemblies = Assert.IsType<string>(AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"));
            var references = platformAssemblies.Split(Path.PathSeparator)
                .Append(typeof(RazorTemplateBase).Assembly.Location)
                .Append(typeof(Microsoft.AspNetCore.Razor.Hosting.RazorCompiledItemAttribute).Assembly.Location)
                .Append(typeof(Microsoft.CSharp.RuntimeBinder.Binder).Assembly.Location)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => MetadataReference.CreateFromFile(path))
                .ToArray();

            var compilationService = new Mock<ICompilationService>();
            compilationService.Setup(service => service.Compile(It.IsAny<string>()))
                .Returns((string content) =>
                {
                    var compilation = CSharpCompilation.Create(
                        "RazorTemplate" + Guid.NewGuid().ToString("N"),
                        new[] { CSharpSyntaxTree.ParseText(content) },
                        references,
                        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                    using (var stream = new MemoryStream())
                    {
                        var result = compilation.Emit(stream);
                        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
                        var compiledType = Assembly.Load(stream.ToArray()).GetExportedTypes()
                            .Single(type => typeof(RazorTemplateBase).IsAssignableFrom(type));
                        return CompilationResult.Successful(content, compiledType);
                    }
                });

            var primaryKey = new Mock<IPropertyMetadata>();
            primaryKey.SetupGet(property => property.PropertyName).Returns("Id");
            primaryKey.SetupGet(property => property.ShortTypeName).Returns("int");
            primaryKey.SetupGet(property => property.TypeName).Returns("System.Int32");
            var metadata = new Mock<IModelMetadata>();
            metadata.SetupGet(model => model.EntitySetName).Returns("Movies");
            metadata.SetupGet(model => model.PrimaryKeys).Returns(new[] { primaryKey.Object });
            metadata.SetupGet(model => model.Navigations).Returns(Array.Empty<INavigationMetadata>());

            var modelType = new ModelType
            {
                Name = "Movie",
                FullName = "Demo.Models.Movie",
                Namespace = "Demo.Models"
            };
            var templateModel = new RazorPageWithContextTemplateModel(modelType, "Demo.Data.MovieContext")
            {
                NamespaceName = "Demo.Pages.Movie",
                PageModelClassName = templateName + "Model",
                ViewDataTypeName = modelType.FullName,
                ViewDataTypeShortName = modelType.Name,
                ModelMetadata = metadata.Object
            };

            var resourceName = $"RazorPageTemplates.Bootstrap{bootstrapVersion}.{templateName}PageModel.cshtml";
            using (var stream = typeof(RazorPageTemplateTests).Assembly.GetManifestResourceStream(resourceName))
            {
                Assert.NotNull(stream);
                using (var reader = new StreamReader(stream))
                {
                    var templating = new RazorTemplating(compilationService.Object);
                    var result = await templating.RunTemplateAsync(await reader.ReadToEndAsync(), templateModel);
                    Assert.Null(result.ProcessingException);

                    var property = Assert.Single(CSharpSyntaxTree.ParseText(result.GeneratedText).GetRoot()
                        .DescendantNodes().OfType<PropertyDeclarationSyntax>()
                        .Where(node => node.Identifier.ValueText == "Movie"));

                    // Compile the actual property in the colliding namespace without requiring an EF application.
                    var source = @"
using System.Collections.Generic;
using Demo.Models;
namespace Demo.Models { public class Movie { } }
namespace Demo.Pages.Movie
{
    public class PageModel
    {
" + property.WithAttributeLists(default).ToFullString() + @"
    }
}";
                    var compilation = CSharpCompilation.Create(
                        "GeneratedModelProperty",
                        new[] { CSharpSyntaxTree.ParseText(source) },
                        references,
                        new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                    Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
                }
            }
        }
    }
}
