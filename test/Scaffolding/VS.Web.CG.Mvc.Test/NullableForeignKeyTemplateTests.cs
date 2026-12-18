// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.ComponentModel.DataAnnotations;
using System.Dynamic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.EntityFrameworkCore;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating.Compilation;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Test
{
    public class NullableForeignKeyTemplateTests
    {
        public static IEnumerable<object[]> FormTemplates()
        {
            var templates = Path.Combine("src", "Scaffolding", "VS.Web.CG.Mvc", "Templates");
            foreach (var bootstrap in new[] { "Bootstrap4", "Bootstrap5" })
            foreach (var form in new[] { "Create", "Edit" })
            {
                yield return new object[]
                {
                    Path.Combine(templates, "RazorPageGenerator", bootstrap, form + ".cshtml"), true, form
                };
            }

            var mvcTemplate = Path.Combine(templates, "ViewGenerator", "Shared", "_FormFields.cshtml");
            foreach (var form in new[] { "Create", "Edit", "Shared" })
            {
                yield return new object[] { mvcTemplate, false, form };
            }
        }

        [Theory]
        [MemberData(nameof(FormTemplates))]
        public async Task ForeignKeyDropdowns_OfferEmptyOptionOnlyWhenEfAndMvcAllowIt(
            string templatePath, bool razorPages, string form)
        {
            var builder = new ModelBuilder();
            builder.Entity<Product>().HasKey(p => p.Id);
            builder.Entity<Category>().HasKey(c => c.Id);
            builder.Entity<Category>().Property(c => c.Code);
            builder.Entity<Product>().Property(p => p.RequiredCategoryId).IsRequired();
            builder.Entity<Product>().Property(p => p.RequiredCode).IsRequired();
            builder.Entity<Product>().HasOne<Category>().WithMany().HasForeignKey(p => p.CategoryId).IsRequired(false);
            builder.Entity<Product>().HasOne<Category>().WithMany().HasForeignKey(p => p.RequiredValueCategoryId).IsRequired();
            builder.Entity<Product>().HasOne<Category>().WithMany().HasForeignKey(p => p.RequiredCategoryId).IsRequired();
            builder.Entity<Product>().HasOne<Category>().WithMany().HasForeignKey(p => p.OptionalCode)
                .HasPrincipalKey(c => c.Code).IsRequired(false);
            builder.Entity<Product>().HasOne<Category>().WithMany().HasForeignKey(p => p.RequiredCode)
                .HasPrincipalKey(c => c.Code).IsRequired();
            builder.Entity<Product>().HasOne<Category>().WithMany().HasForeignKey(p => p.OptionalAnnotatedCode)
                .HasPrincipalKey(c => c.Code).IsRequired(false);
            builder.Entity<Product>().HasOne<Category>().WithMany().HasForeignKey(p => p.MvcRequiredCode)
                .HasPrincipalKey(c => c.Code).IsRequired(false);
            builder.Entity<Product>().HasOne<Category>().WithMany().HasForeignKey(p => p.ExplicitlyRequiredCode)
                .HasPrincipalKey(c => c.Code).IsRequired(false);
            builder.Entity<Product>().HasOne<Category>().WithMany().HasForeignKey(p => p.PreserveEmptyCode)
                .HasPrincipalKey(c => c.Code).IsRequired(false);
            var metadata = new ModelMetadata(builder.FinalizeModel().FindEntityType(typeof(Product)), typeof(FormContext));
            var customMetadata = new Mock<IModelMetadata>();
            customMetadata.SetupGet(m => m.Properties)
                .Returns(metadata.Properties.Concat(new[] { new CustomPropertyMetadata() }).ToArray());
            dynamic model = new ExpandoObject();
            model.ModelMetadata = customMetadata.Object;
            model.IsPartialView = true;
            model.IsLayoutPageSelected = false;
            model.ViewDataTypeName = typeof(Product).FullName;
            model.ViewDataTypeShortName = nameof(Product);
            model.ModelTypeName = nameof(Product);
            model.ViewName = form;
            model.RazorPageName = form;
            model.NamespaceName = "TestApp.Pages";
            model.PageModelClassName = form + "Model";
            model.ReferenceScriptLibraries = false;
            model.IsEditForm = form == "Shared" ? (bool?)null : form == "Edit";

            var compiler = new Mock<ICompilationService>();
            compiler.Setup(c => c.Compile(It.IsAny<string>())).Returns((string source) =>
            {
                var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                    .Split(Path.PathSeparator)
                    .Concat(new[]
                    {
                        typeof(RazorTemplateBase).Assembly.Location,
                        typeof(PropertyMetadata).Assembly.Location,
                        typeof(Microsoft.AspNetCore.Razor.Hosting.RazorCompiledItemAttribute).Assembly.Location
                    })
                    .Distinct()
                    .Select(path => MetadataReference.CreateFromFile(path));
                var compilation = CSharpCompilation.Create(
                    Path.GetRandomFileName(),
                    new[] { CSharpSyntaxTree.ParseText(source) },
                    references,
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                using var stream = new MemoryStream();
                var emit = compilation.Emit(stream);
                Assert.True(emit.Success, string.Join(Environment.NewLine, emit.Diagnostics));
                var type = Assembly.Load(stream.ToArray()).GetExportedTypes().Single();
                return CompilationResult.Successful(source, type);
            });

            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (root != null && !File.Exists(Path.Combine(root.FullName, templatePath)))
            {
                root = root.Parent;
            }
            Assert.NotNull(root);
            var template = File.ReadAllText(Path.Combine(root.FullName, templatePath));
            var result = await new RazorTemplating(compiler.Object).RunTemplateAsync(template, (object)model);
            Assert.Null(result.ProcessingException);

            var optionalProperties = new[] { nameof(Product.CategoryId), nameof(Product.OptionalCode), nameof(Product.OptionalAnnotatedCode) };
            var propertiesWithoutEmptyOption = new[]
            {
                nameof(Product.RequiredValueCategoryId), nameof(Product.RequiredCategoryId), nameof(Product.RequiredCode),
                nameof(Product.MvcRequiredCode), nameof(Product.ExplicitlyRequiredCode), nameof(Product.PreserveEmptyCode),
                "CustomCategoryId"
            };
            foreach (var property in optionalProperties.Concat(propertiesWithoutEmptyOption))
            {
                var name = razorPages ? "Product." + property : property;
                var select = Regex.Match(result.GeneratedText,
                    "<select\\b[^>]*asp-for=\"" + Regex.Escape(name) + "\"[^>]*>(.*?)</select>",
                    RegexOptions.Singleline);
                Assert.True(select.Success, $"Missing dropdown for {name} in {templatePath}");
                Assert.Contains("asp-items=\"ViewBag." + property + "\"", select.Value);
                if (propertiesWithoutEmptyOption.Contains(property))
                {
                    Assert.DoesNotContain("<option", select.Value);
                }
                else
                {
                    Assert.Equal("<option value=\"\">None</option>", select.Groups[1].Value);
                }
            }
        }

        // Implements the original public contract without EF-specific nullability metadata.
        public class CustomPropertyMetadata : IPropertyMetadata
        {
            public bool IsAutoGenerated { get; set; }
            public bool IsEnum { get; set; }
            public bool IsEnumFlags { get; set; }
            public bool IsForeignKey { get; set; } = true;
            public bool IsPrimaryKey { get; set; }
            public bool IsReadOnly { get; set; }
            public string PropertyName { get; set; } = "CustomCategoryId";
            public bool Scaffold { get; set; } = true;
            public string ShortTypeName { get; set; } = "int?";
            public string TypeName { get; set; } = typeof(int?).FullName;
            public bool IsMultilineText { get; set; }
            public bool IsRequired { get; set; }
            public PropertyInfo PropertyInfo { get; set; }
        }

        public class Product
        {
            public int Id { get; set; }
            public int? CategoryId { get; set; }
            public int RequiredValueCategoryId { get; set; }
            public int? RequiredCategoryId { get; set; }
            public string OptionalCode { get; set; }
            public string RequiredCode { get; set; }
#nullable enable
            [DisplayFormat(ConvertEmptyStringToNull = true)]
            public string? OptionalAnnotatedCode { get; set; }
            public string MvcRequiredCode { get; set; } = null!;
            [Required]
            public string? ExplicitlyRequiredCode { get; set; }
            [DisplayFormat(ConvertEmptyStringToNull = false)]
            public string? PreserveEmptyCode { get; set; }
#nullable restore
        }

        public class Category
        {
            public int Id { get; set; }
            public string Code { get; set; }
        }

        public class FormContext : DbContext
        {
            public DbSet<Product> Products { get; set; }
            public DbSet<Category> Categories { get; set; }
        }
    }
}
