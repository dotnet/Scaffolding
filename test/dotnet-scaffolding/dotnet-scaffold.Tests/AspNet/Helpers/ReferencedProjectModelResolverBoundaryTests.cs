// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Security.Cryptography;
using System.Threading.Tasks;
using Microsoft.Build.Exceptions;
using Microsoft.Build.Locator;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Scaffolding.Internal.Telemetry;
using Microsoft.DotNet.Scaffolding.Roslyn.Services;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;
using Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using ProjectInfo = Microsoft.DotNet.Tools.Scaffold.AspNet.Common.ProjectInfo;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Helpers;

public class ReferencedProjectModelResolverBoundaryTests
{
    public ReferencedProjectModelResolverBoundaryTests()
    {
        if (!MSBuildLocator.IsRegistered)
        {
            MSBuildLocator.RegisterDefaults();
        }
    }

    [Fact]
    public async Task ReferenceGate_InvalidEvaluationPropagates()
    {
        await WithProject("<Project>", async path =>
            Assert.IsType<InvalidProjectFileException>(await Record.ExceptionAsync(() =>
                ValidateRazorPagesStep.ResolveReferencedProjectsAsync(path, null, "NewContext", NullLogger.Instance))));
    }

    [Theory]
    [InlineData("net10.0", 1)]
    [InlineData("net11.0", 0)]
    public async Task ReferenceGate_EvaluatesSelectedTargetFramework(string framework, int expectedLoads)
    {
        await WithProject("<Project><PropertyGroup><TargetFrameworks>net10.0;net11.0</TargetFrameworks></PropertyGroup><ItemGroup Condition=\"'$(TargetFramework)' == 'net10.0'\"><ProjectReference Include=\"Data.csproj\" /></ItemGroup></Project>", async path =>
        {
            using var workspace = new AdhocWorkspace();
            var web = workspace.AddProject("Web", LanguageNames.CSharp);
            var loads = 0;
            var result = await ValidateRazorPagesStep.ResolveReferencedProjectsAsync(path, null, "NewContext", NullLogger.Instance,
                loadProject: _ => { loads++; return Task.FromResult(web); }, targetFramework: framework);
            Assert.Equal(expectedLoads, loads);
            Assert.Equal(ReferencedProjectLookupStatus.NotFound, result.Context.Status);
        });
    }

