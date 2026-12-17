// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Reflection;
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
    private readonly string _directory = Path.Combine(AppContext.BaseDirectory, nameof(CodeServiceTests), Guid.NewGuid().ToString());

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
    public async Task GetAllClassSymbolsAsync_FallbackWorkspace_UsesRestoredPackageReferencesForValidation()
    {
        var packageDirectory = Path.Combine(_directory, "packages", "test.ef", "1.0.0");
        Directory.CreateDirectory(packageDirectory);
        var referencePath = Path.Combine(packageDirectory, "Test.Ef.dll");
        var package = CSharpCompilation.Create("Test.Ef",
            new[] { CSharpSyntaxTree.ParseText("""
                namespace Microsoft.EntityFrameworkCore
                {
                    public class DbContext { }
                    public class DbSet<T> { }
                }
                """) },
            new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) },
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        var emitResult = package.Emit(referencePath);
        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
        var objDirectory = Path.Combine(_directory, "obj");
        Directory.CreateDirectory(objDirectory);
        File.WriteAllText(Path.Combine(objDirectory, "project.assets.json"), $$"""
            {
                "targets": {
                    "net10.0/win-x64": {},
                    "net11.0": {},
                    "net10.0": {
                        "Test.Ef/1.0.0": { "compile": { "Test.Ef.dll": {} } }
                    }
                },
                "libraries": { "Test.Ef/1.0.0": { "type": "package", "path": "test.ef/1.0.0" } },
                "packageFolders": { {{JsonSerializer.Serialize(Path.Combine(_directory, "packages"))}}: {} }
            }
            """);
        File.WriteAllText(Path.Combine(_directory, "Context.cs"), """
            using Microsoft.EntityFrameworkCore;
            public class Product { public int Id { get; set; } }
            public class Context : DbContext { public DbSet<Product> Products { get; set; } }
            """);
        using var service = new CodeService(NullLogger.Instance, Path.Combine(_directory, "Missing.csproj"));

        var classes = await service.GetAllClassSymbolsAsync(includeReferencedProjects: true);
        var workspace = Assert.IsType<AdhocWorkspace>(await service.GetWorkspaceAsync());
        var compilation = await Assert.Single(workspace.CurrentSolution.Projects).GetCompilationAsync();
        Assert.NotNull(compilation);
        var context = Assert.IsAssignableFrom<INamedTypeSymbol>(Assert.Single(classes, symbol => symbol.Name == "Context"));

        Assert.True(SymbolEqualityComparer.Default.Equals(
            compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.DbContext"), context.BaseType));
        var products = Assert.IsAssignableFrom<IPropertySymbol>(Assert.Single(context.GetMembers("Products")));
        Assert.True(SymbolEqualityComparer.Default.Equals(
            compilation.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.DbSet`1"),
            Assert.IsAssignableFrom<INamedTypeSymbol>(products.Type).OriginalDefinition));
        Assert.Equal(SpecialType.System_Int32,
            Assert.IsAssignableFrom<IPropertySymbol>(
                Assert.Single(compilation.GetTypeByMetadataName("Product")!.GetMembers("Id"))).Type.SpecialType);
        Assert.DoesNotContain(classes, symbol => symbol.Name == "DbContext");
    }

    [Fact]
    public async Task TryApplyChanges_FallbackWorkspace_PersistsLazySyntaxChanges()
    {
        var filePath = Path.Combine(_directory, "ApplicationDbContext.cs");
        File.WriteAllText(filePath, "public class ApplicationDbContext { }");
        using var service = await CreateFallbackServiceAsync();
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
        using var service = await CreateFallbackServiceAsync();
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

    [Fact]
    public async Task GetWorkspaceAsync_FallbackWorkspace_ReportsProjectResolutionFailure()
    {
        using var service = new CodeService(NullLogger.Instance, Path.Combine(_directory, "Missing.csproj"));

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(() => service.GetWorkspaceAsync());

        Assert.Contains("Missing.csproj", exception.Message);
        Assert.Contains("MSB1009", exception.Message);
    }

    private async Task<CodeService> CreateFallbackServiceAsync()
    {
        // Persistence needs compiler inputs, not an SDK restore or a second framework-resolution
        // test. Supply a minimal MSBuild compiler-input project and invoke the production factory.
        var projectPath = Path.Combine(_directory, "Test.csproj");
        File.WriteAllText(projectPath, """
            <Project>
              <ItemGroup>
                <Compile Include="*.cs" />
              </ItemGroup>
              <Target Name="Compile">
                <ItemGroup>
                  <CscCommandLineArgs Include="/target:library;@(Compile)" />
                </ItemGroup>
              </Target>
            </Project>
            """);
        var service = new CodeService(NullLogger.Instance, projectPath);
        var factory = typeof(CodeService).GetMethod("BuildFallbackWorkspaceAsync", BindingFlags.Instance | BindingFlags.NonPublic);
        var workspace = await (Task<AdhocWorkspace>)factory.Invoke(service, null);
        typeof(CodeService).GetField("_fallbackWorkspace", BindingFlags.Instance | BindingFlags.NonPublic).SetValue(service, workspace);
        return service;
    }

    public void Dispose()
    {
        Directory.Delete(_directory, recursive: true);
    }
}
