// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.ScaffoldSteps;

public class BlazorDbContextFactoryStepTests
{
    private const string FrameworkApis = """
        namespace Microsoft.Extensions.DependencyInjection
        {
            public enum ServiceLifetime { Singleton, Scoped }
            public class ServiceCollection { }
            public static class EntityFrameworkServiceCollectionExtensions
            {
                public static void Consume(object value) { }
                public static ServiceCollection AddDbContext<T>(this ServiceCollection services,
                    System.Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> configure = null,
                    ServiceLifetime optionsLifetime = ServiceLifetime.Scoped) => services;
                public static ServiceCollection AddDbContextPool<TService, TImplementation>(this ServiceCollection services,
                    System.Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> configure = null, int poolSize = 1024)
                    where TImplementation : TService => services;
                public static ServiceCollection AddDbContextFactory<T>(this ServiceCollection services,
                    System.Action<Microsoft.EntityFrameworkCore.DbContextOptionsBuilder> configure = null,
                    ServiceLifetime lifetime = ServiceLifetime.Singleton) => services;
                public static ServiceCollection AddDbContextFactory<T, TFactory>(this ServiceCollection services) => services;
                public static ServiceCollection AddPooledDbContextFactory<T>(this ServiceCollection services) => services;
                public static ServiceCollection AddQuickGridEntityFrameworkAdapter(this ServiceCollection services) => services;
            }
        }
        namespace Microsoft.EntityFrameworkCore
        {
            public class DbContextOptionsBuilder
            {
            }
            public static class SqlServerExtensions
            {
                public static DbContextOptionsBuilder UseSqlServer(this DbContextOptionsBuilder options, string connection) => options;
            }
        }
        namespace Microsoft.AspNetCore.Builder
        {
            public class Configuration
            {
                public string GetConnectionString(string name) => name;
            }
            public class WebApplicationBuilder
            {
                public Microsoft.Extensions.DependencyInjection.ServiceCollection Services { get; } = new();
                public Configuration Configuration { get; } = new();
                public WebApplication Build() => new();
            }
            public class WebApplicationOptions
            {
                public string[] Args { get; set; }
            }
            public class WebApplication
            {
                public static WebApplicationBuilder CreateBuilder(string[] args) => new();
                public static WebApplicationBuilder CreateSlimBuilder(string[] args) => new();
                public static WebApplicationBuilder CreateEmptyBuilder(WebApplicationOptions options) => new();
            }
        }
        namespace App
        {
            public interface IMovieContext { }
            public class MovieContext : IMovieContext { }
            public class CustomMovieFactory { }
        }
        namespace Other
        {
            public class MovieContext { }
        }
        """;

