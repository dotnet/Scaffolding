// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGeneration.DotNet;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore.Test;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating;
using Microsoft.VisualStudio.Web.CodeGeneration.Test.Sources;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGeneration
{
    public class DbContextEditorServicesTests
    {
        private const string MinimalProgramCsFile = @"
            var builder = WebApplication.CreateBuilder(args);

            // Add services to the container.
            builder.Services.AddRazorPages();

            var app = builder.Build();

            // Configure the HTTP request pipeline.
            if (!app.Environment.IsDevelopment())
            {
                app.UseExceptionHandler(""/Error"");
                // The default HSTS value is 30 days. You may want to change this for production scenarios, see https://aka.ms/aspnetcore-hsts.
                app.UseHsts();
            }

            app.UseHttpsRedirection();
            app.UseStaticFiles();

            app.UseRouting();

            app.UseAuthorization();

            app.MapRazorPages();

            app.Run();
            ";

        [Theory]
        [InlineData("DbContext_Before.txt", "MyModel.txt", "DbContext_After.txt")]
        public void AddModelToContext_Adds_Model_From_Same_Project_To_Context(string beforeContextResource, string modelResource, string afterContextResource)
        {
            string resourcePrefix = "compiler/resources/";

            var beforeDbContextText = ResourceUtilities.GetEmbeddedResourceFileContent(resourcePrefix + beforeContextResource);
            var modelText = ResourceUtilities.GetEmbeddedResourceFileContent(resourcePrefix + modelResource);
            var afterDbContextText = ResourceUtilities.GetEmbeddedResourceFileContent(resourcePrefix + afterContextResource);

            var contextTree = CSharpSyntaxTree.ParseText(beforeDbContextText);
            var modelTree = CSharpSyntaxTree.ParseText(modelText);
            var efReference = MetadataReference.CreateFromFile(Assembly.GetEntryAssembly().Location);

            var compilation = CSharpCompilation.Create("DoesNotMatter", new[] { contextTree, modelTree }, new[] { efReference });

            DbContextEditorServices testObj = GetTestObject();

            var types = RoslynUtilities.GetDirectTypesInCompilation(compilation);
            var modelType = ModelType.FromITypeSymbol(types.Where(ts => ts.Name == "MyModel").First());
            var contextType = ModelType.FromITypeSymbol(types.Where(ts => ts.Name == "MyContext").First());

            var result = testObj.AddModelToContext(contextType, modelType, new Dictionary<string, string>() { { "nullableEnabled", bool.FalseString } });

            Assert.True(result.Edited);

            Assert.Equal(afterDbContextText, result.NewTree.GetText().ToString(), ignoreCase: false, ignoreLineEndingDifferences: true);
        }

        [Theory]
        [InlineData("DbContext_Before.txt", "MyModel.txt", "DbContextNullable_After.txt")]
        public void AddModelToContext_Adds_Model_From_Same_Project_To_Context_With_Nullable_Enabled(string beforeContextResource, string modelResource, string afterContextResource)
        {
            string resourcePrefix = "compiler/resources/";

            var beforeDbContextText = ResourceUtilities.GetEmbeddedResourceFileContent(resourcePrefix + beforeContextResource);
            var modelText = ResourceUtilities.GetEmbeddedResourceFileContent(resourcePrefix + modelResource);
            var afterDbContextText = ResourceUtilities.GetEmbeddedResourceFileContent(resourcePrefix + afterContextResource);

            var contextTree = CSharpSyntaxTree.ParseText(beforeDbContextText);
            var modelTree = CSharpSyntaxTree.ParseText(modelText);
            var efReference = MetadataReference.CreateFromFile(Assembly.GetEntryAssembly().Location);

            var compilation = CSharpCompilation.Create("DoesNotMatter", new[] { contextTree, modelTree }, new[] { efReference });

            DbContextEditorServices testObj = GetTestObject();

            var types = RoslynUtilities.GetDirectTypesInCompilation(compilation);
            var modelType = ModelType.FromITypeSymbol(types.Where(ts => ts.Name == "MyModel").First());
            var contextType = ModelType.FromITypeSymbol(types.Where(ts => ts.Name == "MyContext").First());

            var result = testObj.AddModelToContext(contextType, modelType, new Dictionary<string, string>() { { "nullableEnabled", bool.TrueString } });

            Assert.True(result.Edited);
            Assert.Equal(afterDbContextText, result.NewTree.GetText().ToString(), ignoreCase: false, ignoreLineEndingDifferences: true);
        }

        [Theory]
        [InlineData("Startup_RegisterContext_Before.txt", "Startup_RegisterContext_After.txt", "DbContext_Before.txt")]
        [InlineData("Startup_Empty_Method_RegisterContext_Before.txt", "Startup_Empty_Method_RegisterContext_After.txt", "DbContext_Before.txt")]
        [InlineData("Startup_RegisterContext_Before.txt", "Startup_RegisterContext_After.txt", "DbContext_Before.txt", "Microsoft.Extensions.Configuration.IConfigurationRoot")]
        [InlineData("Startup_RegisterContext_Before.txt", "Startup_RegisterContext_After.txt", "DbContext_Before.txt", "ICustomConfiguration")]
        [InlineData("Startup_RegisterContext_Before.txt", "Startup_RegisterContext_After.txt", "DbContext_Before.txt", "CustomConfiguration")]
        [InlineData("Startup_RegisterContext_Before.txt", "Startup_RegisterContext_After.txt", "DbContext_Before.txt", "DerivedConfiguration")]
        public void TryEditStartupForNewContext_Adds_Context_Registration_To_ConfigureServices(
            string beforeStartupResource,
            string afterStartupResource,
            string dbContextResource,
            string configurationType = "Microsoft.Extensions.Configuration.IConfiguration")
        {
            string resourcePrefix = "compiler/resources/";

            var beforeStartupText = ResourceUtilities.GetEmbeddedResourceFileContent(resourcePrefix + beforeStartupResource)
                .Replace("Microsoft.Extensions.Configuration.IConfiguration", configurationType);
            var afterStartupText = ResourceUtilities.GetEmbeddedResourceFileContent(resourcePrefix + afterStartupResource)
                .Replace("Microsoft.Extensions.Configuration.IConfiguration", configurationType);
            var dbContextText = ResourceUtilities.GetEmbeddedResourceFileContent(resourcePrefix + dbContextResource);
            var startupTree = CSharpSyntaxTree.ParseText(beforeStartupText);
            var contextTree = CSharpSyntaxTree.ParseText(dbContextText);
            var configurationTree = CSharpSyntaxTree.ParseText(@"
                using System.Collections.Generic;
                using Microsoft.Extensions.Configuration;
                using Microsoft.Extensions.Primitives;

                public interface ICustomConfiguration : IConfiguration { }

                public abstract class CustomConfiguration : ICustomConfiguration
                {
                    public abstract string this[string key] { get; set; }
                    public abstract IConfigurationSection GetSection(string key);
                    public abstract IEnumerable<IConfigurationSection> GetChildren();
                    public abstract IChangeToken GetReloadToken();
                }

                public abstract class DerivedConfiguration : CustomConfiguration { }
                ");
            var testAssembly =
                Assembly.Load(new AssemblyName("Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore.Test"));
            var configAssembly =
                Assembly.Load(new AssemblyName("Microsoft.Extensions.Configuration.Abstractions"));
            var efReference = MetadataReference.CreateFromFile(testAssembly.Location);

            var configReference = MetadataReference.CreateFromFile(configAssembly.Location);


            var compilation = CSharpCompilation.Create("DoesNotMatter", new[] { startupTree, contextTree, configurationTree }, new[] { efReference, configReference });

            DbContextEditorServices testObj = GetTestObject();

            var types = RoslynUtilities.GetDirectTypesInCompilation(compilation);
            var startupType = ModelType.FromITypeSymbol(types.Where(ts => ts.Name == "Startup").First());
            var contextType = ModelType.FromITypeSymbol(types.Where(ts => ts.Name == "MyContext").First());
            var parameters = new Dictionary<string, string>
            {
                { nameof(NewDbContextTemplateModel.DbContextTypeName),  "MyContext" },
                { nameof(NewDbContextTemplateModel.DbContextNamespace),  "ContextNamespace" },
                { "dataBaseName", "MyContext" + "-" + Guid.NewGuid().ToString()},
                { "databaseProvider", DbProvider.SqlServer.ToString() },
                { "useTopLevelStatements", "false" }
            };

            var result = testObj.EditStartupForNewContext(startupType, parameters);

            Assert.True(result.Edited);
            Assert.Equal(afterStartupText, result.NewTree.GetText().ToString(), ignoreCase: false, ignoreLineEndingDifferences: true);
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        [InlineData(false, "Microsoft.Extensions.Configuration.IConfigurationSection")]
        [InlineData(false, "IFeatureSection")]
        [InlineData(true, "Microsoft.Extensions.Configuration.IConfigurationSection")]
        public void EditStartupForNewContext_Preserves_Configuration_Selection_And_Compiles(
            bool includeExactConfiguration,
            string sectionType = null)
        {
            var exactConfigurationProperty = includeExactConfiguration
                ? "public Microsoft.Extensions.Configuration.IConfiguration Configuration { get; set; }"
                : string.Empty;
            var sectionProperty = sectionType == null
                ? string.Empty
                : "public " + sectionType + " FeatureOptions { get; set; }";
            var startupTree = CSharpSyntaxTree.ParseText(@"
                using Microsoft.Extensions.DependencyInjection;

                public interface IFeatureSection : Microsoft.Extensions.Configuration.IConfigurationSection { }

                namespace WebAppNamespace
                {
                    public class Startup
                    {
                        " + sectionProperty + @"
                        public Microsoft.Extensions.Configuration.IConfigurationRoot SecondaryConfiguration { get; set; }
                        " + exactConfigurationProperty + @"

                        public void ConfigureServices(IServiceCollection services) { }
                    }
                }

                namespace ContextNamespace
                {
                    public class MyContext : Microsoft.EntityFrameworkCore.DbContext { }
                }
                ");
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                .Split(Path.PathSeparator)
                .Select(path => MetadataReference.CreateFromFile(path));
            var compilation = CSharpCompilation.Create(
                "StartupRegistration",
                new[] { startupTree },
                references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var startupType = ModelType.FromITypeSymbol(compilation.GetTypeByMetadataName("WebAppNamespace.Startup"));
            var parameters = new Dictionary<string, string>
            {
                { nameof(NewDbContextTemplateModel.DbContextTypeName), "MyContext" },
                { nameof(NewDbContextTemplateModel.DbContextNamespace), "ContextNamespace" },
                { "dataBaseName", "MyContext" },
                { "databaseProvider", DbProvider.SqlServer.ToString() },
                { "useTopLevelStatements", "false" }
            };

            var result = GetTestObject().EditStartupForNewContext(startupType, parameters);

            Assert.True(result.Edited);
            var expectedProperty = includeExactConfiguration ? "Configuration" : "SecondaryConfiguration";
            Assert.Contains("(" + expectedProperty + ".GetConnectionString(\"MyContext\")", result.NewTree.GetText().ToString());

            using var assembly = new MemoryStream();
            var emitResult = compilation.ReplaceSyntaxTree(startupTree, result.NewTree).Emit(assembly);
            Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
        }

        [Fact]
        public async Task GetAddDbContextStatementTests()
        {
            DbContextEditorServices testObj = GetTestObject();
            var syntaxTree = CSharpSyntaxTree.ParseText(MinimalProgramCsFile);
            var root = await syntaxTree.GetRootAsync();
            var dbContextExpression = testObj.GetAddDbContextStatement(root, "DbContextName", "DatabaseName", DbProvider.SqlServer);
            var correctDbContextString = "builder.Services.AddDbContext<DbContextName>(options => options.UseSqlServer(builder.Configuration.GetConnectionString(\"DbContextName\") ?? throw new InvalidOperationException(\"Connection string 'DbContextName' not found.\")));";

            var trimmedDbContextString = ProjectModifierHelper.TrimStatement(dbContextExpression.ToString());
            var trimmedCorrectDbContextString = ProjectModifierHelper.TrimStatement(correctDbContextString);
            Assert.Equal(trimmedCorrectDbContextString, trimmedDbContextString);
        }

        [Theory]
        [MemberData(nameof(AddDbContextStringData))]
        public void AddDbContextStringTests(bool minimalHostingTemplate, string statementLeadingTrivia, DbProvider databaseProvider, string optionsExpected)
        {
            string dbContextString = GetTestObject().AddDbContextString(minimalHostingTemplate, statementLeadingTrivia, databaseProvider);
            Assert.True(dbContextString.Contains(optionsExpected, StringComparison.OrdinalIgnoreCase));
        }

        private DbContextEditorServices GetTestObject(MockFileSystem fs = null)
        {
            var app = new Mock<IApplicationInfo>();
            app.Setup(a => a.ApplicationBasePath).Returns(AppBase);
            return new DbContextEditorServices(
                new Mock<IProjectContext>().Object,
                app.Object,
                new Mock<IFilesLocator>().Object,
                new Mock<ITemplating>().Object,
                new Mock<IConnectionStringsWriter>().Object,
                fs != null ? fs : new MockFileSystem());
        }

        public static IEnumerable<object[]> AddDbContextStringData =>
            new[]
            {
                new object[] { true, string.Empty, DbProvider.SqlServer, "options.UseSqlServer" },
                new object[] { false, string.Empty, DbProvider.SqlServer, "options.UseSqlServer" },
                new object[] { true, string.Empty, DbProvider.SQLite, "options.UseSqlite" },
                new object[] { false, string.Empty, DbProvider.SQLite, "options.UseSqlite" },
                new object[] { true, string.Empty, DbProvider.CosmosDb, "options.UseCosmos" },
                new object[] { false, string.Empty, DbProvider.CosmosDb, "options.UseCosmos" },
                new object[] { true, string.Empty, DbProvider.Postgres, "options.UseNpgsql" },
                new object[] { false, string.Empty, DbProvider.Postgres, "options.UseNpgsql" },
                new object[] { true, null, DbProvider.SqlServer, "options.UseSqlServer" },
                new object[] { true, null, null, string.Empty }
            };
        private static readonly string AppBase = "AppBase";
    }
}