    [Theory]
    [InlineData(null)]
    [InlineData("Product")]
    public async Task Resolve_NullCompilationThrowsForModelAndContextOnly(string? model)
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("Unsupported", "UnsupportedLanguage");
        Assert.Null(await project.GetCompilationAsync());
        await Assert.ThrowsAsync<InvalidOperationException>(() => ReferencedProjectModelResolver.ResolveAsync(
            "unused", model, "StoreContext", NullLogger.Instance, loadProject: _ => Task.FromResult(project)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Resolve_AliasOnlyModelAndContextDoNotCauseFalseAmbiguity(bool includeGlobal)
    {
        using var workspace = new AdhocWorkspace();
        var solution = workspace.CurrentSolution;
        var visible = solution.AddProject("Visible", "Visible", LanguageNames.CSharp)
            .AddDocument("Visible.cs", Source("Visible")).Project;
        var aliased = visible.Solution.AddProject("Aliased", "Aliased", LanguageNames.CSharp)
            .AddDocument("Aliased.cs", Source("Aliased")).Project;
        var web = aliased.Solution.AddProject("Web", "Web", LanguageNames.CSharp)
            .AddProjectReference(new ProjectReference(visible.Id))
            .AddProjectReference(new ProjectReference(aliased.Id, aliases: includeGlobal ? ["other", "global"] : ["other"]));
        var result = await ReferencedProjectModelResolver.ResolveAsync("unused", "Product", "StoreContext", NullLogger.Instance,
            loadProject: _ => Task.FromResult(web));
        var expected = includeGlobal ? ReferencedProjectLookupStatus.Ambiguous : ReferencedProjectLookupStatus.Found;
        Assert.Equal(expected, result.Model.Status);
        Assert.Equal(expected, result.Context.Status);
        if (!includeGlobal)
        {
            Assert.Equal("Visible.Product", result.Model.Symbol!.ToDisplayString());
            Assert.Equal("Visible.StoreContext", result.Context.Symbol!.ToDisplayString());
            Assert.Empty(await ReferencedProjectModelResolver.FindMatchesAsync(web, "Aliased.Product"));
            var aliasOnly = web.RemoveProjectReference(web.ProjectReferences.Single(r => r.ProjectId == visible.Id));
            var missing = await ReferencedProjectModelResolver.ResolveAsync("unused", "Product", "StoreContext", NullLogger.Instance,
                loadProject: _ => Task.FromResult(aliasOnly));
            Assert.Equal(ReferencedProjectLookupStatus.NotFound, missing.Model.Status);
            Assert.Equal(ReferencedProjectLookupStatus.NotFound, missing.Context.Status);
        }
    }

    [Fact]
    public async Task Resolve_ActualWorkspaceFailureRejectsOtherwiseDiscoverableCandidate()
    {
        using var workspace = MSBuildWorkspace.Create();
        var library = workspace.CurrentSolution.AddProject("Library", "Library", LanguageNames.CSharp)
            .AddDocument("Product.cs", Source("Library")).Project;
        var web = library.Solution.AddProject("Web", "Web", LanguageNames.CSharp)
            .AddProjectReference(new ProjectReference(library.Id));
        Assert.Single(await ReferencedProjectModelResolver.FindMatchesAsync(web, "Product"));
        var raiseDiagnostic = typeof(Workspace).GetMethod("OnWorkspaceFailed", BindingFlags.Instance | BindingFlags.NonPublic,
            null, [typeof(WorkspaceDiagnostic)], null)!;
        Assert.NotNull(raiseDiagnostic);
        var error = await Assert.ThrowsAsync<InvalidOperationException>(() => ReferencedProjectModelResolver.ResolveWorkspaceAsync(
            workspace, _ =>
            {
                raiseDiagnostic.Invoke(workspace, [new WorkspaceDiagnostic(WorkspaceDiagnosticKind.Failure, "Broken referenced project")]);
                return Task.FromResult(web);
            }, "Product", "StoreContext", NullLogger.Instance));
        Assert.Contains("Broken referenced project", error.Message);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_OperationalLookupFailureStopsWithoutMutation(bool evaluationFailure)
    {
        await WithProject("<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"Data.csproj\" /></ItemGroup></Project>", async path =>
        {
            var sourcePath = Path.Combine(Path.GetDirectoryName(path)!, "Product.cs");
            File.WriteAllText(sourcePath, "public class Product { public int Id { get; set; } }");
            var logger = new BoundaryLogger();
            using var codeService = new CodeService(NullLogger.Instance, path);
            var info = new ProjectInfo(path) { CodeService = codeService };
            if (evaluationFailure)
            {
                File.WriteAllText(path, "<Project><Import Project=\"missing.props\" /></Project>");
            }
            var before = Directory.GetFiles(Path.GetDirectoryName(path)!).ToDictionary(file => file, file => SHA256.HashData(File.ReadAllBytes(file)));
            var compilation = CSharpCompilation.Create("Web", [CSharpSyntaxTree.ParseText(File.ReadAllText(sourcePath))],
                [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)]);
            var localModel = compilation.GetTypeByMetadataName("Product")!;
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(fs => fs.FileExists(path)).Returns(true);
            var loads = 0;
            var step = new ValidateRazorPagesStep(fileSystem.Object, logger, Mock.Of<ITelemetryService>())
            {
                Project = path, Model = "Product", DataContext = "NewContext", Page = "CRUD",
                LoadLocalProject = (_, _) => Task.FromResult((info, (IEnumerable<ISymbol>)new ISymbol[] { localModel })),
                LoadReferencedProject = _ => { loads++; throw new IOException("Workspace load failed"); }
            };
            var context = new ScaffolderContext(Mock.Of<IScaffolder>());
            Assert.False(await step.ExecuteAsync(context));
            Assert.Equal(evaluationFailure ? 0 : 1, loads);
            Assert.Single(logger.Exceptions);
            Assert.Contains(logger.Messages, message => message.Contains(path));
            Assert.DoesNotContain(context.Properties.Keys, key => key is "RazorPageModel" or "DbContextProperties" or "BaseProjectPath" or "CodeModifierProperties");
            Assert.Equal(before.Keys.OrderBy(x => x), Directory.GetFiles(Path.GetDirectoryName(path)!).OrderBy(x => x));
            foreach (var file in before)
            {
                Assert.Equal(file.Value, SHA256.HashData(File.ReadAllBytes(file.Key)));
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_CancellationAndProgrammingErrorsPropagate(bool cancellation)
    {
        await WithProject("<Project><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup><ItemGroup><ProjectReference Include=\"Data.csproj\" /></ItemGroup></Project>", async path =>
        {
            var logger = new BoundaryLogger();
            using var codeService = new CodeService(NullLogger.Instance, path);
            var info = new ProjectInfo(path) { CodeService = codeService };
            var fileSystem = new Mock<IFileSystem>();
            fileSystem.Setup(fs => fs.FileExists(path)).Returns(true);
            Exception error = cancellation ? new OperationCanceledException() : new NullReferenceException("Programming error");
            var step = new ValidateRazorPagesStep(fileSystem.Object, logger, Mock.Of<ITelemetryService>())
            {
                Project = path, Model = "Product", DataContext = "NewContext", Page = "CRUD",
                LoadLocalProject = (_, _) => Task.FromResult((info, (IEnumerable<ISymbol>)Array.Empty<INamedTypeSymbol>())),
                LoadReferencedProject = _ => throw error
            };
            var context = new ScaffolderContext(Mock.Of<IScaffolder>());
            Assert.Same(error, await Assert.ThrowsAnyAsync<Exception>(() => step.ExecuteAsync(context)));
            Assert.Empty(logger.Exceptions);
            Assert.DoesNotContain("RazorPageModel", context.Properties.Keys);
        });
    }

    private sealed class BoundaryLogger : ILogger<ValidateRazorPagesStep>
    {
        internal List<Exception> Exceptions { get; } = [];
        internal List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel level) => true;
        public void Log<TState>(LogLevel level, EventId id, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
        {
            if (level == LogLevel.Error)
            {
                Messages.Add(formatter(state, exception));
                if (exception is not null) Exceptions.Add(exception);
            }
        }
    }

    private static string Source(string ns) => "namespace Microsoft.EntityFrameworkCore { public class DbContext {} } namespace " + ns +
        " { public class Product {} public class StoreContext : Microsoft.EntityFrameworkCore.DbContext {} }";

    private static async Task WithProject(string contents, Func<string, Task> test)
    {
        var directory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var path = Path.Combine(directory, "Web.csproj");
            File.WriteAllText(path, contents);
            await test(path);
        }
        finally
        {
            Directory.Delete(directory, true);
        }
    }
}