    private static readonly MetadataReference CoreLibrary = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
    private static readonly Lazy<MetadataReference> FrameworkReference = new(() =>
    {
        var compilation = CSharpCompilation.Create("Framework", [CSharpSyntaxTree.ParseText(FrameworkApis)],
            [CoreLibrary], new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var stream = new MemoryStream();
        var result = compilation.Emit(stream);
        Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
        return MetadataReference.CreateFromImage(stream.ToArray());
    });

    [Theory]
    [InlineData("")]
    [InlineData("builder.Services.AddDbContext< MovieContext >();")]
    [InlineData("builder.Services.AddDbContext<global::App.MovieContext>();")]
    [InlineData("builder.Services.AddDbContext<MovieAlias>(optionsLifetime: ServiceLifetime.Scoped);")]
    [InlineData("builder.Services.AddDbContextFactory<MovieContext>();")]
    [InlineData("builder.Services.AddDbContextFactory<MovieContext, CustomMovieFactory>();")]
    [InlineData("builder.Services.AddPooledDbContextFactory<MovieContext>();")]
    [InlineData("""var text = "builder.Services.AddDbContextFactory<MovieContext>";""")]
    [InlineData("// builder.Services.AddDbContextFactory<MovieContext>();")]
    [InlineData("builder.Services.AddDbContextFactory<Other.MovieContext>();")]
    [InlineData("builder.Services.AddDbContext<Other.MovieContext>().AddDbContext<MovieContext>();")]
    [InlineData("builder.Services.AddDbContextFactory<Other.MovieContext>().AddDbContextFactory<MovieContext, CustomMovieFactory>();")]
    [InlineData("EntityFrameworkServiceCollectionExtensions.AddDbContext<MovieContext>(builder.Services);")]
    [InlineData("EntityFrameworkServiceCollectionExtensions.AddDbContext<MovieContext>(configure: null, services: builder.Services);")]
    public async Task RegisterFactoryAsync_PreservesExistingRegistrations_AndIsIdempotent(string registration)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, registration);

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer(builder.Configuration.GetConnectionString("Movies"))""");
        var text = (await updated.GetTextAsync()).ToString();
        Assert.Contains(registration, text);
        updated = updated.WithText(SourceText.From(text));
        var compilation = await updated.Project.GetCompilationAsync();
        Assert.Empty(compilation!.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
        var root = await updated.GetSyntaxRootAsync();
        var semanticModel = await updated.GetSemanticModelAsync();
        var factory = Assert.Single(root!.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            semanticModel!.GetSymbolInfo(invocation).Symbol is IMethodSymbol method &&
            method.Name is "AddDbContextFactory" or "AddPooledDbContextFactory" &&
            method.TypeArguments[0].ToDisplayString() == "App.MovieContext");
        var adapter = Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            invocation.Expression.ToString() == "builder.Services.AddQuickGridEntityFrameworkAdapter");
        var build = Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            invocation.Expression.ToString() == "builder.Build");
        Assert.True(adapter.SpanStart < build.SpanStart);
        if (registration.Contains(".AddDbContext<", StringComparison.Ordinal))
        {
            Assert.Contains("ServiceLifetime.Scoped", factory.ToString());
            Assert.DoesNotContain("UseSqlServer", factory.ToString());
        }

        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", """UseSqlServer(builder.Configuration.GetConnectionString("Movies"))""");
        Assert.Equal(text, (await repeated.GetTextAsync()).ToString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("builder.Services.AddDbContext<MovieContext>();")]
    [InlineData("builder.Services.AddDbContextFactory<MovieContext>();")]
    [InlineData("builder.Services.AddDbContextFactory<MovieContext, CustomMovieFactory>();")]
    [InlineData("builder.Services.AddPooledDbContextFactory<MovieContext>();")]
    public async Task RegisterFactoryAsync_DoesNotDuplicateAnExistingAdapter(string registration)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, registration + "\nbuilder.Services.AddQuickGridEntityFrameworkAdapter();");

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");
        var text = (await updated.GetTextAsync()).ToString();
        var root = (await updated.GetSyntaxRootAsync())!;
        var semanticModel = (await updated.GetSemanticModelAsync())!;
        Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            invocation.Expression.ToString() == "builder.Services.AddQuickGridEntityFrameworkAdapter");
        Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol method &&
            method.Name is "AddDbContextFactory" or "AddPooledDbContextFactory" &&
            method.TypeArguments[0].ToDisplayString() == "App.MovieContext");
        var compilation = await updated.WithText(SourceText.From(text)).Project.GetCompilationAsync();
        Assert.Empty(compilation!.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", """UseSqlServer("Movies")""");
        Assert.Equal(text, (await repeated.GetTextAsync()).ToString());
    }

    [Theory]
    [InlineData("void NotCalled() { builder.Services.AddQuickGridEntityFrameworkAdapter(); }")]
    [InlineData("if (args.Length > 0) { builder.Services.AddQuickGridEntityFrameworkAdapter(); }")]
    [InlineData("Action notCalled = () => builder.Services.AddQuickGridEntityFrameworkAdapter();")]
    [InlineData("new ServiceCollection().AddQuickGridEntityFrameworkAdapter();")]
    [InlineData("EntityFrameworkServiceCollectionExtensions.Consume(args.Length > 0 ? builder.Services.AddQuickGridEntityFrameworkAdapter() : builder.Services);")]
    public async Task RegisterFactoryAsync_AddsAdapterWhenExistingCallIsNotOnStartupServices(string registration)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace,
            "builder.Services.AddDbContextFactory<MovieContext>();\n" + registration);

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");
        var text = (await updated.GetTextAsync()).ToString();
        var root = Assert.IsType<CompilationUnitSyntax>(await updated.GetSyntaxRootAsync());
        Assert.Contains(registration, text);
        Assert.Equal(2, root.DescendantNodes().OfType<InvocationExpressionSyntax>().Count(invocation =>
            invocation.Expression is MemberAccessExpressionSyntax { Name.Identifier.ValueText: "AddQuickGridEntityFrameworkAdapter" }));
        var adapter = Assert.Single(root.Members.OfType<GlobalStatementSyntax>(), statement =>
            statement.Statement is ExpressionStatementSyntax
            {
                Expression: InvocationExpressionSyntax invocation
            } && invocation.Expression.ToString() == "builder.Services.AddQuickGridEntityFrameworkAdapter");
        var build = Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            invocation.Expression.ToString() == "builder.Build");
        Assert.True(adapter.SpanStart < build.SpanStart);
        Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            invocation.Expression.ToString() == "builder.Services.AddDbContextFactory<MovieContext>");
        var compilation = await updated.WithText(SourceText.From(text)).Project.GetCompilationAsync();
        Assert.Empty(compilation!.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", """UseSqlServer("Movies")""");
        Assert.Equal(text, (await repeated.GetTextAsync()).ToString());
    }

    [Theory]
    [InlineData("webBuilder")]
    [InlineData("@event")]
    public async Task RegisterFactoryAsync_UsesTheActualBuilderIdentifier(string builderName)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "", builderName: builderName);

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer(builder.Configuration.GetConnectionString("Movies"))""");

        var text = (await updated.GetTextAsync()).ToString();
        Assert.Contains($"{builderName}.Services.AddDbContextFactory<global::App.MovieContext>", text);
        Assert.Contains($"{builderName}.Services.AddQuickGridEntityFrameworkAdapter()", text);
        Assert.Contains($"""{builderName}.Configuration.GetConnectionString("Movies")""", text);
        Assert.DoesNotContain("builder.", text);
        var compilation = await updated.WithText(SourceText.From(text)).Project.GetCompilationAsync();
        Assert.Empty(compilation!.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("builder.Services.AddDbContextFactory<MovieContext>(unknownOption: true);")]
    [InlineData("EntityFrameworkServiceCollectionExtensions.Consume(false ? builder.Services.AddDbContextFactory<MovieContext>() : builder.Services);")]
    [InlineData("EntityFrameworkServiceCollectionExtensions.Consume(false && builder.Services.AddDbContextFactory<MovieContext>() != null);")]
    [InlineData("EntityFrameworkServiceCollectionExtensions.Consume(true || builder.Services.AddDbContextFactory<MovieContext>() != null);")]
    [InlineData("EntityFrameworkServiceCollectionExtensions.Consume(builder.Services ?? builder.Services.AddDbContextFactory<MovieContext>());")]
    [InlineData("EntityFrameworkServiceCollectionExtensions.Consume(false switch { true => builder.Services.AddDbContextFactory<MovieContext>(), _ => builder.Services });")]
    [InlineData("var services = builder.Services; services.AddDbContextFactory<MovieContext>();")]
    [InlineData("void Register() { builder.Services.AddDbContextFactory<MovieContext>(); } Register();")]
    [InlineData("class Registration { public static void Register(Microsoft.Extensions.DependencyInjection.ServiceCollection services) { services.AddDbContextFactory<MovieContext>(); } }")]
    [InlineData("var anotherBuilder = WebApplication.CreateBuilder(args);")]
    public async Task RegisterFactoryAsync_WarnsWithoutChangingUnverifiableRegistrations(string registration)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, registration);
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();
        var before = (await document.GetTextAsync()).ToString();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""", logger: logger.Object);

        Assert.Equal(before, (await updated.GetTextAsync()).ToString());
        AssertManualWarning(logger, """builder.Services.AddDbContextFactory<App.MovieContext>(options => options.UseSqlServer("Movies"));""");
    }

    [Theory]
    [InlineData("CreateBuilder")]
    [InlineData("CreateSlimBuilder")]
    [InlineData("CreateEmptyBuilder")]
    public async Task RegisterFactoryAsync_AcceptsWebApplicationBuilderMethods(string method)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "", builderMethod: method);
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""", logger: logger.Object);
        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", """UseSqlServer("Movies")""", logger: logger.Object);

        Assert.Contains("builder.Services.AddDbContextFactory<global::App.MovieContext>", (await updated.GetTextAsync()).ToString());
        Assert.Equal((await updated.GetTextAsync()).ToString(), (await repeated.GetTextAsync()).ToString());
        Assert.DoesNotContain(logger.Invocations, invocation =>
            invocation.Method.Name == nameof(ILogger.Log) && Equals(invocation.Arguments[0], LogLevel.Warning));
    }

    [Theory]
    [InlineData("no-builder")]
    [InlineData("no-build")]
    [InlineData("multiple-builds")]
    [InlineData("unresolved-context")]
    [InlineData("missing-provider")]
    [InlineData("invalid-provider")]
    [InlineData("conditional-startup")]
    [InlineData("local-function-startup")]
    [InlineData("helper-method-startup")]
    public async Task RegisterFactoryAsync_UnsafeLayoutPreservesOriginalDocument(string scenario)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "");
        var source = (await document.GetTextAsync()).ToString().Replace("using Microsoft.EntityFrameworkCore;", "");
        source = scenario switch
        {
            "no-builder" => source.Replace("var builder = WebApplication.CreateBuilder(args);", ""),
            "no-build" => source.Replace("var app = builder.Build();", ""),
            "multiple-builds" => source + "\nvar anotherApp = builder.Build();",
            "conditional-startup" => source.Replace("var builder =", "if (args.Length != 0) {\nvar builder =") + "\n}",
            "local-function-startup" => source.Replace("var builder =", "void Configure() {\nvar builder =") + "\n}\nConfigure();",
            "helper-method-startup" => source.Replace("var builder =", "class Registration { public static void Configure(string[] args) {\nvar builder =") + "\n}}",
            _ => source
        };
        document = document.WithText(SourceText.From(source));
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();
        var provider = scenario switch
        {
            "missing-provider" => null,
            "invalid-provider" => "not an invocation",
            _ => """UseSqlServer("Movies")"""
        };
        var context = scenario == "unresolved-context" ? "App.UnknownContext" : "App.MovieContext";

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, context, provider, logger: logger.Object);

        Assert.Equal(source, (await updated.GetTextAsync()).ToString());
        AssertManualWarning(logger, $"builder.Services.AddDbContextFactory<{context}>(");
    }

    [Theory]
    [InlineData("builder.Services.AddDbContext<MovieContext>();")]
    [InlineData("builder.Services.AddDbContextFactory<MovieContext>();")]
    [InlineData("builder.Services.AddDbContextFactory<MovieContext, CustomMovieFactory>();")]
    public async Task RegisterFactoryAsync_ExistingOptionsDoNotRequireProvider(string registration)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, registration);
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", null, logger: logger.Object);
        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", null, logger: logger.Object);

        var text = (await updated.GetTextAsync()).ToString();
        Assert.Contains(registration, text);
        Assert.Equal(text, (await repeated.GetTextAsync()).ToString());
        Assert.DoesNotContain(logger.Invocations, invocation =>
            invocation.Method.Name == nameof(ILogger.Log) && Equals(invocation.Arguments[0], LogLevel.Warning));
    }

    [Theory]
    [InlineData("webBuilder")]
    [InlineData("@event")]
    public async Task RegisterFactoryAsync_WarningUsesTheActualBuilderIdentifier(string builderName)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, $"if (true) {{ {builderName}.Services.AddDbContextFactory<MovieContext>(); }}", builderName: builderName);
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();
        var before = (await document.GetTextAsync()).ToString();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer(builder.Configuration.GetConnectionString("Movies"))""", logger: logger.Object);

        Assert.Equal(before, (await updated.GetTextAsync()).ToString());
        var warning = Assert.Single(logger.Invocations, invocation =>
            invocation.Method.Name == nameof(ILogger.Log) && Equals(invocation.Arguments[0], LogLevel.Warning));
        Assert.Contains($"""Add before {builderName}.Build(): {builderName}.Services.AddDbContextFactory<App.MovieContext>(options => options.UseSqlServer({builderName}.Configuration.GetConnectionString("Movies"))); {builderName}.Services.AddQuickGridEntityFrameworkAdapter();""",
            warning.Arguments[2].ToString());
    }

    [Fact]
    public async Task ExecuteAsync_MissingSettingsFailsWithADiagnostic()
    {
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();
        var step = new BlazorDbContextFactoryStep(logger.Object);

        Assert.False(await step.ExecuteAsync(new ScaffolderContext(Mock.Of<IScaffolder>())));
        Assert.Contains(logger.Invocations, invocation =>
            invocation.Method.Name == nameof(ILogger.Log) && Equals(invocation.Arguments[0], LogLevel.Error) &&
            invocation.Arguments[2].ToString()!.Contains("settings or model are missing"));
    }

    [Fact]
    public async Task RegisterFactoryAsync_EvaluatesConnectionStringBeforeBuild()
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "");
        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer(builder.Configuration.GetConnectionString("Movies") ?? throw new InvalidOperationException("Missing Movies"))""");
        var root = (await updated.GetSyntaxRootAsync())!;
        var declaration = Assert.Single(root.DescendantNodes().OfType<VariableDeclaratorSyntax>(),
            variable => variable.Initializer?.Value is BinaryExpressionSyntax binary && binary.IsKind(SyntaxKind.CoalesceExpression));
        Assert.Empty(declaration.Ancestors().OfType<AnonymousFunctionExpressionSyntax>());
        var build = Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(),
            invocation => invocation.Expression.ToString() == "builder.Build");
        Assert.True(declaration.SpanStart < build.SpanStart);
        Assert.Contains($"options.UseSqlServer({declaration.Identifier.ValueText})", root.ToFullString());
    }

    [Theory]
    [InlineData("if (true) { builder.Services.AddDbContext<MovieContext>(); }", false, "not an unconditional startup statement")]
    [InlineData("Action configure = () => builder.Services.AddDbContext<MovieContext>();", false, "not an unconditional startup statement")]
    [InlineData("var services = builder.Services; services.AddDbContext<MovieContext>();", false, "Cannot verify that registration")]
    [InlineData("#if DEBUG\nbuilder.Services.AddDbContext<MovieContext>();\n#endif", true, "not an unconditional startup statement")]
    [InlineData("builder.Services?.AddDbContext<MovieContext>();", false, "not an unconditional startup statement")]
    public async Task RegisterFactoryAsync_WarnsWithScopedFactoryWhenOptionsMayAlreadyBeRegistered(
        string registration, bool defineDebug, string reason)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, registration, preprocessorSymbols: defineDebug ? ["DEBUG"] : null);
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();
        var before = (await document.GetTextAsync()).ToString();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""", logger: logger.Object);

        Assert.Equal(before, (await updated.GetTextAsync()).ToString());
        var warning = AssertManualWarning(logger,
            "builder.Services.AddDbContextFactory<App.MovieContext>(lifetime: ServiceLifetime.Scoped); builder.Services.AddQuickGridEntityFrameworkAdapter();");
        Assert.DoesNotContain("UseSqlServer", warning);
        Assert.Contains(reason, warning);
    }

    [Fact]
    public async Task RegisterFactoryAsync_AddsProviderImportWhenOnlyAnAliasExists()
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "");
        var source = "using EF = Microsoft.EntityFrameworkCore;\n" + (await document.GetTextAsync()).ToString();
        document = document.WithText(SourceText.From(source));

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");
        var text = (await updated.GetTextAsync()).ToString();

        Assert.Contains("using EF = Microsoft.EntityFrameworkCore;", text);
        Assert.Contains("using Microsoft.EntityFrameworkCore;", text);
        Assert.Contains("options.UseSqlServer(movieContextConnectionString)", text);
        var compilation = await updated.WithText(SourceText.From(text)).Project.GetCompilationAsync();
        Assert.Empty(compilation!.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    [Theory]
    [InlineData("Persistence.Register(builder.Services);")]
    [InlineData("Persistence.Register(builder);")]
    [InlineData("Persistence.AddPersistence(builder.Services);")]
    [InlineData("builder.Register();")]
    [InlineData("builder.Services.AddPersistence();")]
    [InlineData("builder.Services?.AddPersistence();")]
    public async Task RegisterFactoryAsync_WarnsForSourceHelpersInAnotherDocument(string registration)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, registration);
        var helper = document.Project.AddDocument("Persistence.cs", """
            using App;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;

            namespace Microsoft.AspNetCore.Builder
            {
                public static class Persistence
                {
                    public static void Register(this WebApplicationBuilder builder) => Register(builder.Services);
                    public static void Register(ServiceCollection services) => services.AddDbContext<MovieContext>();
                    public static ServiceCollection AddPersistence(this ServiceCollection services) => services.AddDbContext<MovieContext>();
                }
            }
            """);
        document = helper.Project.GetDocument(document.Id)!;
        var before = (await document.GetTextAsync()).ToString();
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""", logger: logger.Object);

        Assert.Equal(before, (await updated.GetTextAsync()).ToString());
        var warning = AssertManualWarning(logger, "A project-defined service registration method may register 'App.MovieContext'.");
        AssertOptionsDependentGuidance(warning);
    }

    [Theory]
    [InlineData("builder.Services.AddDbContext<MovieContext>();")]
    [InlineData("builder.Services.AddDbContext<Other.MovieContext>();")]
    [InlineData("builder.Services.AddQuickGridEntityFrameworkAdapter();")]
    public async Task RegisterFactoryAsync_DoesNotAssumeOptionsFromInactiveRegistrations(string registration)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, $"#if RELEASE\n{registration}\n#endif");
        var before = (await document.GetTextAsync()).ToString();
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""", logger: logger.Object);

        Assert.Equal(before, (await updated.GetTextAsync()).ToString());
        var warning = AssertManualWarning(logger, "A DbContext or QuickGrid registration may exist in an inactive preprocessor branch.");
        AssertOptionsDependentGuidance(warning);
    }

    private static void AssertOptionsDependentGuidance(string warning)
    {
        Assert.Contains("if options for 'App.MovieContext' are already configured, use " +
            "builder.Services.AddDbContextFactory<App.MovieContext>(lifetime: ServiceLifetime.Scoped);", warning);
        Assert.Contains("""Otherwise, use builder.Services.AddDbContextFactory<App.MovieContext>(options => options.UseSqlServer("Movies"));""", warning);
    }

    [Theory]
    [InlineData("#if DEBUG\nbuilder.Services.AddLogging();\n#endif", "#if DEBUG", "#endif")]
    [InlineData("#region Services\nEntityFrameworkServiceCollectionExtensions.Consume(args);\n#endregion", "#region Services", "#endregion")]
    public async Task RegisterFactoryAsync_InsertsAfterDirectivesWithoutDuplicatingThem(string registration, string start, string end)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, registration);

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");
        var text = (await updated.GetTextAsync()).ToString();

        Assert.Equal(1, text.Split(start).Length - 1);
        Assert.Equal(1, text.Split(end).Length - 1);
        var endIndex = text.IndexOf(end, StringComparison.Ordinal);
        var factoryIndex = text.IndexOf("builder.Services.AddDbContextFactory<", StringComparison.Ordinal);
        var adapterIndex = text.IndexOf("builder.Services.AddQuickGridEntityFrameworkAdapter()", StringComparison.Ordinal);
        Assert.True(endIndex < factoryIndex);
        Assert.True(endIndex < adapterIndex);
        Assert.True(adapterIndex < text.IndexOf("builder.Build()", StringComparison.Ordinal));
        var compilation = await updated.WithText(SourceText.From(text)).Project.GetCompilationAsync();
        Assert.Empty(compilation!.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", """UseSqlServer("Movies")""");
        Assert.Equal(text, (await repeated.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task RegisterFactoryAsync_AddsAdapterWhenExistingAdapterIsConditionallyCompiled()
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace,
            "builder.Services.AddDbContextFactory<MovieContext>();\n#if DEBUG\nbuilder.Services.AddQuickGridEntityFrameworkAdapter();\n#endif",
            preprocessorSymbols: ["DEBUG"]);

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");
        var text = (await updated.GetTextAsync()).ToString();
        var root = Assert.IsType<CompilationUnitSyntax>(await updated.GetSyntaxRootAsync());

        var adapters = root.Members.OfType<GlobalStatementSyntax>().Where(statement =>
            statement.Statement is ExpressionStatementSyntax { Expression: InvocationExpressionSyntax invocation } &&
            invocation.Expression.ToString() == "builder.Services.AddQuickGridEntityFrameworkAdapter").ToArray();
        Assert.Equal(2, adapters.Length);
        Assert.Equal(1, text.Split("#endif").Length - 1);
        Assert.True(text.IndexOf("#endif", StringComparison.Ordinal) < adapters[1].SpanStart);
        var build = Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            invocation.Expression.ToString() == "builder.Build");
        Assert.True(adapters[1].SpanStart < build.SpanStart);
        var compilation = await updated.WithText(SourceText.From(text)).Project.GetCompilationAsync();
        Assert.Empty(compilation!.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", """UseSqlServer("Movies")""");
        Assert.Equal(text, (await repeated.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task RegisterFactoryAsync_WithoutDirectivesKeepsBlankLineSpacing()
    {
        using var workspace = new AdhocWorkspace();
        var source = "using System;\nusing Microsoft.AspNetCore.Builder;\nusing Microsoft.Extensions.DependencyInjection;\nusing App;\n\n" +
            "var builder = WebApplication.CreateBuilder(args);\n\nvar app = builder.Build();\n";
        var document = CreateDocument(workspace, "").WithText(SourceText.From(source));
        var nl = Environment.NewLine;

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");

        var expected = "using System;\nusing Microsoft.AspNetCore.Builder;\nusing Microsoft.Extensions.DependencyInjection;\nusing App;\n" +
            "using Microsoft.EntityFrameworkCore;" + nl + "\n" +
            "var builder = WebApplication.CreateBuilder(args);\n" +
            "\nvar movieContextConnectionString = \"Movies\";" + nl +
            "\nbuilder.Services.AddDbContextFactory<global::App.MovieContext>(options => options.UseSqlServer(movieContextConnectionString));" + nl +
            "\nbuilder.Services.AddQuickGridEntityFrameworkAdapter();" + nl +
            "\nvar app = builder.Build();\n";
        Assert.Equal(expected, (await updated.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task RegisterFactoryAsync_MovesCommentAboveBuildWithoutWhitespaceOnlyLines()
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "    // configure app");

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");
        var text = (await updated.GetTextAsync()).ToString();

        Assert.Equal(1, text.Split("// configure app").Length - 1);
        Assert.True(text.IndexOf("// configure app", StringComparison.Ordinal) <
            text.IndexOf("var movieContextConnectionString", StringComparison.Ordinal));
        Assert.DoesNotContain(text.Split('\n').Select(line => line.TrimEnd('\r')),
            line => line.Length > 0 && line.Trim(' ').Length == 0);
    }

    [Fact]
    public async Task RegisterFactoryAsync_WarnsWhenBuildIsConditionallyCompiled()
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "", preprocessorSymbols: ["DEBUG"]);
        var source = (await document.GetTextAsync()).ToString()
            .Replace("var app = builder.Build();", "#if DEBUG\nvar app = builder.Build();\n#endif");
        document = document.WithText(SourceText.From(source));
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""", logger: logger.Object);

        Assert.Equal(source, (await updated.GetTextAsync()).ToString());
        var warning = AssertManualWarning(logger,
            """builder.Services.AddDbContextFactory<App.MovieContext>(options => options.UseSqlServer("Movies"));""");
        Assert.Contains("conditional compilation region", warning);
    }

    [Fact]
    public async Task RegisterFactoryAsync_ReusesAddDbContextPoolImplementationType()
    {
        const string registration = "builder.Services.AddDbContextPool<IMovieContext, MovieContext>();";
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, registration);
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", null, logger: logger.Object);
        var text = (await updated.GetTextAsync()).ToString();

        Assert.Contains(registration, text);
        var root = (await updated.GetSyntaxRootAsync())!;
        var semanticModel = (await updated.GetSemanticModelAsync())!;
        var factory = Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol { Name: "AddDbContextFactory" } method &&
            method.TypeArguments[0].ToDisplayString() == "App.MovieContext");
        Assert.Contains("ServiceLifetime.Scoped", factory.ToString());
        Assert.DoesNotContain("UseSqlServer", text);
        Assert.DoesNotContain(logger.Invocations, invocation =>
            invocation.Method.Name == nameof(ILogger.Log) && Equals(invocation.Arguments[0], LogLevel.Warning));
        var compilation = await updated.WithText(SourceText.From(text)).Project.GetCompilationAsync();
        Assert.Empty(compilation!.GetDiagnostics().Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));

        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", null, logger: logger.Object);
        Assert.Equal(text, (await repeated.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task RegisterFactoryAsync_ImportsDependencyInjectionForExistingQualifiedStaticFactory()
    {
        const string registration =
            "Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions.AddDbContextFactory<MovieContext>(builder.Services);";
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "").WithText(SourceText.From(
            "using System;\nusing Microsoft.AspNetCore.Builder;\nusing App;\n\n" +
            $"var builder = WebApplication.CreateBuilder(args);\n{registration}\nvar app = builder.Build();\n"));

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");
        var text = (await updated.GetTextAsync()).ToString();

        Assert.Contains(registration, text);
        Assert.Equal(1, CountOf(text, "using Microsoft.Extensions.DependencyInjection;"));
        Assert.DoesNotContain("using Microsoft.EntityFrameworkCore;", text);
        var root = (await updated.GetSyntaxRootAsync())!;
        var semanticModel = (await updated.GetSemanticModelAsync())!;
        Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol { Name: "AddQuickGridEntityFrameworkAdapter" });
        Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol { Name: "AddDbContextFactory" });
        await AssertCompilesAsync(text, defineDebug: false);

        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", """UseSqlServer("Movies")""");
        Assert.Equal(text, (await repeated.GetTextAsync()).ToString());
    }

    [Theory]
    [InlineData("using System;\nusing Microsoft.AspNetCore.Builder;\nusing Microsoft.Extensions.DependencyInjection;\n#if DEBUG\nusing Microsoft.EntityFrameworkCore;\n#endif\nusing App;\n\n" + StartupBody, false)]
    [InlineData("using System;\nusing Microsoft.AspNetCore.Builder;\nusing Microsoft.Extensions.DependencyInjection;\n#if DEBUG\nusing Microsoft.EntityFrameworkCore;\n#endif\nusing App;\n\n" + StartupBody, true)]
    [InlineData("using System;\nusing Microsoft.AspNetCore.Builder;\nusing Microsoft.Extensions.DependencyInjection;\nusing App;\n#if DEBUG\nusing Microsoft.EntityFrameworkCore;\n#endif\n\n" + StartupBody, false)]
    [InlineData("using System;\nusing Microsoft.AspNetCore.Builder;\nusing Microsoft.Extensions.DependencyInjection;\nusing App;\n#if DEBUG\nusing Microsoft.EntityFrameworkCore;\n#endif\n\n" + StartupBody, true)]
    [InlineData("using System;\nusing Microsoft.AspNetCore.Builder;\nusing Microsoft.EntityFrameworkCore;\n#if DEBUG\nusing Microsoft.Extensions.DependencyInjection;\n#endif\nusing App;\n\n" + StartupBody, true)]
    [InlineData("using System;\nusing Microsoft.AspNetCore.Builder;\nusing Microsoft.Extensions.DependencyInjection;\n#if DEBUG\n  using   Microsoft . EntityFrameworkCore ;\n#endif\nusing App;\n\n" + StartupBody, false)]
    [InlineData("using System;\nusing Microsoft.AspNetCore.Builder;\nusing Microsoft.Extensions.DependencyInjection;\n#if DEBUG\nglobal using Microsoft.EntityFrameworkCore;\n#endif\nusing App;\n\n" + StartupBody, false)]
    public async Task RegisterFactoryAsync_WarnsInsteadOfDuplicatingConditionalNamespaceImports(string source, bool defineDebug)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "", preprocessorSymbols: defineDebug ? ["DEBUG"] : null)
            .WithText(SourceText.From(source));
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""", logger: logger.Object);

        Assert.Equal(source, (await updated.GetTextAsync()).ToString());
        var warning = AssertManualWarning(logger,
            """builder.Services.AddDbContextFactory<App.MovieContext>(options => options.UseSqlServer("Movies"));""");
        Assert.Contains("imported conditionally", warning);
        Assert.Contains("Move or replace the conditional 'using ", warning);
        Assert.Contains("CS0105", warning);
        Assert.Contains("lifetime: ServiceLifetime.Scoped", warning);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisterFactoryAsync_AddsNamespaceImportsWhenOnlyConditionalStaticImportsExist(bool defineDebug)
    {
        const string source = "using System;\nusing Microsoft.AspNetCore.Builder;\nusing App;\n#if DEBUG\n" +
            "using static Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions;\n" +
            "using static Microsoft.EntityFrameworkCore.SqlServerExtensions;\n#endif\n\n" + StartupBody;
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "", preprocessorSymbols: defineDebug ? ["DEBUG"] : null)
            .WithText(SourceText.From(source));

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");
        var text = (await updated.GetTextAsync()).ToString();

        Assert.Equal(1, CountOf(text, "using Microsoft.Extensions.DependencyInjection;"));
        Assert.Equal(1, CountOf(text, "using Microsoft.EntityFrameworkCore;"));
        Assert.True(text.IndexOf("using Microsoft.EntityFrameworkCore;", StringComparison.Ordinal) <
            text.IndexOf("#if DEBUG", StringComparison.Ordinal));
        await AssertCompilesAsync(text, defineDebug: false);
        await AssertCompilesAsync(text, defineDebug: true);

        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", """UseSqlServer("Movies")""");
        Assert.Equal(text, (await repeated.GetTextAsync()).ToString());
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RegisterFactoryAsync_UnrelatedUnconditionalStaticImportDoesNotHideConditionalProviderStaticImport(bool defineDebug)
    {
        const string source = "using System;\nusing Microsoft.AspNetCore.Builder;\nusing App;\nusing static System.Math;\n#if DEBUG\n" +
            "using static Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions;\n" +
            "using static Microsoft.EntityFrameworkCore.SqlServerExtensions;\n#endif\n\n" + StartupBody;
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "", preprocessorSymbols: defineDebug ? ["DEBUG"] : null)
            .WithText(SourceText.From(source));

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");
        var text = (await updated.GetTextAsync()).ToString();

        Assert.Equal(1, CountOf(text, "using Microsoft.Extensions.DependencyInjection;"));
        Assert.Equal(1, CountOf(text, "using Microsoft.EntityFrameworkCore;"));
        Assert.Equal(1, CountOf(text, "using static System.Math;"));
        await AssertCompilesAsync(text, defineDebug: false);
        await AssertCompilesAsync(text, defineDebug: true);
    }

    [Fact]
    public async Task RegisterFactoryAsync_KeepsUnconditionalStaticImportsWithoutAddingNamespaces()
    {
        const string source = "using System;\nusing Microsoft.AspNetCore.Builder;\nusing App;\n" +
            "using static Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions;\n" +
            "using static Microsoft.EntityFrameworkCore.SqlServerExtensions;\n\n" + StartupBody;
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "").WithText(SourceText.From(source));

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");
        var text = (await updated.GetTextAsync()).ToString();

        Assert.DoesNotContain("using Microsoft.Extensions.DependencyInjection;", text);
        Assert.DoesNotContain("using Microsoft.EntityFrameworkCore;", text);
        Assert.Contains("AddQuickGridEntityFrameworkAdapter", text);
        await AssertCompilesAsync(text, defineDebug: false);
    }

    [Fact]
    public async Task RegisterFactoryAsync_KeepsLeadingLicenseCommentAboveNewImports()
    {
        const string header = "// Licensed to the .NET Foundation under one or more agreements.\n// The .NET Foundation licenses this file to you under the MIT license.\n";
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "").WithText(SourceText.From(header + QualifiedProgram));

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");
        var text = (await updated.GetTextAsync()).ToString();

        Assert.StartsWith(header, text, StringComparison.Ordinal);
        Assert.Equal(1, CountOf(text, "Licensed to the .NET Foundation"));
        Assert.True(text.IndexOf("using Microsoft.Extensions.DependencyInjection;", StringComparison.Ordinal) > header.Length - 1);
        await AssertCompilesAsync(text, defineDebug: false);

        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", """UseSqlServer("Movies")""");
        Assert.Equal(text, (await repeated.GetTextAsync()).ToString());
    }

    [Theory]
    [InlineData("#define EXTRA\n// header comment\n" + QualifiedProgram, false)]
    [InlineData("#define EXTRA\n#undef OTHER\n// header comment\n" + QualifiedProgram, true)]
    public async Task RegisterFactoryAsync_AddsUnconditionalImportsInValidPosition(string source, bool defineDebug)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "", preprocessorSymbols: defineDebug ? ["DEBUG"] : null)
            .WithText(SourceText.From(source));
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""", logger: logger.Object);
        var text = (await updated.GetTextAsync()).ToString();

        Assert.NotEqual(source, text);
        Assert.DoesNotContain(logger.Invocations, invocation =>
            invocation.Method.Name == nameof(ILogger.Log) && Equals(invocation.Arguments[0], LogLevel.Warning));
        foreach (var directive in new[] { "#define EXTRA", "#undef OTHER", "#if DEBUG", "#endif", "// header comment" })
        {
            Assert.Equal(CountOf(source, directive), CountOf(text, directive));
        }

        if (source.StartsWith("#define", StringComparison.Ordinal))
        {
            Assert.True(text.IndexOf("#define EXTRA", StringComparison.Ordinal) < text.IndexOf("using ", StringComparison.Ordinal));
            if (source.Contains("#undef", StringComparison.Ordinal))
            {
                Assert.True(text.IndexOf("#undef OTHER", StringComparison.Ordinal) < text.IndexOf("using ", StringComparison.Ordinal));
            }
        }

        var root = (await updated.GetSyntaxRootAsync())!;
        Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            invocation.Expression.ToString() == "builder.Services.AddQuickGridEntityFrameworkAdapter");
        Assert.Single(root.DescendantNodes().OfType<InvocationExpressionSyntax>(), invocation =>
            invocation.Expression.ToString().StartsWith("builder.Services.AddDbContextFactory<", StringComparison.Ordinal));
        await AssertCompilesAsync(text, defineDebug: false);
        await AssertCompilesAsync(text, defineDebug: true);

        var repeated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            updated, "App.MovieContext", """UseSqlServer("Movies")""");
        Assert.Equal(text, (await repeated.GetTextAsync()).ToString());
    }

    [Fact]
    public async Task RegisterFactoryAsync_WarnsWhenImportCannotBeAddedOutsideConditionalDirectives()
    {
        using var workspace = new AdhocWorkspace();
        var source = "#if DEBUG\n#define EXTRA\n#endif\n" + QualifiedProgram;
        var document = CreateDocument(workspace, "", preprocessorSymbols: ["DEBUG"]).WithText(SourceText.From(source));
        var logger = new Mock<ILogger<BlazorDbContextFactoryStep>>();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""", logger: logger.Object);

        Assert.Equal(source, (await updated.GetTextAsync()).ToString());
        var warning = AssertManualWarning(logger,
            """builder.Services.AddDbContextFactory<App.MovieContext>(options => options.UseSqlServer("Movies"));""");
        Assert.Contains("Cannot safely add 'using", warning);
    }

    [Fact]
    public async Task RegisterFactoryAsync_DoesNotAddImportsWhenNothingIsGenerated()
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace,
            "builder.Services.AddDbContextFactory<MovieContext>();\nbuilder.Services.AddQuickGridEntityFrameworkAdapter();");
        var source = (await document.GetTextAsync()).ToString();

        var updated = await BlazorDbContextFactoryStep.RegisterFactoryAsync(
            document, "App.MovieContext", """UseSqlServer("Movies")""");

        Assert.Equal(source, (await updated.GetTextAsync()).ToString());
    }

    private const string StartupBody = "var builder = WebApplication.CreateBuilder(args);\nvar app = builder.Build();\n";

    private const string QualifiedProgram =
        "var builder = Microsoft.AspNetCore.Builder.WebApplication.CreateBuilder(args);\nvar app = builder.Build();\n";

    private static int CountOf(string text, string value) => text.Split(value).Length - 1;

    private static async Task AssertCompilesAsync(string text, bool defineDebug)
    {
        using var workspace = new AdhocWorkspace();
        var document = CreateDocument(workspace, "", preprocessorSymbols: defineDebug ? ["DEBUG"] : null)
            .WithText(SourceText.From(text));
        var options = ((CSharpCompilationOptions)document.Project.CompilationOptions!)
            .WithGeneralDiagnosticOption(ReportDiagnostic.Error);
        var compilation = await document.Project.WithCompilationOptions(options).GetCompilationAsync();
        var diagnostics = compilation!.GetDiagnostics();
        Assert.DoesNotContain(diagnostics, diagnostic => diagnostic.Id == "CS0105");
        Assert.Empty(diagnostics.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error));
    }

    private static string AssertManualWarning(Mock<ILogger<BlazorDbContextFactoryStep>> logger, string manualLine)
    {
        var warning = Assert.Single(logger.Invocations, invocation =>
            invocation.Method.Name == nameof(ILogger.Log) && Equals(invocation.Arguments[0], LogLevel.Warning));
        var message = warning.Arguments[2].ToString()!;
        Assert.Contains("Could not safely update Program.cs. Add before builder.Build():", message);
        Assert.Contains(manualLine, message);
        return message;
    }

    private static Document CreateDocument(
        AdhocWorkspace workspace, string registration, string builderName = "builder", string builderMethod = "CreateBuilder",
        string[]? preprocessorSymbols = null)
    {
        var builderArguments = builderMethod == "CreateEmptyBuilder" ? "new WebApplicationOptions { Args = args }" : "args";
        var project = workspace.AddProject(ProjectInfo.Create(ProjectId.CreateNewId(), VersionStamp.Create(),
            "FactoryTests", "FactoryTests", LanguageNames.CSharp,
            compilationOptions: new CSharpCompilationOptions(OutputKind.ConsoleApplication),
            parseOptions: preprocessorSymbols is null ? null : new CSharpParseOptions(preprocessorSymbols: preprocessorSymbols),
            metadataReferences: [CoreLibrary, FrameworkReference.Value]));
        return workspace.AddDocument(project.Id, "Program.cs", SourceText.From($$"""
            using System;
            using Microsoft.AspNetCore.Builder;
            using Microsoft.Extensions.DependencyInjection;
            using App;
            using MovieAlias = App.MovieContext;

            var {{builderName}} = WebApplication.{{builderMethod}}({{builderArguments}});
            {{registration}}
            var app = {{builderName}}.Build();
            """));
    }
}
