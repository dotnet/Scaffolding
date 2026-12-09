// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.DotNet.Scaffolding.Roslyn.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace Microsoft.DotNet.Scaffolding.Roslyn.Tests;

public class CodeServiceTests : IDisposable
{
    private readonly string _directory = Path.Combine(Path.GetTempPath(), nameof(CodeServiceTests), Guid.NewGuid().ToString());

    public CodeServiceTests()
    {
        Directory.CreateDirectory(_directory);
    }

    [Fact]
    public async Task GetAllClassSymbolsAsync_ReferencedSourcesAreOptInAndDefaultScopeIsPreserved()
    {
        var appDirectory = Path.Combine(_directory, "App");
        var libraryDirectory = Path.Combine(_directory, "Library");
        Directory.CreateDirectory(appDirectory);
        Directory.CreateDirectory(libraryDirectory);
        var appPath = Path.Combine(appDirectory, "App.csproj");
        var projectXml = $"<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net{Environment.Version.Major}.0</TargetFramework></PropertyGroup>{{0}}</Project>";
        File.WriteAllText(appPath, string.Format(projectXml,
            "<ItemGroup><ProjectReference Include=\"..\\Library\\Library.csproj\" /></ItemGroup>"));
        File.WriteAllText(Path.Combine(libraryDirectory, "Library.csproj"), string.Format(projectXml, ""));
        File.WriteAllText(Path.Combine(appDirectory, "Controller.cs"), "public class Controller { }");
        var modelPath = Path.Combine(libraryDirectory, "Movie.cs");
        File.WriteAllText(modelPath, "namespace Library { public class Movie { public int Id { get; set; } } }");
        using var service = new CodeService(NullLogger.Instance, appPath);

        var initialWorkspace = Assert.IsType<MSBuildWorkspace>(await service.GetWorkspaceAsync());
        Assert.True(initialWorkspace.LoadMetadataForReferencedProjects);
        Assert.Equal("Controller", Assert.Single(await service.GetAllClassSymbolsAsync()).Name);

        var classes = await service.GetAllClassSymbolsAsync(includeReferencedProjects: true);

        var movie = Assert.Single(classes, symbol => symbol.ToDisplayString() == "Library.Movie");
        Assert.Equal(modelPath, Assert.Single(movie.Locations).SourceTree.FilePath);
        Assert.False(Assert.IsType<MSBuildWorkspace>(await service.GetWorkspaceAsync()).LoadMetadataForReferencedProjects);
        Assert.Equal("Controller", Assert.Single(await service.GetAllClassSymbolsAsync()).Name);
        await service.ReloadWorkspaceAsync();
        Assert.Contains(await service.GetAllClassSymbolsAsync(includeReferencedProjects: true),
            symbol => symbol.ToDisplayString() == "Library.Movie");
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetClassSymbols_ProjectReferences_PreserveScopeAndSourceLocations(bool includeReferencedProjects)
    {
        var coreReference = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
        var models = CSharpCompilation.Create("Models",
            new[] { CSharpSyntaxTree.ParseText("namespace Library { public class Movie { public int Id { get; set; } } }", path: "Movie.cs") },
            new[] { coreReference });
        var data = CSharpCompilation.Create("Data",
            new[] { CSharpSyntaxTree.ParseText("namespace Library { public class MovieContext { public Movie Item { get; set; } } }", path: "MovieContext.cs") },
            new MetadataReference[] { coreReference, models.ToMetadataReference() });
        var app = CSharpCompilation.Create("App",
            new[] { CSharpSyntaxTree.ParseText("public class Movie { } public partial class Controller { } public partial class Controller { }") },
            new MetadataReference[] { coreReference, data.ToMetadataReference(), models.ToMetadataReference() });

        var symbols = CodeService.GetClassSymbols(app, includeReferencedProjects);

        Assert.Equal(new[] { "Movie", "Controller" }, symbols.Take(2).Select(symbol => symbol.Name));
        Assert.DoesNotContain(symbols, symbol => symbol.Name == "Object");
        if (includeReferencedProjects)
        {
            Assert.Equal(4, symbols.Count);
            var movie = Assert.Single(symbols, symbol => symbol.ToDisplayString() == "Library.Movie");
            Assert.Equal("Movie.cs", Assert.Single(movie.Locations).SourceTree.FilePath);
            Assert.Equal(SpecialType.System_Int32,
                Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(((INamedTypeSymbol)movie).GetMembers("Id"))).Type.SpecialType);
            var context = Assert.Single(symbols, symbol => symbol.Name == "MovieContext");
            Assert.Equal("MovieContext.cs", Assert.Single(context.Locations).SourceTree.FilePath);
        }
        else
        {
            Assert.Equal(2, symbols.Count);
        }
    }

    [Fact]
    public async Task TryApplyChanges_FallbackWorkspace_PersistsLazySyntaxChanges()
    {
        var filePath = Path.Combine(_directory, "ApplicationDbContext.cs");
        File.WriteAllText(filePath, "public class ApplicationDbContext { }");
        // A missing project forces the source-file-backed fallback workspace.
        using var service = new CodeService(NullLogger.Instance, Path.Combine(_directory, "Missing.csproj"));
        var workspace = await service.GetWorkspaceAsync();
        Assert.IsType<AdhocWorkspace>(workspace);
        var document = Assert.Single(Assert.Single(workspace.CurrentSolution.Projects).Documents);
        const string changedSource = "public class ApplicationDbContext { public object Movie { get; set; } }";
        var updatedDocument = document.WithSyntaxRoot(SyntaxFactory.ParseCompilationUnit(changedSource));
        Assert.False(updatedDocument.TryGetText(out _));

        var result = service.TryApplyChanges(updatedDocument.Project.Solution);

        Assert.True(result);
        Assert.Equal(changedSource, File.ReadAllText(filePath));
        Assert.Equal(changedSource, (await workspace.CurrentSolution.GetDocument(document.Id).GetTextAsync()).ToString());
    }

    [Fact]
    public async Task TryApplyChanges_FallbackWorkspace_PropagatesException_WhenWriteFails()
    {
        var filePath = Path.Combine(_directory, "ApplicationDbContext.cs");
        const string originalSource = "public class ApplicationDbContext { }";
        File.WriteAllText(filePath, originalSource);
        using var service = new CodeService(NullLogger.Instance, Path.Combine(_directory, "Missing.csproj"));
        var workspace = await service.GetWorkspaceAsync();
        Assert.IsType<AdhocWorkspace>(workspace);
        var document = Assert.Single(Assert.Single(workspace.CurrentSolution.Projects).Documents);
        var updatedDocument = document.WithSyntaxRoot(SyntaxFactory.ParseCompilationUnit(
            "public class ApplicationDbContext { public object Movie { get; set; } }"));
        Assert.False(updatedDocument.TryGetText(out _));

        File.Delete(filePath);
        Directory.CreateDirectory(filePath);

        var exception = Assert.ThrowsAny<Exception>(() => service.TryApplyChanges(updatedDocument.Project.Solution));

        Assert.True(exception is IOException or UnauthorizedAccessException, exception.ToString());
        Assert.Equal(originalSource, (await workspace.CurrentSolution.GetDocument(document.Id).GetTextAsync()).ToString());
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }
}
