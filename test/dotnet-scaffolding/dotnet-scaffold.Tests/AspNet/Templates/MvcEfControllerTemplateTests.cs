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
using Net9CreateView = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net9.Views.Create;
using Net10CreateView = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net10.Views.Create;
using Net11CreateView = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net11.Views.Create;
using Net9EditView = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net9.Views.Edit;
using Net10EditView = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net10.Views.Edit;
using Net11EditView = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net11.Views.Edit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Templates;

/// <summary>
/// Tests for the MvcEfController template to verify that the [Bind] attribute and
/// action parameter names are generated from the actual model properties, not
/// hardcoded values (regression for "movie" bug).
/// </summary>
public class MvcEfControllerTemplateTests
{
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

    #region Foreign keys — SelectList and <select> parity with legacy scaffolder

    [Theory]
    [InlineData("net9")]
    [InlineData("net10")]
    [InlineData("net11")]
    public void ModelWithForeignKey_RendersSelectListAndSkipsNavigation(string targetFramework)
    {
        ModelInfo modelInfo = CreateCountryCityModelInfo("City");

        var (controller, createView, editView) = TransformCountryCityTemplates(targetFramework, modelInfo);

        Assert.Contains("using global::Microsoft.AspNetCore.Mvc.Rendering;", controller);
        Assert.Equal(1, CountOccurrences(controller, "ViewData[\"CountryId\"] = new global::Microsoft.AspNetCore.Mvc.Rendering.SelectList(_context.Countries, \"Id\", \"Name\");"));
        Assert.Equal(3, CountOccurrences(controller, "ViewData[\"CountryId\"] = new global::Microsoft.AspNetCore.Mvc.Rendering.SelectList(_context.Countries, \"Id\", \"Name\", city.CountryId);"));
        foreach (string view in new[] { createView, editView })
        {
            Assert.Contains("<label asp-for=\"CountryId\" class=\"control-label\"></label>", view);
            Assert.Contains("<select asp-for=\"CountryId\" class=\"form-control\" asp-items=\"ViewBag.CountryId\"></select>", view);
            Assert.Contains("<span asp-validation-for=\"CountryId\" class=\"text-danger\"></span>", view);
            Assert.DoesNotContain("<input asp-for=\"CountryId\"", view);
            Assert.DoesNotContain("asp-for=\"Country\"", view);
        }
    }

    [Theory]
    [InlineData("net9")]
    [InlineData("net10")]
    [InlineData("net11")]
    public void ModelWithoutForeignKey_RendersNoSelectList(string targetFramework)
    {
        // Country has a collection navigation but no foreign key; output must stay as before.
        ModelInfo modelInfo = CreateCountryCityModelInfo("Country");

        var (controller, createView, editView) = TransformCountryCityTemplates(targetFramework, modelInfo);

        Assert.Empty(modelInfo.ForeignKeyNavigations);
        Assert.DoesNotContain("SelectList", controller);
        Assert.DoesNotContain("Microsoft.AspNetCore.Mvc.Rendering", controller);
        Assert.StartsWith(
            "\r\n\r\nusing global::Microsoft.EntityFrameworkCore;\r\nusing Models;\r\n\r\npublic class CountrysController : global::Microsoft.AspNetCore.Mvc.Controller\r\n",
            controller,
            System.StringComparison.Ordinal);
        foreach (string view in new[] { createView, editView })
        {
            Assert.DoesNotContain("<select", view);
            Assert.Contains("<input asp-for=\"Name\" class=\"form-control\" />", view);
            Assert.Contains("<input asp-for=\"Cities\" class=\"form-control\" />", view);
        }
    }

