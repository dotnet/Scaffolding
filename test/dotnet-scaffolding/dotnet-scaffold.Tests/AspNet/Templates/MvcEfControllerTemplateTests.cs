// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.ModelBinding;
using Microsoft.AspNetCore.Mvc.ModelBinding.Binders;
using Microsoft.AspNetCore.Routing;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.DotNet.Scaffolding.TextTemplating;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Common;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Models;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Primitives;
using Xunit;

using AspNetProjectInfo = Microsoft.DotNet.Tools.Scaffold.AspNet.Common.ProjectInfo;

using Net9MvcEfController = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net9.EfController.MvcEfController;
using Net10MvcEfController = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net10.EfController.MvcEfController;
using Net11MvcEfController = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net11.EfController.MvcEfController;
using Net9RazorCreateModel = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net9.RazorPages.CreateModel;
using Net10RazorCreateModel = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net10.RazorPages.CreateModel;
using Net11RazorCreateModel = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net11.RazorPages.CreateModel;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Templates;

/// <summary>
/// Tests for the MvcEfController template to verify that the [Bind] attribute and
/// action parameter names are generated from the actual model properties, not
/// hardcoded values (regression for "movie" bug).
/// </summary>
public class MvcEfControllerTemplateTests
{
    [Theory]
    [InlineData(9, false)]
    [InlineData(10, false)]
    [InlineData(11, false)]
    [InlineData(9, true)]
    [InlineData(10, true)]
    [InlineData(11, true)]
    public void QualifiedTypes_ResolveSelectedModelAndContextDespiteNameConflicts(int framework, bool api)
    {
        var declarations = CSharpSyntaxTree.ParseText("""
            namespace Models
            {
                public class Blog { public int BlogId { get; set; } public string Url { get; set; } }
                public class BloggingContext { }
            }
            namespace Data { public class Blog { } public class BloggingContext { } }
            public class Blog { }
            public class BloggingContext { }
            """);
        var compilation = CSharpCompilation.Create("App", new[] { declarations },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) });
        var modelInfo = ClassAnalyzers.GetValidatedModelInfo(
            compilation.GetTypeByMetadataName("Models.Blog"), "Models.Blog", NullLogger.Instance, compilation);
        Assert.NotNull(modelInfo);
        var model = CreateBlogEfControllerModel(modelInfo);
        model.DbContextInfo.DbContextNamespace = "Data";
        model.DbContextInfo.RegistrationTypeName = "global::Data.BloggingContext";
        ITextTransformation template = (framework, api) switch
        {
            (9, false) => new Net9MvcEfController(),
            (10, false) => new Net10MvcEfController(),
            (11, false) => new Net11MvcEfController(),
            (9, true) => new Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net9.EfController.ApiEfController(),
            (10, true) => new Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net10.EfController.ApiEfController(),
            _ => new Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net11.EfController.ApiEfController()
        };
        template.Session = new Dictionary<string, object> { { "Model", model } };
        template.Initialize();

        var result = template.TransformText();
        var tree = CSharpSyntaxTree.ParseText(result);
        Assert.Empty(tree.GetDiagnostics());
        compilation = compilation.AddSyntaxTrees(tree);
        var semanticModel = compilation.GetSemanticModel(tree);
        var typeReferences = tree.GetRoot().DescendantNodes().OfType<QualifiedNameSyntax>().ToList();
        var modelReferences = typeReferences.Where(type => type.ToString() == "global::Models.Blog").ToList();
        var contextReferences = typeReferences.Where(type => type.ToString() == "global::Data.BloggingContext").ToList();

        Assert.Equal(api ? 5 : 2, modelReferences.Count);
        Assert.Equal(2, contextReferences.Count);
        foreach (var type in modelReferences.Concat(contextReferences))
        {
            Assert.True(SymbolEqualityComparer.Default.Equals(
                compilation.GetTypeByMetadataName(type.ToString()["global::".Length..]),
                semanticModel.GetTypeInfo(type).Type));
        }
        Assert.Contains(api ? "PostBlog(" : "Create([Bind(", result);
        Assert.DoesNotContain("Getglobal::", result);
        Assert.DoesNotContain("Postglobal::", result);
    }

    [Theory]
    [InlineData(9, "7", "13", 7)]
    [InlineData(9, null, "13", 13)]
    [InlineData(9, null, null, null)]
    [InlineData(10, "7", "13", 7)]
    [InlineData(10, null, "13", 13)]
    [InlineData(10, null, null, null)]
    [InlineData(11, "7", "13", 7)]
    [InlineData(11, null, "13", 13)]
    [InlineData(11, null, null, null)]
    public async Task MvcController_ShadowedTypesCompileAndPostIdIgnoresFormFields(int version, string? routeId, string? queryId, int? expectedId)
    {
        var model = CreateProductEfControllerModel();
        model.ControllerNamespace = "Contoso.Inventory.Controllers";
        model.ModelInfo.ModelTypeName = "Inventory";
        model.ModelInfo.ModelNamespace = "Contoso.Inventory.Models";
        model.DbContextInfo.DbContextClassName = "Inventory";
        model.DbContextInfo.DbContextNamespace = "Contoso.Inventory.Data";
        string controller = version switch
        {
            9 => CreateNet9Template(model).TransformText(),
            10 => CreateNet10Template(model).TransformText(),
            _ => CreateNet11Template(model).TransformText()
        };
        const string supportingTypes = """
            global using System;
            global using System.Linq;
            global using System.Threading.Tasks;
            namespace Contoso.Inventory
            {
                public class Controller { }
                public class Task { }
                public class IActionResult { }
                public class BindAttribute { }
                public class DbUpdateConcurrencyException { }
                namespace System { }
                namespace Microsoft { }
            }
            namespace Contoso.Inventory.Models
            {
                public class Inventory
                {
                    public int ProductId { get; set; }
                    public int Id { get; set; }
                    public string Name { get; set; }
                    public decimal Price { get; set; }
                }
            }
            namespace Contoso.Inventory.Data
            {
                public class Inventory : global::Microsoft.EntityFrameworkCore.DbContext
                {
                    public global::Microsoft.EntityFrameworkCore.DbSet<global::Contoso.Inventory.Models.Inventory> Products { get; set; }
                }
            }
            """;
        string[] assemblies = Assert.IsType<string>(AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator);
        var compilation = CSharpCompilation.Create($"ControllerTypeCollision{version}",
            new[] { CSharpSyntaxTree.ParseText(controller), CSharpSyntaxTree.ParseText(supportingTypes) },
            assemblies.Select(path => MetadataReference.CreateFromFile(path)),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        Assert.Empty(compilation.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        using var stream = new MemoryStream();
        Assert.True(compilation.Emit(stream).Success);
        var assembly = Assembly.Load(stream.ToArray());
        var controllerType = assembly.GetType("Contoso.Inventory.Controllers.ProductsController", throwOnError: true)!;
        var postActions = controllerType.GetMethods().Where(method =>
            method.Name == "DeleteConfirmed" || (method.Name == "Edit" && method.GetParameters().Length == 2)).ToList();
        Assert.Equal(2, postActions.Count);
        foreach (var action in postActions)
        {
            var route = new RouteData();
            if (routeId is not null)
            {
                route.Values["id"] = routeId;
            }
            var httpContext = new DefaultHttpContext();
            if (queryId is not null)
            {
                httpContext.Request.QueryString = new QueryString($"?id={queryId}");
            }
            var values = new CompositeValueProvider
            {
                new FormValueProvider(BindingSource.Form, new FormCollection(new Dictionary<string, StringValues>
                {
                    ["ProductId"] = "7", ["Id"] = "42"
                }), CultureInfo.InvariantCulture),
                new RouteValueProvider(BindingSource.Path, route.Values, CultureInfo.InvariantCulture),
                new QueryStringValueProvider(BindingSource.Query, httpContext.Request.Query, CultureInfo.InvariantCulture)
            };
            var binding = BindingInfo.GetBindingInfo(action.GetParameters()[0].GetCustomAttributes());
            Assert.NotNull(binding);
            var context = DefaultModelBindingContext.CreateBindingContext(
                new ActionContext(httpContext, route, new ActionDescriptor()), values,
                new EmptyModelMetadataProvider().GetMetadataForType(typeof(int?)), binding, "id");
            await new SimpleTypeModelBinder(typeof(int?), NullLoggerFactory.Instance).BindModelAsync(context);
            Assert.Equal(expectedId.HasValue, context.Result.IsModelSet);
            Assert.Equal(expectedId, (int?)context.Result.Model);
        }
    }

    [Theory]
    [InlineData(9, "Edit")]
    [InlineData(9, "Delete")]
    [InlineData(10, "Edit")]
    [InlineData(10, "Delete")]
    [InlineData(11, "Edit")]
    [InlineData(11, "Delete")]
    public void MvcView_PostForm_ExplicitlyCarriesEntityKey(int version, string action)
    {
        ITextTransformation template = (version, action) switch
        {
            (9, "Edit") => new Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net9.Views.Edit(),
            (9, _) => new Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net9.Views.Delete(),
            (10, "Edit") => new Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net10.Views.Edit(),
            (10, _) => new Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net10.Views.Delete(),
            (11, "Edit") => new Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net11.Views.Edit(),
            _ => new Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net11.Views.Delete()
        };
        var controller = CreateProductEfControllerModel();
        template.Session = new Dictionary<string, object>
        {
            ["Model"] = new ViewModel
            {
                PageType = action,
                ModelInfo = controller.ModelInfo,
                DbContextInfo = controller.DbContextInfo,
                ProjectInfo = controller.ProjectInfo
            }
        };
        template.Initialize();
        Assert.Contains($"asp-action=\"{action}\" asp-route-id=\"@Model.ProductId\"", template.TransformText());
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    public void MvcController_IdModel_DoesNotShadowRouteParameter(int version)
    {
        var model = CreateProductEfControllerModel();
        model.ModelInfo.ModelTypeName = "Id";
        string result = version switch
        {
            9 => CreateNet9Template(model).TransformText(),
            10 => CreateNet10Template(model).TransformText(),
            _ => CreateNet11Template(model).TransformText()
        };
        Assert.Contains("Details(int? id)", result);
        Assert.Contains("var entity = await", result);
        Assert.Contains("] global::Models.Id entity)", result);
        Assert.Contains("if (id != entity.ProductId)", result);
        Assert.DoesNotContain("var id =", result);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    public void MvcController_UsesIdForConventionalRoutes(int version)
    {
        var model = CreateProductEfControllerModel();
        string result = version switch
        {
            9 => CreateNet9Template(model).TransformText(),
            10 => CreateNet10Template(model).TransformText(),
            _ => CreateNet11Template(model).TransformText()
        };

        Assert.Contains("Details(int? id)", result);
        Assert.Contains("Edit(int? id)", result);
        Assert.Contains("Edit([FromRouteOrQueryAttribute] int? id, [global::Microsoft.AspNetCore.Mvc.BindAttribute(", result);
        Assert.Contains("Delete(int? id)", result);
        Assert.Contains("DeleteConfirmed([FromRouteOrQueryAttribute] int? id)", result);
        Assert.Contains("m.ProductId == id", result);
        Assert.Contains("if (id != product.ProductId)", result);
        Assert.DoesNotContain("int? productid", result);
    }

    [Theory]
    [InlineData(9)]
    [InlineData(10)]
    [InlineData(11)]
    public void MvcController_EmitsControllerNamespace(int version)
    {
        var model = CreateProductEfControllerModel();
        model.ControllerNamespace = "Store.Web.Controllers";
        string result = version switch
        {
            9 => CreateNet9Template(model).TransformText(),
            10 => CreateNet10Template(model).TransformText(),
            _ => CreateNet11Template(model).TransformText()
        };

        var root = CSharpSyntaxTree.ParseText(result).GetCompilationUnitRoot();
        var controller = Assert.Single(root.DescendantNodes().OfType<Microsoft.CodeAnalysis.CSharp.Syntax.ClassDeclarationSyntax>(),
            declaration => declaration.Identifier.ValueText == "ProductsController");
        var controllerNamespace = Assert.IsType<Microsoft.CodeAnalysis.CSharp.Syntax.FileScopedNamespaceDeclarationSyntax>(controller.Parent);
        Assert.Equal("Store.Web.Controllers", controllerNamespace.Name.ToString());
    }

    #region Net9 — [Bind] uses actual model properties

    [Fact]
    public void Net9_Create_BindAttribute_ContainsActualModelProperties()
    {
        // Arrange – Blog model: BlogId (PK), Url
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet9Template(model);

        // Act
        string result = template.TransformText();

        // Assert – must contain the real property names, not "Title,ReleaseDate,Genre,Price"
        Assert.Contains("[global::Microsoft.AspNetCore.Mvc.BindAttribute(\"BlogId,Url\")]", result);
    }

    [Fact]
    public void Net9_Create_ParameterName_UsesModelNameLowerCase()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet9Template(model);

        // Act
        string result = template.TransformText();

        // Assert – parameter must be named 'blog', not 'movie'
        Assert.Contains("Create([global::Microsoft.AspNetCore.Mvc.BindAttribute(", result);
        Assert.Contains("] global::Models.Blog blog)", result);
        Assert.DoesNotContain("] global::Models.Blog movie)", result);
    }

    [Fact]
    public void Net9_WhenModelAndDbContextShareNamespace_EmitsSingleUsing()
    {
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet9Template(model);

        string result = template.TransformText();

        Assert.Equal(1, CountOccurrences(result, "using Models;"));
    }

    [Fact]
    public void Net9_Edit_BindAttribute_ContainsActualModelProperties()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet9Template(model);

        // Act
        string result = template.TransformText();

        // Assert – Edit POST [Bind] must use real properties, not "Id,Title,ReleaseDate,Genre,Price"
        // There are two [Bind] occurrences; both should reference the real property names.
        int bindOccurrences = CountOccurrences(result, "[global::Microsoft.AspNetCore.Mvc.BindAttribute(\"BlogId,Url\")]");
        Assert.Equal(2, bindOccurrences);
    }

    [Fact]
    public void Net9_Edit_ParameterName_UsesModelNameLowerCase()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet9Template(model);

        // Act
        string result = template.TransformText();

        // Assert – Edit POST parameter must be named 'blog', not 'movie'
        Assert.DoesNotContain("] global::Models.Blog movie)", result);
        Assert.Contains("] global::Models.Blog blog)", result);
    }

    [Fact]
    public void Net9_DoesNotContainHardcodedMovieProperties()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet9Template(model);

        // Act
        string result = template.TransformText();

        // Assert
        Assert.DoesNotContain("Title,ReleaseDate,Genre,Price", result);
        Assert.DoesNotContain("Id,Title,ReleaseDate,Genre,Price", result);
        Assert.DoesNotContain(" movie)", result);
    }

    [Fact]
    public void Net9_WhenEntitySetVariableNameEmpty_FallsBackToModelName()
    {
        EfControllerModel model = CreateBlogEfControllerModel();
        model.DbContextInfo.EntitySetVariableName = string.Empty;
        var template = CreateNet9Template(model);

        string result = template.TransformText();

        Assert.Contains("_context.Blog.ToListAsync()", result);
        Assert.DoesNotContain("_context..ToListAsync()", result);
    }

    [Fact]
    public void Net9_WhenEntitySetVariableNameWhitespace_FallsBackToModelName()
    {
        EfControllerModel model = CreateBlogEfControllerModel();
        model.DbContextInfo.EntitySetVariableName = "   ";
        var template = CreateNet9Template(model);

        string result = template.TransformText();

        Assert.Contains("_context.Blog.ToListAsync()", result);
        Assert.DoesNotContain("_context.   .ToListAsync()", result);
    }

    [Fact]
    public void Net9_Create_BindAttribute_UsesProductProperties()
    {
        // Arrange – Product model: ProductId (PK), Name, Price
        EfControllerModel model = CreateProductEfControllerModel();
        var template = CreateNet9Template(model);

        // Act
        string result = template.TransformText();

        // Assert
        Assert.Contains("[global::Microsoft.AspNetCore.Mvc.BindAttribute(\"ProductId,Name,Price\")]", result);
        Assert.Contains("] global::Models.Product product)", result);
    }

    #endregion

    #region Net10 — [Bind] uses actual model properties

    [Fact]
    public void Net10_Create_BindAttribute_ContainsActualModelProperties()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet10Template(model);

        // Act
        string result = template.TransformText();

        // Assert
        Assert.Contains("[global::Microsoft.AspNetCore.Mvc.BindAttribute(\"BlogId,Url\")]", result);
    }

    [Fact]
    public void Net10_Create_ParameterName_UsesModelNameLowerCase()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet10Template(model);

        // Act
        string result = template.TransformText();

        // Assert
        Assert.Contains("] global::Models.Blog blog)", result);
        Assert.DoesNotContain("] global::Models.Blog movie)", result);
    }

    [Fact]
    public void Net10_WhenModelAndDbContextShareNamespace_EmitsSingleUsing()
    {
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet10Template(model);

        string result = template.TransformText();

        Assert.Equal(1, CountOccurrences(result, "using Models;"));
    }

    [Fact]
    public void Net10_Edit_BindAttribute_ContainsActualModelProperties()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet10Template(model);

        // Act
        string result = template.TransformText();

        // Assert
        int bindOccurrences = CountOccurrences(result, "[global::Microsoft.AspNetCore.Mvc.BindAttribute(\"BlogId,Url\")]");
        Assert.Equal(2, bindOccurrences);
    }

    [Fact]
    public void Net10_DoesNotContainHardcodedMovieProperties()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet10Template(model);

        // Act
        string result = template.TransformText();

        // Assert
        Assert.DoesNotContain("Title,ReleaseDate,Genre,Price", result);
        Assert.DoesNotContain("Id,Title,ReleaseDate,Genre,Price", result);
        Assert.DoesNotContain(" movie)", result);
    }

    [Fact]
    public void Net10_WhenEntitySetVariableNameEmpty_FallsBackToModelName()
    {
        EfControllerModel model = CreateBlogEfControllerModel();
        model.DbContextInfo.EntitySetVariableName = string.Empty;
        var template = CreateNet10Template(model);

        string result = template.TransformText();

        Assert.Contains("_context.Blog.ToListAsync()", result);
        Assert.DoesNotContain("_context..ToListAsync()", result);
    }

    [Fact]
    public void Net10_WhenEntitySetVariableNameWhitespace_FallsBackToModelName()
    {
        EfControllerModel model = CreateBlogEfControllerModel();
        model.DbContextInfo.EntitySetVariableName = "   ";
        var template = CreateNet10Template(model);

        string result = template.TransformText();

        Assert.Contains("_context.Blog.ToListAsync()", result);
        Assert.DoesNotContain("_context.   .ToListAsync()", result);
    }

    #endregion

    #region Net11 — [Bind] uses actual model properties

    [Fact]
    public void Net11_Create_BindAttribute_ContainsActualModelProperties()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet11Template(model);

        // Act
        string result = template.TransformText();

        // Assert
        Assert.Contains("[global::Microsoft.AspNetCore.Mvc.BindAttribute(\"BlogId,Url\")]", result);
    }

    [Fact]
    public void Net11_Create_ParameterName_UsesModelNameLowerCase()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet11Template(model);

        // Act
        string result = template.TransformText();

        // Assert
        Assert.Contains("] global::Models.Blog blog)", result);
        Assert.DoesNotContain("] global::Models.Blog movie)", result);
    }

    [Fact]
    public void Net11_WhenModelAndDbContextShareNamespace_EmitsSingleUsing()
    {
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet11Template(model);

        string result = template.TransformText();

        Assert.Equal(1, CountOccurrences(result, "using Models;"));
    }

    [Fact]
    public void Net11_Edit_BindAttribute_ContainsActualModelProperties()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet11Template(model);

        // Act
        string result = template.TransformText();

        // Assert
        int bindOccurrences = CountOccurrences(result, "[global::Microsoft.AspNetCore.Mvc.BindAttribute(\"BlogId,Url\")]");
        Assert.Equal(2, bindOccurrences);
    }

    [Fact]
    public void Net11_DoesNotContainHardcodedMovieProperties()
    {
        // Arrange
        EfControllerModel model = CreateBlogEfControllerModel();
        var template = CreateNet11Template(model);

        // Act
        string result = template.TransformText();

        // Assert
        Assert.DoesNotContain("Title,ReleaseDate,Genre,Price", result);
        Assert.DoesNotContain("Id,Title,ReleaseDate,Genre,Price", result);
        Assert.DoesNotContain(" movie)", result);
    }

    [Fact]
    public void Net11_WhenEntitySetVariableNameEmpty_FallsBackToModelName()
    {
        EfControllerModel model = CreateBlogEfControllerModel();
        model.DbContextInfo.EntitySetVariableName = string.Empty;
        var template = CreateNet11Template(model);

        string result = template.TransformText();

        Assert.Contains("_context.Blog.ToListAsync()", result);
        Assert.DoesNotContain("_context..ToListAsync()", result);
    }

    [Fact]
    public void Net11_WhenEntitySetVariableNameWhitespace_FallsBackToModelName()
    {
        EfControllerModel model = CreateBlogEfControllerModel();
        model.DbContextInfo.EntitySetVariableName = "   ";
        var template = CreateNet11Template(model);

        string result = template.TransformText();

        Assert.Contains("_context.Blog.ToListAsync()", result);
        Assert.DoesNotContain("_context.   .ToListAsync()", result);
    }

    #endregion

    #region Razor Pages — single namespace import regression

    [Fact]
    public void Net9_RazorCreateModel_WhenModelAndDbContextShareNamespace_EmitsSingleUsing()
    {
        RazorPageModel model = CreateBlogRazorPageModel();
        var template = CreateNet9RazorTemplate(model);

        string result = template.TransformText();

        Assert.Equal(1, CountOccurrences(result, "using Models;"));
    }

    [Fact]
    public void Net10_RazorCreateModel_WhenModelAndDbContextShareNamespace_EmitsSingleUsing()
    {
        RazorPageModel model = CreateBlogRazorPageModel();
        var template = CreateNet10RazorTemplate(model);

        string result = template.TransformText();

        Assert.Equal(1, CountOccurrences(result, "using Models;"));
    }

    [Fact]
    public void Net11_RazorCreateModel_WhenModelAndDbContextShareNamespace_EmitsSingleUsing()
    {
        RazorPageModel model = CreateBlogRazorPageModel();
        var template = CreateNet11RazorTemplate(model);

        string result = template.TransformText();

        Assert.Equal(1, CountOccurrences(result, "using Models;"));
    }

    #endregion

    #region Helpers

    private static EfControllerModel CreateBlogEfControllerModel(ModelInfo? modelInfo = null)
    {
        List<IPropertySymbol> properties = GetPropertiesFromCode(@"
namespace Models
{
    public class Blog
    {
        public int BlogId { get; set; }
        public string? Url { get; set; }
    }
}", "Blog");

        return new EfControllerModel
        {
            ControllerType = "MVC",
            ControllerName = "BlogsController",
            ControllerOutputPath = Path.Combine("Controllers", "BlogsController.cs"),
            DbContextInfo = new DbContextInfo
            {
                DbContextClassName = "BloggingContext",
                DbContextNamespace = "Models",
                EfScenario = true,
                EntitySetVariableName = "Blogs"
            },
            ModelInfo = modelInfo ?? new ModelInfo
            {
                ModelTypeName = "Blog",
                ModelNamespace = "Models",
                ModelFullName = "Models.Blog",
                PrimaryKeyName = "BlogId",
                PrimaryKeyTypeName = "int",
                PrimaryKeyShortTypeName = "int",
                ModelProperties = properties
            },
            ProjectInfo = new AspNetProjectInfo(null)
        };
    }

    private static EfControllerModel CreateProductEfControllerModel()
    {
        List<IPropertySymbol> properties = GetPropertiesFromCode(@"
namespace Models
{
    public class Product
    {
        public int ProductId { get; set; }
        public string Name { get; set; }
        public decimal Price { get; set; }
    }
}", "Product");

        return new EfControllerModel
        {
            ControllerType = "MVC",
            ControllerName = "ProductsController",
            ControllerOutputPath = Path.Combine("Controllers", "ProductsController.cs"),
            DbContextInfo = new DbContextInfo
            {
                DbContextClassName = "AppDbContext",
                DbContextNamespace = "Models",
                EfScenario = true,
                EntitySetVariableName = "Products"
            },
            ModelInfo = new ModelInfo
            {
                ModelTypeName = "Product",
                ModelNamespace = "Models",
                ModelFullName = "Models.Product",
                PrimaryKeyName = "ProductId",
                PrimaryKeyTypeName = "int",
                PrimaryKeyShortTypeName = "int",
                ModelProperties = properties
            },
            ProjectInfo = new AspNetProjectInfo(Path.Combine("test", "TestProject.csproj"))
        };
    }

    private static RazorPageModel CreateBlogRazorPageModel()
    {
        List<IPropertySymbol> properties = GetPropertiesFromCode(@"
namespace Models
{
    public class Blog
    {
        public int BlogId { get; set; }
        public string? Url { get; set; }
    }
}", "Blog");

        return new RazorPageModel
        {
            PageType = "Create",
            DbContextInfo = new DbContextInfo
            {
                DbContextClassName = "BloggingContext",
                DbContextNamespace = "Models",
                EfScenario = true,
                EntitySetVariableName = "Blogs"
            },
            ModelInfo = new ModelInfo
            {
                ModelTypeName = "Blog",
                ModelNamespace = "Models",
                ModelFullName = "Models.Blog",
                PrimaryKeyName = "BlogId",
                PrimaryKeyTypeName = "int",
                PrimaryKeyShortTypeName = "int",
                ModelProperties = properties
            },
            RazorPageNamespace = "Pages.Blogs",
            ProjectInfo = new AspNetProjectInfo(null)
        };
    }

    private static List<IPropertySymbol> GetPropertiesFromCode(string source, string typeName)
    {
        SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(source);
        MetadataReference[] references =
        [
            MetadataReference.CreateFromFile(typeof(object).Assembly.Location),
        ];
        CSharpCompilation compilation = CSharpCompilation.Create(
            "TestAssembly",
            [syntaxTree],
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        INamedTypeSymbol? symbol = compilation.GetTypeByMetadataName($"Models.{typeName}")
            ?? compilation.GetSymbolsWithName(typeName, SymbolFilter.Type).OfType<INamedTypeSymbol>().FirstOrDefault()
            ?? throw new System.Exception($"Type '{typeName}' not found in compilation");

        return symbol.GetMembers().OfType<IPropertySymbol>().ToList();
    }

    private static Net9MvcEfController CreateNet9Template(EfControllerModel model)
    {
        var template = new Net9MvcEfController();
        template.Session = new Dictionary<string, object> { { "Model", model } };
        template.Initialize();
        return template;
    }

    private static Net10MvcEfController CreateNet10Template(EfControllerModel model)
    {
        var template = new Net10MvcEfController();
        template.Session = new Dictionary<string, object> { { "Model", model } };
        template.Initialize();
        return template;
    }

    private static Net11MvcEfController CreateNet11Template(EfControllerModel model)
    {
        var template = new Net11MvcEfController();
        template.Session = new Dictionary<string, object> { { "Model", model } };
        template.Initialize();
        return template;
    }

    private static Net9RazorCreateModel CreateNet9RazorTemplate(RazorPageModel model)
    {
        var template = new Net9RazorCreateModel();
        template.Session = new Dictionary<string, object> { { "Model", model } };
        template.Initialize();
        return template;
    }

    private static Net10RazorCreateModel CreateNet10RazorTemplate(RazorPageModel model)
    {
        var template = new Net10RazorCreateModel();
        template.Session = new Dictionary<string, object> { { "Model", model } };
        template.Initialize();
        return template;
    }

    private static Net11RazorCreateModel CreateNet11RazorTemplate(RazorPageModel model)
    {
        var template = new Net11RazorCreateModel();
        template.Session = new Dictionary<string, object> { { "Model", model } };
        template.Initialize();
        return template;
    }

    private static int CountOccurrences(string source, string value)
    {
        int count = 0;
        int index = 0;
        while ((index = source.IndexOf(value, index, System.StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }
        return count;
    }

    #endregion
}