    [Fact]
    public void NotMappedNavigation_IsNotTreatedAsForeignKey()
    {
        ModelInfo modelInfo = CreateCountryCityModelInfo("City", "[System.ComponentModel.DataAnnotations.Schema.NotMapped]");

        var (controller, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Empty(modelInfo.ForeignKeyNavigations);
        Assert.DoesNotContain("SelectList", controller);
        Assert.DoesNotContain("<select", createView);
        Assert.DoesNotContain("<select", editView);
    }

    [Fact]
    public void NullableForeignKey_RendersEmptyOption()
    {
        ModelInfo modelInfo = CreateCountryCityModelInfo("City", countryIdDeclaration: "public int? CountryId { get; set; }");

        var (_, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.True(Assert.Single(modelInfo.ForeignKeyNavigations).IsNullable);
        foreach (string view in new[] { createView, editView })
        {
            Assert.Contains("<select asp-for=\"CountryId\" class=\"form-control\" asp-items=\"ViewBag.CountryId\">\r\n                    <option value=\"\">-- select --</option>\r\n                </select>", view);
        }
    }

    [Fact]
    public void NotMappedForeignKeyProperty_IsNotTreatedAsForeignKey()
    {
        ModelInfo modelInfo = CreateCountryCityModelInfo("City", countryIdDeclaration: "[System.ComponentModel.DataAnnotations.Schema.NotMapped] public int CountryId { get; set; }");

        Assert.Empty(modelInfo.ForeignKeyNavigations);
    }

    [Fact]
    public void SingleKeyAttribute_DeclaredAfterId_IsUsedAsPrincipalKey()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(@"
namespace Models
{
    public class Country
    {
        public int Id { get; set; }
        public string Name { get; set; } = """";
        [System.ComponentModel.DataAnnotations.Key]
        public int Code { get; set; }
    }

    public class City
    {
        public int Id { get; set; }
        public int CountryCode { get; set; }
        public Country? Country { get; set; }
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;
    }
}", "City");

        var (controller, _, _) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Equal("CountryCode", Assert.Single(modelInfo.ForeignKeyNavigations).ForeignKeyPropertyName);
        Assert.Contains("ViewData[\"CountryCode\"] = new global::Microsoft.AspNetCore.Mvc.Rendering.SelectList(_context.Countries, \"Code\", \"Name\");", controller);
    }

    [Fact]
    public void HasPrincipalKeyInOnModelCreating_RendersNoSelectList()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(@"
namespace Models
{
    public class Country
    {
        public int Id { get; set; }
        public int Code { get; set; }
        public string Name { get; set; } = """";
        public ICollection<City> Cities { get; set; } = new List<City>();
    }

    public class City
    {
        public int Id { get; set; }
        public int CountryId { get; set; }
        public Country? Country { get; set; }
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;

        protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<City>().HasOne(c => c.Country).WithMany(c => c.Cities).HasForeignKey(c => c.CountryId).HasPrincipalKey(c => c.Code);
        }
    }
}", "City");

        var (controller, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Empty(modelInfo.ForeignKeyNavigations);
        Assert.DoesNotContain("SelectList", controller);
        Assert.DoesNotContain("<select", createView);
        Assert.DoesNotContain("<select", editView);
    }

    [Fact]
    public void NestedPrincipalWithoutDbSet_UsesFullyQualifiedSetFallback()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(@"
namespace Models
{
    public class Outer
    {
        public class Country
        {
            public int Id { get; set; }
            public string Name { get; set; } = """";
        }
    }

    public class City
    {
        public int Id { get; set; }
        public int CountryId { get; set; }
        public Outer.Country? Country { get; set; }
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<City> Cities { get; set; } = null!;
    }
}", "City");

        var (controller, _, _) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Equal("Set<global::Models.Outer.Country>()", Assert.Single(modelInfo.ForeignKeyNavigations).EntitySetName);
        Assert.Contains("ViewData[\"CountryId\"] = new global::Microsoft.AspNetCore.Mvc.Rendering.SelectList(_context.Set<global::Models.Outer.Country>(), \"Id\", \"Name\");", controller);
    }

    [Fact]
    public void PrincipalDeclaringTypeIdBeforeId_UsesIdAsPrincipalKey()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(@"
namespace Models
{
    public class Country
    {
        public int CountryId { get; set; }
        public int Id { get; set; }
        public string Name { get; set; } = """";
    }

    public class City
    {
        public int Id { get; set; }
        public int CountryId { get; set; }
        public Country? Country { get; set; }
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;
    }
}", "City");

        var (controller, _, _) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Equal("Id", Assert.Single(modelInfo.ForeignKeyNavigations).PrincipalPrimaryKeyName);
        Assert.Contains("ViewData[\"CountryId\"] = new global::Microsoft.AspNetCore.Mvc.Rendering.SelectList(_context.Countries, \"Id\", \"Name\");", controller);
    }

    [Fact]
    public void HasForeignKeyOnDifferentProperty_RendersNoSelectList()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(@"
namespace Models
{
    public class Nation
    {
        public int Id { get; set; }
        public string Name { get; set; } = """";
    }

    public class City
    {
        public int Id { get; set; }
        public int NationId { get; set; }
        public int ActualNationId { get; set; }
        public Nation? Nation { get; set; }
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<Nation> Nations { get; set; } = null!;

        protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<City>().HasOne(c => c.Nation).WithMany().HasForeignKey(c => c.ActualNationId);
        }
    }
}", "City");

        var (controller, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Empty(modelInfo.ForeignKeyNavigations);
        Assert.DoesNotContain("SelectList", controller);
        Assert.DoesNotContain("<select", createView);
        Assert.DoesNotContain("<select", editView);
    }

    [Fact]
    public void PrivateDbSet_UsesFullyQualifiedSetFallback()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(@"
namespace Models
{
    public class Country
    {
        public int Id { get; set; }
        public string Name { get; set; } = """";
    }

    public class City
    {
        public int Id { get; set; }
        public int CountryId { get; set; }
        public Country? Country { get; set; }
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        private Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;
    }
}", "City");

        var (controller, _, _) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Equal("Set<global::Models.Country>()", Assert.Single(modelInfo.ForeignKeyNavigations).EntitySetName);
        Assert.Contains("new global::Microsoft.AspNetCore.Mvc.Rendering.SelectList(_context.Set<global::Models.Country>(), \"Id\", \"Name\");", controller);
        Assert.DoesNotContain("_context.Countries", controller);
    }

    [Fact]
    public void RequiredNullableForeignKey_RendersNoEmptyOption()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(@"
namespace System.ComponentModel.DataAnnotations
{
    public class RequiredAttribute : System.Attribute { }
}
namespace Models
{
    public class Country
    {
        public int Id { get; set; }
        public string Name { get; set; } = """";
    }

    public class City
    {
        public int Id { get; set; }
        [System.ComponentModel.DataAnnotations.Required]
        public int? CountryId { get; set; }
        public Country? Country { get; set; }
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;
    }
}", "City");

        var (_, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.False(Assert.Single(modelInfo.ForeignKeyNavigations).IsNullable);
        foreach (string view in new[] { createView, editView })
        {
            Assert.Contains("<select asp-for=\"CountryId\" class=\"form-control\" asp-items=\"ViewBag.CountryId\"></select>", view);
            Assert.DoesNotContain("<option value=\"\">", view);
        }
    }

    [Fact]
    public void HasForeignKeyInsideEntityLambda_RendersNoSelectList()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(NationCitySource(@"
    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<City>(e => { e.HasOne(c => c.Nation).WithMany().HasForeignKey(c => c.ActualNationId); });
        }
    }"), "City");

        Assert.Empty(modelInfo.ForeignKeyNavigations);
    }

    [Fact]
    public void HasForeignKeyInEntityTypeConfiguration_RendersNoSelectList()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(NationCitySource(@"
    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new CityConfig());
    }

    public class CityConfig : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<City>
    {
        public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<City> builder)
        {
            builder.HasOne(c => c.Nation).WithMany().HasForeignKey(c => c.ActualNationId);
        }
    }"), "City");

        Assert.Empty(modelInfo.ForeignKeyNavigations);
    }

    [Fact]
    public void IgnoredForeignKeyProperty_RendersNoSelectList()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(@"
namespace Models
{
    public class Country
    {
        public int Id { get; set; }
        public string Name { get; set; } = """";
    }

    public class City
    {
        public int Id { get; set; }
        public int CountryId { get; set; }
        public Country? Country { get; set; }
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)
        {
            modelBuilder.Entity<City>().Ignore(c => c.CountryId);
        }
    }
}", "City");

        Assert.Empty(modelInfo.ForeignKeyNavigations);
    }

    [Fact]
    public void NullableForeignKeyWithNonNullableNavigation_RendersNoEmptyOption()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(@"
namespace Models
{
    public class Country
    {
        public int Id { get; set; }
        public string Name { get; set; } = """";
    }

    public class City
    {
        public int Id { get; set; }
        public int? CountryId { get; set; }
        public Country Country { get; set; } = null!;
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;
    }
}", "City");

        var (_, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.False(Assert.Single(modelInfo.ForeignKeyNavigations).IsNullable);
        foreach (string view in new[] { createView, editView })
        {
            Assert.Contains("<select asp-for=\"CountryId\" class=\"form-control\" asp-items=\"ViewBag.CountryId\"></select>", view);
            Assert.DoesNotContain("<option value=\"\">", view);
        }
    }

    [Fact]
    public void FluentPrincipalKey_OverridesConventionKey()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCityConfigurationSource(
            "modelBuilder.Entity<Country>().HasKey(c => c.Code);",
            "public int CountryCode { get; set; }"), "City");

        var (controller, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Equal("Code", Assert.Single(modelInfo.ForeignKeyNavigations).PrincipalPrimaryKeyName);
        Assert.Contains("new global::Microsoft.AspNetCore.Mvc.Rendering.SelectList(_context.Countries, \"Code\", \"Name\");", controller);
        foreach (string view in new[] { createView, editView })
        {
            Assert.Contains("<select asp-for=\"CountryCode\"", view);
        }
    }

    [Fact]
    public void CompositeFluentPrincipalKey_RendersNoSelectList()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCityConfigurationSource(
            "modelBuilder.Entity<Country>().HasKey(c => new { c.Id, c.Code });",
            "public int CountryId { get; set; }"), "City");

        var (controller, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Empty(modelInfo.ForeignKeyNavigations);
        Assert.DoesNotContain("SelectList", controller);
        Assert.DoesNotContain("<select", createView);
        Assert.DoesNotContain("<select", editView);
    }

    [Fact]
    public void FluentForeignKeyForCountry_KeepsBothNavigationDropdowns()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCityConfigurationSource(
            "modelBuilder.Entity<City>().HasOne(c => c.Country).WithMany().HasForeignKey(c => c.CountryId);",
            "public int CountryId { get; set; } public int? RegionId { get; set; } public Country? Region { get; set; }"), "City");

        var (controller, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Equal(2, modelInfo.ForeignKeyNavigations.Count);
        foreach (string foreignKey in new[] { "CountryId", "RegionId" })
        {
            Assert.Contains($"ViewData[\"{foreignKey}\"] = new global::Microsoft.AspNetCore.Mvc.Rendering.SelectList(_context.Countries, \"Id\", \"Name\");", controller);
            foreach (string view in new[] { createView, editView })
            {
                Assert.Contains($"<select asp-for=\"{foreignKey}\"", view);
            }
        }
    }

    [Fact]
    public void ConflictingFluentForeignKeyForRegion_KeepsCountryDropdown()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCityConfigurationSource(
            "modelBuilder.Entity<City>().HasOne(c => c.Region).WithMany().HasForeignKey(c => c.OtherRegionId);",
            "public int CountryId { get; set; } public int? RegionId { get; set; } public Country? Region { get; set; } public int OtherRegionId { get; set; }"), "City");

        var (controller, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Equal("CountryId", Assert.Single(modelInfo.ForeignKeyNavigations).ForeignKeyPropertyName);
        Assert.Contains("ViewData[\"CountryId\"] = new global::Microsoft.AspNetCore.Mvc.Rendering.SelectList(_context.Countries, \"Id\", \"Name\");", controller);
        Assert.DoesNotContain("ViewData[\"RegionId\"]", controller);
        foreach (string view in new[] { createView, editView })
        {
            Assert.Contains("<select asp-for=\"CountryId\"", view);
            Assert.DoesNotContain("<select asp-for=\"RegionId\"", view);
        }
    }

    [Fact]
    public void FluentKeyOnLocalBuilder_RendersNoSelectList()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCityConfigurationSource(
            "var e = modelBuilder.Entity<Country>(); e.HasKey(c => c.Code);",
            "public int CountryId { get; set; }"), "City");

        var (controller, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Empty(modelInfo.ForeignKeyNavigations);
        Assert.DoesNotContain("SelectList", controller);
        Assert.DoesNotContain("<select", createView);
        Assert.DoesNotContain("<select", editView);
    }

    [Fact]
    public void FluentForeignKeyOnLocalBuilder_SkipsRegionDropdown()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCityConfigurationSource(
            "var r = modelBuilder.Entity<City>().HasOne(c => c.Region).WithMany(); r.HasForeignKey(c => c.OtherRegionId);",
            "public int CountryId { get; set; } public int? RegionId { get; set; } public Country? Region { get; set; } public int OtherRegionId { get; set; }"), "City");

        var (controller, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.DoesNotContain(modelInfo.ForeignKeyNavigations, navigation => navigation.ForeignKeyPropertyName == "RegionId");
        Assert.DoesNotContain("ViewData[\"RegionId\"]", controller);
        Assert.DoesNotContain("<select asp-for=\"RegionId\"", createView);
        Assert.DoesNotContain("<select asp-for=\"RegionId\"", editView);
    }

    [Fact]
    public void PrincipalSideOneToOneWithConflictingForeignKey_SkipsCountryDropdown()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCityConfigurationSource(
            "modelBuilder.Entity<Country>().HasOne(c => c.Capital).WithOne(x => x.Country).HasForeignKey<City>(x => x.OtherId);",
            "public int CountryId { get; set; } public int OtherId { get; set; }",
            "public City? Capital { get; set; }"), "City");

        var (controller, createView, editView) = TransformCountryCityTemplates("net11", modelInfo);

        Assert.Empty(modelInfo.ForeignKeyNavigations);
        Assert.DoesNotContain("SelectList", controller);
        Assert.DoesNotContain("<select", createView);
        Assert.DoesNotContain("<select", editView);
    }

    private const string CountryForeignKeyMembers = "public int CountryId { get; set; } public int CountryCode { get; set; } public Country? Country { get; set; }";
    private const string BaseHasKeyCode = "modelBuilder.Entity<Country>().HasKey(c => c.Code);";
    private const string BaseHasPrincipalKeyCode = "modelBuilder.Entity<City>().HasOne(c => c.Country).WithMany().HasPrincipalKey(c => c.Code);";
    private const string OverrideCallingBase = "protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder) { base.OnModelCreating(modelBuilder); }";
    private const string OverrideSkippingBase = "protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder) { }";
    private const string OverrideCallingBaseConditionally = "public bool UseBase { get; set; } protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder) { if (UseBase) { base.OnModelCreating(modelBuilder); } }";

    [Theory]
    [InlineData(BaseHasKeyCode, "", "Code")]
    [InlineData(BaseHasKeyCode, OverrideCallingBase, "Code")]
    [InlineData(BaseHasKeyCode, OverrideSkippingBase, "Id")]
    [InlineData(BaseHasKeyCode, OverrideCallingBaseConditionally, null)]
    [InlineData(BaseHasKeyCode, "public bool UseBase { get; set; } protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder) { if (!UseBase) return; base.OnModelCreating(modelBuilder); }", null)]
    [InlineData(BaseHasPrincipalKeyCode, "", null)]
    [InlineData(BaseHasPrincipalKeyCode, OverrideCallingBase, null)]
    [InlineData(BaseHasPrincipalKeyCode, OverrideSkippingBase, "Id")]
    public void InheritedDbContextConfiguration_IsAppliedOnlyWhenReachable(string baseConfiguration, string derivedMembers, string? expectedPrincipalKey)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCitySource(CountryForeignKeyMembers, @"
    public class BaseDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)
        {
            " + baseConfiguration + @"
        }
    }

    public class AppDbContext : BaseDbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;
        " + derivedMembers + @"
    }"), "City");

        AssertCountryNavigation(modelInfo, expectedPrincipalKey);
    }

    [Theory]
    [InlineData("", "Id")]
    [InlineData("modelBuilder.ApplyConfiguration(new CountryConfig());", "Code")]
    [InlineData("modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly);", null)]
    [InlineData("modelBuilder.ApplyConfigurationsFromAssembly(typeof(AppDbContext).Assembly, t => t != typeof(CountryConfig));", null)]
    [InlineData("if (UseConfig) { modelBuilder.ApplyConfiguration(new CountryConfig()); }", null)]
    [InlineData("if (!UseConfig) return; modelBuilder.ApplyConfiguration(new CountryConfig());", null)]
    [InlineData("ConfigureModel(modelBuilder);", null)]
    public void EntityTypeConfiguration_IsUsedOnlyWhenAppliedToSelectedContext(string onModelCreatingBody, string? expectedPrincipalKey)
    {
        // CountryConfig is always applied by OtherDbContext; only AppDbContext's own application may change the key.
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCitySource(CountryForeignKeyMembers, CountryConfigSource + @"
    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public bool UseConfig { get; set; }
        public Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;

        protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)
        {
            " + onModelCreatingBody + @"
        }

        private static void ConfigureModel(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new CountryConfig());
    }

    public class OtherDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder) => modelBuilder.ApplyConfiguration(new CountryConfig());
    }"), "City");

        AssertCountryNavigation(modelInfo, expectedPrincipalKey);
    }

    [Fact]
    public void EntityTypeConfigurationAttribute_IsNotTraced_RendersNoSelectList()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCitySource(
            CountryForeignKeyMembers,
            CountryConfigSource + SimpleAppDbContextSource,
            "[Microsoft.EntityFrameworkCore.EntityTypeConfiguration(typeof(CountryConfig))]"), "City");

        AssertCountryNavigation(modelInfo, null);
    }

    [Theory]
    [InlineData("public int CountryId { get; set; } public Country? Country { get; set; }", true)]
    [InlineData("public int CountryId { get; set; } public Country? Country { get; private set; }", true)]
    [InlineData("public int CountryId { get; set; } public Country? Country { get; init; }", true)]
    [InlineData("public int CountryId { get; set; } public Country? Country { get; }", false)]
    [InlineData("public int CountryId { get; set; } public Country? Country { private get; set; }", false)]
    [InlineData("public int CountryId { get; } public Country? Country { get; set; }", false)]
    [InlineData("public int CountryId { get; private set; } public Country? Country { get; set; }", false)]
    public void NavigationAndForeignKeyAccessors_ControlDropdown(string cityMembers, bool expectDropdown)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCitySource(cityMembers, SimpleAppDbContextSource), "City");

        AssertCountryNavigation(modelInfo, expectDropdown ? "Id" : null);
    }

    [Theory]
    [InlineData("public Country? Region { get; set; } [System.ComponentModel.DataAnnotations.Schema.ForeignKey(nameof(Country))] public int CountryId { get; set; } public Country? Country { get; set; }", "Country", "CountryId")]
    [InlineData("[System.ComponentModel.DataAnnotations.Schema.ForeignKey(\"CountryId\")] public Country? Region { get; set; } public Country? Country { get; set; } public int CountryId { get; set; }", "Region", "CountryId")]
    [InlineData("[System.ComponentModel.DataAnnotations.Schema.ForeignKey(\"CountryId\")] public Country? Region { get; set; } [System.ComponentModel.DataAnnotations.Schema.ForeignKey(\"CountryId\")] public Country? Country { get; set; } public int CountryId { get; set; }", null, null)]
    [InlineData("[System.ComponentModel.DataAnnotations.Schema.ForeignKey(\"CountryId,CountryCode\")] public Country? Country { get; set; } public int CountryId { get; set; } public int CountryCode { get; set; }", null, null)]
    public void ExplicitForeignKeyAttributes_AreReservedBeforeConventions(string cityMembers, string? expectedNavigation, string? expectedForeignKey)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCitySource(cityMembers, SimpleAppDbContextSource), "City");

        if (expectedNavigation is null)
        {
            Assert.Empty(modelInfo.ForeignKeyNavigations);
            return;
        }

        var navigation = Assert.Single(modelInfo.ForeignKeyNavigations);
        Assert.Equal(expectedNavigation, navigation.NavigationPropertyName);
        Assert.Equal(expectedForeignKey, navigation.ForeignKeyPropertyName);
    }

    [Theory]
    [InlineData("modelBuilder.Ignore<Country>();", false)]
    [InlineData("modelBuilder.Ignore(typeof(Country));", false)]
    [InlineData("modelBuilder.Ignore(\"Models.Country\");", false)]
    [InlineData("modelBuilder.Ignore(\"Country\");", false)]
    [InlineData("modelBuilder.Ignore(\"Other.Country\");", true)]
    [InlineData("modelBuilder.Ignore<global::Other.Country>();", true)]
    [InlineData("modelBuilder.Ignore<global::Other.CountryId>();", true)]
    [InlineData("modelBuilder.Entity<global::Other.Country>().Ignore(\"CountryId\");", true)]
    public void ModelBuilderIgnore_UsesEntityIdentity(string configuration, bool expectDropdown)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(
            CountryCityConfigurationSource(configuration, "public int CountryId { get; set; }") + OtherTypesSource, "City");

        AssertCountryNavigation(modelInfo, expectDropdown ? "Id" : null);
    }

    [Theory]
    [InlineData("modelBuilder.Entity<City>().HasOne(c => c.Country).WithOne(x => x.Capital).HasForeignKey<City>(x => x.CountryId);", true)]
    [InlineData("modelBuilder.Entity<City>().HasOne(c => c.Country).WithOne(x => x.Capital).HasForeignKey<Country>(x => x.CountryId);", false)]
    [InlineData("modelBuilder.Entity<Country>().HasOne(c => c.Capital).WithOne(x => x.Country).HasForeignKey<City>(x => x.CountryId);", true)]
    [InlineData("modelBuilder.Entity<Country>().HasOne(c => c.Capital).WithOne(x => x.Country).HasForeignKey<Country>(x => x.CountryId);", false)]
    public void GenericHasForeignKey_MustTargetScaffoldedModel(string configuration, bool expectDropdown)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCityConfigurationSource(
            configuration,
            "public int CountryId { get; set; }",
            "public int CountryId { get; set; } public City? Capital { get; set; }"), "City");

        AssertCountryNavigation(modelInfo, expectDropdown ? "Id" : null);
    }

    [Theory]
    [InlineData("modelBuilder.Entity<global::Other.Product>().HasKey(p => p.Sku);", true)]
    [InlineData("modelBuilder.Entity<global::Other.Product>().HasOne(p => p.Maker).WithMany().HasForeignKey(p => p.MakerRef);", true)]
    [InlineData("var e = modelBuilder.Entity<global::Other.Product>(); e.HasKey(p => p.Sku);", false)]
    public void UnrelatedEntityConfiguration_DoesNotSuppressDropdown(string configuration, bool expectDropdown)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(
            CountryCityConfigurationSource(configuration, "public int CountryId { get; set; }") + OtherTypesSource, "City");

        AssertCountryNavigation(modelInfo, expectDropdown ? "Id" : null);
    }

    [Theory]
    [InlineData("net9")]
    [InlineData("net10")]
    [InlineData("net11")]
    public void ModelNamespaceWithSelectListType_RendersFullyQualifiedSelectList(string targetFramework)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCitySource(
            "public int CountryId { get; set; } public Country? Country { get; set; }",
            SimpleAppDbContextSource + "\n    public class SelectList { }"), "City");

        var (controller, _, _) = TransformCountryCityTemplates(targetFramework, modelInfo);

        Assert.Single(modelInfo.ForeignKeyNavigations);
        Assert.Equal(1, CountOccurrences(controller, "ViewData[\"CountryId\"] = new global::Microsoft.AspNetCore.Mvc.Rendering.SelectList(_context.Countries, \"Id\", \"Name\");"));
        Assert.Equal(3, CountOccurrences(controller, "ViewData[\"CountryId\"] = new global::Microsoft.AspNetCore.Mvc.Rendering.SelectList(_context.Countries, \"Id\", \"Name\", city.CountryId);"));
        Assert.DoesNotContain("= new SelectList(", controller);
    }

    [Theory]
    [InlineData("[System.ComponentModel.DataAnnotations.Schema.NotMapped] public int Id { get; set; } public int CountryId { get; set; }", "", "CountryId")]
    [InlineData("[System.ComponentModel.DataAnnotations.Schema.NotMapped] public int Id { get; set; }", "", null)]
    [InlineData("public int Id { get; set; } public int CountryId { get; set; }", "modelBuilder.Entity<Country>().Ignore(c => c.Id);", "CountryId")]
    [InlineData("public int Id { get; set; } public int CountryId { get; set; }", "modelBuilder.Entity<Country>().Ignore(c => c.Id + 1);", null)]
    [InlineData("public int Id { get; set; } public int CountryId { get; set; }", "modelBuilder.Entity<global::Other.Country>().Ignore(c => c.Id);", "Id")]
    [InlineData("[System.ComponentModel.DataAnnotations.Key][System.ComponentModel.DataAnnotations.Schema.NotMapped] public int Code { get; set; } public int Id { get; set; } public int CountryId { get; set; }", "", null)]
    public void UnmappedOrIgnoredConventionalKey_IsNotSelectedAsPrincipalKey(string countryMembers, string configuration, string? expectedPrincipalKey)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryMembersSource(countryMembers, configuration) + OtherTypesSource, "City");

        AssertPrincipalKey(modelInfo, expectedPrincipalKey);
    }

    [Theory]
    [InlineData("public int Id { get; set; } public string Title { get; set; } = \"\";", "modelBuilder.Entity<Country>().Ignore(c => c.Name);", "Title")]
    [InlineData("public int Id { get; set; }", "modelBuilder.Entity<Country>().Ignore(c => c.Name);", "Id")]
    [InlineData("public int Id { get; set; }", "modelBuilder.Entity<global::Other.Country>().Ignore(\"Name\");", "Name")]
    [InlineData("public int Id { get; set; }", "", "Name")]
    public void IgnoredDisplayProperty_IsSkipped(string countryMembers, string configuration, string expectedDisplayProperty)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryMembersSource(countryMembers, configuration) + OtherTypesSource, "City");

        Assert.Equal(expectedDisplayProperty, Assert.Single(modelInfo.ForeignKeyNavigations).DisplayPropertyName);
    }

    [Fact]
    public void ComplexTypeAttribute_OnPrincipal_SuppressesDropdown()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCitySource(
            "public int CountryId { get; set; } public Country? Country { get; set; }",
            SimpleAppDbContextSource,
            "[System.ComponentModel.DataAnnotations.Schema.ComplexType]"), "City");

        Assert.Empty(modelInfo.ForeignKeyNavigations);
    }

    [Theory]
    [InlineData("modelBuilder.Entity<City>().ComplexProperty(c => c.Country);", false)]
    [InlineData("var owner = modelBuilder.Entity<City>(); owner.ComplexProperty(c => c.Country);", false)]
    [InlineData("modelBuilder.Entity<global::Other.Crate>().ComplexProperty(c => c.Size);", true)]
    [InlineData("modelBuilder.Entity<City>().ComplexProperty(c => c.Size);", true)]
    public void ComplexPropertyMapping_SuppressesOnlyAffectedDropdown(string configuration, bool expectDropdown)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(
            CountryCityConfigurationSource(configuration, "public int CountryId { get; set; } public Other.Dimensions? Size { get; set; }") + OtherCrateSource, "City");

        AssertCountryNavigation(modelInfo, expectDropdown ? "Id" : null);
    }

    [Fact]
    public void UnrelatedComplexType_DoesNotSuppressDropdown()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCitySource(
            "public int CountryId { get; set; } public Country? Country { get; set; } public Address? Address { get; set; }",
            SimpleAppDbContextSource + @"
    [System.ComponentModel.DataAnnotations.Schema.ComplexType]
    public class Address { public string Street { get; set; } = """"; }"), "City");

        AssertCountryNavigation(modelInfo, "Id");
    }

    [Fact]
    public void OwnedAttribute_OnPrincipal_SuppressesDropdown()
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(CountryCitySource(
            "public int CountryId { get; set; } public Country? Country { get; set; }",
            SimpleAppDbContextSource,
            "[Microsoft.EntityFrameworkCore.Owned]"), "City");

        Assert.Empty(modelInfo.ForeignKeyNavigations);
    }

    [Theory]
    [InlineData("modelBuilder.Entity<City>().OwnsOne(c => c.Country);", false)]
    [InlineData("var owner = modelBuilder.Entity<City>(); owner.OwnsOne(c => c.Country);", false)]
    [InlineData("modelBuilder.Entity<global::Other.Crate>().OwnsMany(c => c.Origin);", false)]
    [InlineData("modelBuilder.Owned<Country>();", false)]
    public void OwnedMapping_SuppressesAffectedDropdown(string configuration, bool expectDropdown)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(
            CountryCityConfigurationSource(configuration, "public int CountryId { get; set; } public Other.Dimensions? Size { get; set; }") + OtherCrateSource, "City");

        AssertCountryNavigation(modelInfo, expectDropdown ? "Id" : null);
    }

    [Theory]
    [InlineData("modelBuilder.Entity<City>().OwnsOne(c => c.Size);")]
    [InlineData("modelBuilder.Entity<global::Other.Crate>().OwnsOne(c => c.Size);")]
    [InlineData("modelBuilder.Owned<global::Other.Dimensions>();")]
    [InlineData("modelBuilder.Entity<global::Other.Crate>().ComplexProperty(c => c.Size);")]
    public void UnrelatedOwnedMapping_DoesNotSuppressDropdown(string configuration)
    {
        ModelInfo modelInfo = CreateModelInfoFromSource(
            CountryCityConfigurationSource(configuration, "public int CountryId { get; set; } public Other.Dimensions? Size { get; set; }") + OtherCrateSource, "City");

        AssertCountryNavigation(modelInfo, "Id");
    }

    private static void AssertPrincipalKey(ModelInfo modelInfo, string? expectedPrincipalKey)
    {
        if (expectedPrincipalKey is null)
        {
            Assert.Empty(modelInfo.ForeignKeyNavigations);
            return;
        }

        var navigation = Assert.Single(modelInfo.ForeignKeyNavigations);
        Assert.Equal(expectedPrincipalKey, navigation.PrincipalPrimaryKeyName);
        Assert.Equal("CountryId", navigation.ForeignKeyPropertyName);
    }

    private static string CountryMembersSource(string countryMembers, string configuration)
    {
        return @"
namespace Models
{
    public class Country
    {
        public string Name { get; set; } = """";
        " + countryMembers + @"
    }

    public class City
    {
        public int Id { get; set; }
        public int CountryId { get; set; }
        public Country? Country { get; set; }
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;

        protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)
        {
            " + configuration + @"
        }
    }
}";
    }

    private const string OtherCrateSource = @"
namespace Other
{
    public class Dimensions { public int Width { get; set; } }
    public class Crate
    {
        public int Id { get; set; }
        public Dimensions Size { get; set; } = new Dimensions();
        public Models.Country? Origin { get; set; }
    }
}";

    private static void AssertCountryNavigation(ModelInfo modelInfo, string? expectedPrincipalKey)
    {
        if (expectedPrincipalKey is null)
        {
            Assert.Empty(modelInfo.ForeignKeyNavigations);
            return;
        }

        var navigation = Assert.Single(modelInfo.ForeignKeyNavigations);
        Assert.Equal("Country", navigation.NavigationPropertyName);
        Assert.Equal(expectedPrincipalKey, navigation.PrincipalPrimaryKeyName);
        Assert.Equal($"Country{expectedPrincipalKey}", navigation.ForeignKeyPropertyName);
    }

    private const string SimpleAppDbContextSource = @"
    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;
    }";

    private const string CountryConfigSource = @"
    public class CountryConfig : Microsoft.EntityFrameworkCore.IEntityTypeConfiguration<Country>
    {
        public void Configure(Microsoft.EntityFrameworkCore.Metadata.Builders.EntityTypeBuilder<Country> builder) => builder.HasKey(c => c.Code);
    }";

    private const string OtherTypesSource = @"
namespace Other
{
    public class Country { public int Id { get; set; } }
    public class CountryId { }
    public class Product
    {
        public int Id { get; set; }
        public string Sku { get; set; } = """";
        public int MakerRef { get; set; }
        public Models.Country? Maker { get; set; }
    }
}";

    private static string CountryCitySource(string cityMembers, string types, string countryAttributes = "")
    {
        return @"
namespace Models
{
    " + countryAttributes + @"
    public class Country
    {
        public int Id { get; set; }
        public int Code { get; set; }
        public string Name { get; set; } = """";
    }

    public class City
    {
        public int Id { get; set; }
        " + cityMembers + @"
    }
" + types + @"
}";
    }

    private static string CountryCityConfigurationSource(string configuration, string foreignKeyProperties, string principalProperties = "")
    {
        return @"
namespace Models
{
    public class Country
    {
        public int Id { get; set; }
        public int Code { get; set; }
        public string Name { get; set; } = """";
        " + principalProperties + @"
    }

    public class City
    {
        public int Id { get; set; }
        public Country? Country { get; set; }
        " + foreignKeyProperties + @"
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;

        protected override void OnModelCreating(Microsoft.EntityFrameworkCore.ModelBuilder modelBuilder)
        {
            " + configuration + @"
        }
    }
}";
    }

    private static string NationCitySource(string configurationSource)
    {
        return @"
namespace Models
{
    public class Nation
    {
        public int Id { get; set; }
        public string Name { get; set; } = """";
    }

    public class City
    {
        public int Id { get; set; }
        public int NationId { get; set; }
        public int ActualNationId { get; set; }
        public Nation? Nation { get; set; }
    }
" + configurationSource + @"
}";
    }

    #endregion

    #region Helpers

    private static ModelInfo CreateCountryCityModelInfo(string modelTypeName, string countryNavigationAttribute = "", string countryIdDeclaration = "public int CountryId { get; set; }")
    {
        SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(@"
#nullable enable
using System.Collections.Generic;
namespace System.ComponentModel.DataAnnotations.Schema
{
    public class NotMappedAttribute : System.Attribute { }
}
namespace Microsoft.EntityFrameworkCore
{
    public class DbContext { }
    public class DbSet<T> { }
}
namespace Models
{
    public class Country
    {
        public int Id { get; set; }
        public string Name { get; set; } = """";
        public ICollection<City> Cities { get; set; } = new List<City>();
    }

    public class City
    {
        public int Id { get; set; }
        public string Name { get; set; } = """";
        " + countryIdDeclaration + @"
        " + countryNavigationAttribute + @"
        public virtual Country? Country { get; set; }
    }

    public class AppDbContext : Microsoft.EntityFrameworkCore.DbContext
    {
        public Microsoft.EntityFrameworkCore.DbSet<City> Cities { get; set; } = null!;
        public Microsoft.EntityFrameworkCore.DbSet<Country> Countries { get; set; } = null!;
    }
}");
        return CreateModelInfoFromSyntaxTree(syntaxTree, modelTypeName);
    }

    private static ModelInfo CreateModelInfoFromSource(string modelsSource, string modelTypeName)
    {
        return CreateModelInfoFromSyntaxTree(CSharpSyntaxTree.ParseText(@"
#nullable enable
using System.Collections.Generic;
namespace System.ComponentModel.DataAnnotations
{
    public class KeyAttribute : System.Attribute { }
}
namespace System.ComponentModel.DataAnnotations.Schema
{
    public class ForeignKeyAttribute : System.Attribute { public ForeignKeyAttribute(string name) { } }
    public class NotMappedAttribute : System.Attribute { }
    public class ComplexTypeAttribute : System.Attribute { }
}
namespace Microsoft.EntityFrameworkCore
{
    public class ModelBuilder
    {
        public Metadata.Builders.EntityTypeBuilder<T> Entity<T>() where T : class => new();
        public ModelBuilder Entity<T>(System.Action<Metadata.Builders.EntityTypeBuilder<T>> buildAction) where T : class => this;
        public ModelBuilder Ignore<T>() where T : class => this;
        public ModelBuilder Ignore(System.Type type) => this;
        public ModelBuilder Ignore(string typeName) => this;
        public ModelBuilder ApplyConfiguration<T>(IEntityTypeConfiguration<T> configuration) where T : class => this;
        public ModelBuilder Owned<T>() where T : class => this;
        public ModelBuilder ApplyConfigurationsFromAssembly(System.Reflection.Assembly assembly, System.Func<System.Type, bool>? predicate = null) => this;
    }
    public class DbContext { protected virtual void OnModelCreating(ModelBuilder modelBuilder) { } }
    public class OwnedAttribute : System.Attribute { }
    public class DbSet<T> { }
    public interface IEntityTypeConfiguration<T> where T : class { void Configure(Metadata.Builders.EntityTypeBuilder<T> builder); }
    public class EntityTypeConfigurationAttribute : System.Attribute { public EntityTypeConfigurationAttribute(System.Type entityConfigurationType) { } }
}
namespace Microsoft.EntityFrameworkCore.Metadata.Builders
{
    public class EntityTypeBuilder<T> where T : class
    {
        public EntityTypeBuilder<T> HasKey(System.Func<T, object?> keyExpression) => this;
        public EntityTypeBuilder<T> HasKey(params string[] propertyNames) => this;
        public EntityTypeBuilder<T> HasNoKey() => this;
        public EntityTypeBuilder<T> Ignore(System.Func<T, object?> propertyExpression) => this;
        public EntityTypeBuilder<T> Ignore(string propertyName) => this;
        public EntityTypeBuilder<T> OwnsOne<TRelated>(System.Func<T, TRelated?> navigationExpression) where TRelated : class => this;
        public EntityTypeBuilder<T> OwnsMany<TRelated>(System.Func<T, TRelated?> navigationExpression) where TRelated : class => this;
        public EntityTypeBuilder<T> ComplexProperty<TRelated>(System.Func<T, TRelated?> propertyExpression) where TRelated : class => this;
        public ReferenceNavigationBuilder<T, TRelated> HasOne<TRelated>(System.Func<T, TRelated?>? navigationExpression = null) where TRelated : class => new();
        public CollectionNavigationBuilder<T, TRelated> HasMany<TRelated>(System.Func<T, IEnumerable<TRelated>?>? navigationExpression = null) where TRelated : class => new();
    }
    public class ReferenceNavigationBuilder<TEntity, TRelated> where TEntity : class where TRelated : class
    {
        public ReferenceCollectionBuilder<TRelated, TEntity> WithMany(System.Func<TRelated, IEnumerable<TEntity>?>? navigationExpression = null) => new();
        public ReferenceReferenceBuilder<TEntity, TRelated> WithOne(System.Func<TRelated, TEntity?>? navigationExpression = null) => new();
    }
    public class CollectionNavigationBuilder<TEntity, TRelated> where TEntity : class where TRelated : class
    {
        public ReferenceCollectionBuilder<TEntity, TRelated> WithOne(System.Func<TRelated, TEntity?>? navigationExpression = null) => new();
    }
    public class ReferenceCollectionBuilder<TPrincipal, TDependent> where TPrincipal : class where TDependent : class
    {
        public ReferenceCollectionBuilder<TPrincipal, TDependent> HasForeignKey(System.Func<TDependent, object?> foreignKeyExpression) => this;
        public ReferenceCollectionBuilder<TPrincipal, TDependent> HasPrincipalKey(System.Func<TPrincipal, object?> keyExpression) => this;
    }
    public class ReferenceReferenceBuilder<TEntity, TRelated> where TEntity : class where TRelated : class
    {
        public ReferenceReferenceBuilder<TEntity, TRelated> HasForeignKey<TDependent>(System.Func<TDependent, object?> foreignKeyExpression) where TDependent : class => this;
        public ReferenceReferenceBuilder<TEntity, TRelated> HasPrincipalKey<TPrincipal>(System.Func<TPrincipal, object?> keyExpression) where TPrincipal : class => this;
    }
}
" + modelsSource), modelTypeName);
    }

    private static ModelInfo CreateModelInfoFromSyntaxTree(SyntaxTree syntaxTree, string modelTypeName)
    {
        CSharpCompilation compilation = CSharpCompilation.Create(
            "TestAssembly",
            [syntaxTree],
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        INamedTypeSymbol modelSymbol = compilation.GetTypeByMetadataName($"Models.{modelTypeName}")!;
        INamedTypeSymbol dbContextSymbol = compilation.GetTypeByMetadataName("Models.AppDbContext")!;
        ModelInfo modelInfo = ClassAnalyzers.GetModelClassInfo(modelSymbol);
        modelInfo.ForeignKeyNavigations = ClassAnalyzers.GetForeignKeyNavigations(modelInfo, dbContextSymbol, compilation);
        return modelInfo;
    }

    private static EfControllerModel CreateCountryCityEfControllerModel(ModelInfo modelInfo)
    {
        return new EfControllerModel
        {
            ControllerType = "MVC",
            ControllerName = $"{modelInfo.ModelTypeName}sController",
            ControllerOutputPath = Path.Combine("Controllers", $"{modelInfo.ModelTypeName}sController.cs"),
            DbContextInfo = new DbContextInfo
            {
                DbContextClassName = "AppDbContext",
                DbContextNamespace = "Models",
                EfScenario = true,
                EntitySetVariableName = modelInfo.ModelTypeName == "City" ? "Cities" : "Countries"
            },
            ModelInfo = modelInfo,
            ProjectInfo = new AspNetProjectInfo(null)
        };
    }

    private static ViewModel CreateCountryCityViewModel(ModelInfo modelInfo)
    {
        return new ViewModel
        {
            PageType = "CRUD",
            DbContextInfo = new DbContextInfo(),
            ModelInfo = modelInfo,
            ProjectInfo = new AspNetProjectInfo(null)
        };
    }

    private static (string Controller, string CreateView, string EditView) TransformCountryCityTemplates(string targetFramework, ModelInfo modelInfo)
    {
        EfControllerModel controllerModel = CreateCountryCityEfControllerModel(modelInfo);
        var viewSession = new Dictionary<string, object> { { "Model", CreateCountryCityViewModel(modelInfo) } };
        switch (targetFramework)
        {
            case "net9":
                var net9Create = new Net9CreateView { Session = viewSession };
                var net9Edit = new Net9EditView { Session = viewSession };
                net9Create.Initialize();
                net9Edit.Initialize();
                return (CreateNet9Template(controllerModel).TransformText(), net9Create.TransformText(), net9Edit.TransformText());
            case "net10":
                var net10Create = new Net10CreateView { Session = viewSession };
                var net10Edit = new Net10EditView { Session = viewSession };
                net10Create.Initialize();
                net10Edit.Initialize();
                return (CreateNet10Template(controllerModel).TransformText(), net10Create.TransformText(), net10Edit.TransformText());
            default:
                var net11Create = new Net11CreateView { Session = viewSession };
                var net11Edit = new Net11EditView { Session = viewSession };
                net11Create.Initialize();
                net11Edit.Initialize();
                return (CreateNet11Template(controllerModel).TransformText(), net11Create.TransformText(), net11Edit.TransformText());
        }
    }

    private static EfControllerModel CreateBlogEfControllerModel()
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
