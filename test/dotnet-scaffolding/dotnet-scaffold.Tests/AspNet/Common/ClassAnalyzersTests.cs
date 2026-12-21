// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Roslyn.Services;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Common;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Common;

public class ClassAnalyzersTests
{
    private readonly Mock<ILogger> _mockLogger;

    public ClassAnalyzersTests()
    {
        _mockLogger = new Mock<ILogger>();
    }

    [Theory]
    [InlineData(false, false, false, true)]
    [InlineData(true, false, false, false)]
    [InlineData(false, true, false, false)]
    [InlineData(true, false, true, false)]
    public async Task CanCreateDbContextAsync_Fallback_RequiresVerifiedAbsenceOfProjectReferences(
        bool hasReference, bool invalidImport, bool multiTarget, bool expected)
    {
        string directory = Path.Combine(Path.GetTempPath(), nameof(ClassAnalyzersTests), Guid.NewGuid().ToString());
        string appDirectory = Path.Combine(directory, "App");
        Directory.CreateDirectory(appDirectory);
        try
        {
            string projectPath = Path.Combine(appDirectory, "App.csproj");
            File.WriteAllText(Path.Combine(appDirectory, "Product.cs"),
                "public class Product { public int Id { get; set; } }");
            using var service = new CodeService(_mockLogger.Object, projectPath);
            // A missing project forces fallback discovery, which remains cached during evaluation below.
            var classes = await service.GetAllClassSymbolsAsync(includeReferencedProjects: true);
            Assert.IsType<AdhocWorkspace>(await service.GetWorkspaceAsync());
            Assert.Equal("Product", Assert.Single(classes).Name);

            File.WriteAllText(Path.Combine(appDirectory, "References.props"), hasReference
                ? $"""
                    <Project><ItemGroup><ProjectReference Include="..\Library\Library.csproj"
                      Condition="{(multiTarget ? "'$(TargetFramework)' == 'net10.0'" : "true")}" /></ItemGroup></Project>
                    """
                : "<Project />");
            File.WriteAllText(projectPath, invalidImport
                ? """<Project><Import Project="Missing.props" /></Project>"""
                : $"""
                    <Project>
                      {(multiTarget ? "<PropertyGroup><TargetFrameworks>net9.0;net10.0</TargetFrameworks></PropertyGroup>" : "")}
                      <Import Project="References.props" />
                    </Project>
                    """);

            Assert.Equal(expected, await ClassAnalyzers.CanCreateDbContextAsync(
                service, projectPath, "StoreContext", _mockLogger.Object));
            if (!expected)
            {
                Assert.Contains(_mockLogger.Invocations, invocation =>
                    invocation.Method.Name == nameof(ILogger.Log) &&
                    Equals(invocation.Arguments[0], LogLevel.Error) &&
                    invocation.Arguments[2].ToString()!.Contains("Cannot create DbContext 'StoreContext'", StringComparison.Ordinal));
            }
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [Theory]
    [InlineData("public", false, true)]
    [InlineData("internal", false, false)]
    [InlineData("public", true, false)]
    public void TryResolveClass_ValidatesReferencedAccessibilityAndAmbiguity(string accessibility, bool ambiguous, bool expected)
    {
        var library = CreateCompilation($"namespace Library {{ {accessibility} class Product {{ public int Id {{ get; set; }} }} }}")
            .WithAssemblyName("Library");
        var other = CreateCompilation("namespace Other { public class Product { public int Id { get; set; } } }")
            .WithAssemblyName("Other");
        var consumer = CreateCompilation("public class Controller { }").WithAssemblyName("App")
            .AddReferences(library.ToMetadataReference(), other.ToMetadataReference());
        var classes = new List<ISymbol> { library.GetTypeByMetadataName("Library.Product")! };
        if (ambiguous)
        {
            classes.Add(other.GetTypeByMetadataName("Other.Product")!);
        }

        Assert.Equal(expected, ClassAnalyzers.TryResolveClass(classes, "Product", consumer, _mockLogger.Object, out _));
        if (ambiguous)
        {
            Assert.True(ClassAnalyzers.TryResolveClass(classes, "Library.Product", consumer, _mockLogger.Object, out _));
        }
        var local = CreateCompilation("namespace App { public class Product { } }").WithAssemblyName("App")
            .AddReferences(library.ToMetadataReference(), other.ToMetadataReference());
        classes.Add(local.GetTypeByMetadataName("App.Product")!);
        Assert.True(ClassAnalyzers.TryResolveClass(classes, "Product", local, _mockLogger.Object, out var selected));
        Assert.Equal("App.Product", selected!.ToDisplayString());
    }

    [Theory]
    [InlineData("Product", false)]
    [InlineData("Library.Product", false)]
    [InlineData("Product", true)]
    [InlineData("Library.Product", true)]
    public void TryResolveClass_IgnoresInaccessibleReferencedMatches(string name, bool sameQualifiedName)
    {
        var library = CreateCompilation("namespace Library { public class Product { public int Id { get; set; } } }")
            .WithAssemblyName("Library");
        var otherNamespace = sameQualifiedName ? "Library" : "Other";
        var other = CreateCompilation($"namespace {otherNamespace} {{ internal class Product {{ }} }}").WithAssemblyName("Other");
        var consumer = CreateCompilation("public class Controller { }").WithAssemblyName("App")
            .AddReferences(library.ToMetadataReference(), other.ToMetadataReference());
        ISymbol[] classes =
        {
            other.GetTypeByMetadataName($"{otherNamespace}.Product")!,
            library.GetTypeByMetadataName("Library.Product")!
        };

        Assert.True(ClassAnalyzers.TryResolveClass(classes, name, consumer, _mockLogger.Object, out var selected));
        Assert.Equal("Library.Product", selected!.ToDisplayString());
        Assert.NotNull(ClassAnalyzers.GetValidatedModelInfo(selected, name, _mockLogger.Object, consumer));
    }

    [Theory]
    [InlineData("private string Secret { get; set; }", false, true)]
    [InlineData("public static string Shared { get; set; }", false, true)]
    [InlineData("public string Name { private get; set; }", false, true)]
    [InlineData("private string Secret { get; set; }", true, false)]
    [InlineData("public static string Shared { get; set; }", true, false)]
    public void GetValidatedModelInfo_ValidatesOnlyPropertiesUsedByTheScaffolder(
        string member, bool validateAllProperties, bool expected)
    {
        var library = CreateCompilation(
            $"namespace Library {{ public class Product {{ public int Id {{ get; set; }} {member} }} }}")
            .WithAssemblyName("Library");
        var consumer = CreateCompilation("public class Controller { }").WithAssemblyName("App")
            .AddReferences(library.ToMetadataReference());

        var result = ClassAnalyzers.GetValidatedModelInfo(
            library.GetTypeByMetadataName("Library.Product"), "Product", _mockLogger.Object, consumer, validateAllProperties);

        Assert.Equal(expected, result is not null);
    }

    [Fact]
    public void GetValidatedModelInfo_EscapedNamespace_UsesMetadataName()
    {
        var library = CreateCompilation("""
            namespace @event
            {
                public class Product { public int Id { get; set; } }
            }
            """).WithAssemblyName("Library");
        var consumer = CreateCompilation("").WithAssemblyName("App").AddReferences(library.ToMetadataReference());
        var symbol = library.GetTypeByMetadataName("event.Product")!;

        var info = ClassAnalyzers.GetValidatedModelInfo(symbol, "Product", _mockLogger.Object, consumer);

        Assert.NotNull(info);
        Assert.Equal("event.Product", info.ModelMetadataName);
        Assert.Equal(symbol.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat), info.ModelTypeReference);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    public void GetValidatedModelInfo_ValidatesSelectedKeyInsteadOfHiddenBaseKey(bool validateAllProperties, bool expected)
    {
        var library = CreateCompilation("""
            namespace Library
            {
                public class BaseProduct { protected int Id { get; set; } }
                public class Product : BaseProduct { public new int Id { get; set; } }
            }
            """).WithAssemblyName("Library");
        var consumer = CreateCompilation("").WithAssemblyName("App").AddReferences(library.ToMetadataReference());

        var info = ClassAnalyzers.GetValidatedModelInfo(
            library.GetTypeByMetadataName("Library.Product"), "Product", _mockLogger.Object, consumer, validateAllProperties);

        Assert.Equal(expected, info is not null);
    }

    [Theory]
    [InlineData("public DbSet<Product> Products { get; set; }", true)]
    [InlineData("public DbSet<Product> HiddenProducts { private get; set; } public DbSet<Product> Products { get; set; }", true)]
    [InlineData("public DbSet<Product> Products { private get; set; }", false)]
    [InlineData("internal DbSet<Product> Products { get; set; }", false)]
    [InlineData("public static DbSet<Product> Products { get; set; }", false)]
    [InlineData("private int Product;", false)]
    [InlineData("", true)]
    public void ValidateControllerTypes_RequiresReadableDbSet(string member, bool expected)
    {
        var library = CSharpCompilation.Create("Library", new[] { CSharpSyntaxTree.ParseText($$"""
            namespace Microsoft.EntityFrameworkCore { public class DbContext { } public class DbSet<T> { } }
            namespace Library {
                using Microsoft.EntityFrameworkCore;
                public class Product { public int Id { get; set; } }
                public class BaseContext : DbContext { {{member}} }
                public class Context : BaseContext { }
            }
            """) }, new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) });
        var consumer = CSharpCompilation.Create("App", references: library.References.Append(library.ToMetadataReference()));
        var info = new DbContextInfo();

        Assert.Equal(expected, ClassAnalyzers.ValidateControllerTypes(
            library.GetTypeByMetadataName("Library.Product")!, library.GetTypeByMetadataName("Library.Context")!,
            consumer, info, _mockLogger.Object));
        if (expected)
        {
            Assert.Equal(member.Length == 0 ? "Product" : "Products", info.EntitySetVariableName);
            Assert.Equal(member.Length == 0, info.NewDbSetStatement is not null);
        }
    }

    [Fact]
    public void ValidateControllerTypes_RejectsNonEfContext()
    {
        var compilation = CreateCompilation("public class Product { public int Id { get; set; } } public class Context { }");
        Assert.False(ClassAnalyzers.ValidateControllerTypes(
            compilation.GetTypeByMetadataName("Product")!, compilation.GetTypeByMetadataName("Context")!,
            compilation, new DbContextInfo(), _mockLogger.Object));
    }

    [Theory]
    [InlineData("private new DbSet<Product> Products { get; set; }", true)]
    [InlineData("private new int Products;", true)]
    [InlineData("public new DbSet<Product> Products { private get; set; }", false)]
    public void ValidateControllerTypes_OnlyAccessibleMembersHideInheritedDbSet(string member, bool expected)
    {
        var library = CreateCompilation($$"""
            namespace Microsoft.EntityFrameworkCore { public class DbContext { } public class DbSet<T> { } }
            namespace Library
            {
                using Microsoft.EntityFrameworkCore;
                public class Product { public int Id { get; set; } }
                public class BaseContext : DbContext { public DbSet<Product> Products { get; set; } }
                public class Context : BaseContext { {{member}} }
            }
            """).WithAssemblyName("Library");
        var consumer = CreateCompilation("").WithAssemblyName("App").AddReferences(library.ToMetadataReference());
        var info = new DbContextInfo();

        Assert.Equal(expected, ClassAnalyzers.ValidateControllerTypes(
            library.GetTypeByMetadataName("Library.Product")!, library.GetTypeByMetadataName("Library.Context")!,
            consumer, info, _mockLogger.Object));
        if (expected)
        {
            Assert.Equal("Products", info.EntitySetVariableName);
            Assert.Null(info.NewDbSetStatement);
        }
    }

    [Theory]
    [InlineData(true, "public int Id { private get; set; }")]
    [InlineData(false, "public int Id { private get; set; }")]
    [InlineData(false, "public static int Id { get; set; }")]
    public void GetValidatedModelInfo_RejectsModelWithUnreadableKey(bool validateAllProperties, string key)
    {
        var library = CreateCompilation($"namespace Library {{ public class Product {{ {key} }} }}")
            .WithAssemblyName("Library");
        var consumer = CreateCompilation("public class Controller { }").WithAssemblyName("App")
            .AddReferences(library.ToMetadataReference());
        Assert.Null(ClassAnalyzers.GetValidatedModelInfo(
            library.GetTypeByMetadataName("Library.Product"), "Product", _mockLogger.Object, consumer, validateAllProperties));
    }

    [Theory]
    [InlineData("Product", "App.Product")]
    [InlineData("product", "App.Product")]
    [InlineData("Library.Product", "Library.Product")]
    [InlineData("library.product", "Library.Product")]
    [InlineData("Missing.Product", null)]
    public void TryResolveClass_QualifiedNamesDisambiguateWithoutChangingSimpleNameOrder(string name, string? expected)
    {
        var compilation = CreateCompilation(
            "namespace App { public class Product { } } namespace Library { public class Product { } }");
        ISymbol[] classes =
        {
            compilation.GetTypeByMetadataName("App.Product")!,
            compilation.GetTypeByMetadataName("Library.Product")!
        };

        Assert.True(ClassAnalyzers.TryResolveClass(classes, name, compilation, _mockLogger.Object, out var result));

        Assert.Equal(expected, result?.ToDisplayString());
    }

    [Fact]
    public void GetDbContextInfo_WithExistingDbContext_ReturnsCorrectInfo()
    {
        // Arrange
        string code = @"
using Microsoft.EntityFrameworkCore;
namespace TestNamespace
{
    public class TestDbContext : DbContext
    {
        public DbSet<Product> Products { get; set; }
    }

    public class Product
    {
        public int Id { get; set; }
        public string Name { get; set; }
    }
}";
        CSharpCompilation compilation = CreateCompilation(code);
        INamedTypeSymbol dbContextSymbol = GetTypeSymbol(compilation, "TestDbContext");
        ModelInfo modelInfo = new ModelInfo
        {
            ModelTypeName = "Product",
            ModelFullName = "TestNamespace.Product"
        };

        // Act
        DbContextInfo result = ClassAnalyzers.GetDbContextInfo(
            "TestProject.csproj",
            dbContextSymbol,
            "TestDbContext",
            "SqlServer",
            modelInfo);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("TestDbContext", result.DbContextClassName);
        Assert.Equal("TestNamespace", result.DbContextNamespace);
        Assert.True(result.EfScenario);
        Assert.Equal("SqlServer", result.DatabaseProvider);
        Assert.NotNull(result.DbContextClassPath);
    }

    [Fact]
    public void GetDbContextInfo_WithNewDbContext_ReturnsCorrectInfo()
    {
        // Arrange
        string projectPath = "TestProject.csproj";
        ModelInfo modelInfo = new ModelInfo
        {
            ModelTypeName = "Product",
            ModelFullName = "TestNamespace.Product"
        };

        // Act
        DbContextInfo result = ClassAnalyzers.GetDbContextInfo(
            projectPath,
            null,
            "NewDbContext",
            "SqlServer",
            modelInfo);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("NewDbContext", result.DbContextClassName);
        Assert.Equal("SqlServer", result.DatabaseProvider);
        Assert.True(result.EfScenario);
        Assert.Equal("Product", result.EntitySetVariableName);
        Assert.Contains("public DbSet<TestNamespace.Product> Product", result.NewDbSetStatement);
    }

    [Fact]
    public void GetDbContextInfo_WithGlobalNamespace_SetsNamespaceToEmpty()
    {
        // Arrange
        string code = @"
using Microsoft.EntityFrameworkCore;
public class TestDbContext : DbContext
{
}";
        CSharpCompilation compilation = CreateCompilation(code);
        INamedTypeSymbol dbContextSymbol = GetTypeSymbol(compilation, "TestDbContext");

        // Act
        DbContextInfo result = ClassAnalyzers.GetDbContextInfo(
            "TestProject.csproj",
            dbContextSymbol,
            "TestDbContext",
            "SqlServer");

        // Assert
        Assert.NotNull(result);
        Assert.Equal(string.Empty, result.DbContextNamespace);
    }

    [Fact]
    public void GetIdentityDbContextInfo_WithExistingDbContext_ReturnsCorrectInfo()
    {
        // Arrange
        string code = @"
using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
namespace TestNamespace
{
    public class ApplicationDbContext : IdentityDbContext
    {
    }
}";
        CSharpCompilation compilation = CreateCompilation(code);
        INamedTypeSymbol dbContextSymbol = GetTypeSymbol(compilation, "ApplicationDbContext");

        // Act
        DbContextInfo result = ClassAnalyzers.GetIdentityDbContextInfo(
            "TestProject.csproj",
            dbContextSymbol,
            "ApplicationDbContext",
            "SqlServer");

        // Assert
        Assert.NotNull(result);
        Assert.Equal("ApplicationDbContext", result.DbContextClassName);
        Assert.Equal("TestNamespace", result.DbContextNamespace);
        Assert.True(result.EfScenario);
        Assert.Equal("SqlServer", result.DatabaseProvider);
        Assert.Equal(string.Empty, result.EntitySetVariableName);
        Assert.Null(result.NewDbSetStatement);
    }

    [Fact]
    public void GetIdentityDbContextInfo_WithNewDbContext_ReturnsCorrectInfo()
    {
        // Arrange
        string projectPath = Path.Combine("path", "to", "TestProject.csproj");

        // Act
        DbContextInfo result = ClassAnalyzers.GetIdentityDbContextInfo(
            projectPath,
            null,
            "NewIdentityDbContext",
            "SqlServer");

        // Assert
        Assert.NotNull(result);
        Assert.Equal("NewIdentityDbContext", result.DbContextClassName);
        Assert.Equal("TestProject.Data", result.DbContextNamespace);
        Assert.Equal("SqlServer", result.DatabaseProvider);
        Assert.True(result.EfScenario);
        Assert.Equal(string.Empty, result.EntitySetVariableName);
        Assert.Equal(string.Empty, result.NewDbSetStatement);
    }

    [Fact]
    public void GetModelClassInfo_WithValidModel_ReturnsCorrectInfo()
    {
        // Arrange
        string code = @"
namespace TestNamespace
{
    public class Product
    {
        public int Id { get; set; }
        public string Name { get; set; }
        public decimal Price { get; set; }
    }
}";
        CSharpCompilation compilation = CreateCompilation(code);
        INamedTypeSymbol modelSymbol = GetTypeSymbol(compilation, "Product");

        // Act
        ModelInfo result = ClassAnalyzers.GetModelClassInfo(modelSymbol);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Product", result.ModelTypeName);
        Assert.Equal("TestNamespace", result.ModelNamespace);
        Assert.Equal("TestNamespace.Product", result.ModelFullName);
    }

    [Fact]
    public void GetModelClassInfo_WithGlobalNamespace_ReturnsCorrectInfo()
    {
        // Arrange
        string code = @"
public class Product
{
    public int Id { get; set; }
    public string Name { get; set; }
}";
        CSharpCompilation compilation = CreateCompilation(code);
        INamedTypeSymbol modelSymbol = GetTypeSymbol(compilation, "Product");

        // Act
        ModelInfo result = ClassAnalyzers.GetModelClassInfo(modelSymbol);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Product", result.ModelTypeName);
        Assert.Equal(string.Empty, result.ModelNamespace);
        Assert.Equal("Product", result.ModelFullName);
    }

    [Fact]
    public void ValidateModelForCrudScaffolders_WithValidModel_ReturnsTrue()
    {
        // Arrange
        string code = @"
public class Product
{
    public int Id { get; set; }
    public string Name { get; set; }
}";
        CSharpCompilation compilation = CreateCompilation(code);
        INamedTypeSymbol modelSymbol = GetTypeSymbol(compilation, "Product");
        List<IPropertySymbol> properties = modelSymbol.GetMembers().OfType<IPropertySymbol>().ToList();
        
        ModelInfo modelInfo = new ModelInfo
        {
            ModelTypeName = "Product",
            PrimaryKeyName = "Id",
            ModelProperties = properties
        };

        // Act
        bool result = ClassAnalyzers.ValidateModelForCrudScaffolders(modelInfo, _mockLogger.Object);

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void ValidateModelForCrudScaffolders_WithNoProperties_ReturnsFalseAndLogsError()
    {
        // Arrange
        ModelInfo modelInfo = new ModelInfo
        {
            ModelTypeName = "Product",
            PrimaryKeyName = "Id",
            ModelProperties = new List<IPropertySymbol>()
        };

        // Act
        bool result = ClassAnalyzers.ValidateModelForCrudScaffolders(modelInfo, _mockLogger.Object);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void ValidateModelForCrudScaffolders_WithNoPrimaryKey_ReturnsFalseAndLogsError()
    {
        // Arrange
        string code = @"
public class Product
{
    public string Name { get; set; }
}";
        CSharpCompilation compilation = CreateCompilation(code);
        INamedTypeSymbol modelSymbol = GetTypeSymbol(compilation, "Product");
        List<IPropertySymbol> properties = modelSymbol.GetMembers().OfType<IPropertySymbol>().ToList();
        
        ModelInfo modelInfo = new ModelInfo
        {
            ModelTypeName = "Product",
            PrimaryKeyName = string.Empty,
            ModelProperties = properties
        };

        // Act
        bool result = ClassAnalyzers.ValidateModelForCrudScaffolders(modelInfo, _mockLogger.Object);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void ValidateModelForCrudScaffolders_WithEmptyModelTypeName_ReturnsFalse()
    {
        // Arrange
        string code = @"
public class Product
{
    public int Id { get; set; }
}";
        CSharpCompilation compilation = CreateCompilation(code);
        INamedTypeSymbol modelSymbol = GetTypeSymbol(compilation, "Product");
        List<IPropertySymbol> properties = modelSymbol.GetMembers().OfType<IPropertySymbol>().ToList();
        
        ModelInfo modelInfo = new ModelInfo
        {
            ModelTypeName = string.Empty,
            PrimaryKeyName = "Id",
            ModelProperties = properties
        };

        // Act
        bool result = ClassAnalyzers.ValidateModelForCrudScaffolders(modelInfo, _mockLogger.Object);

        // Assert
        Assert.False(result);
    }

    [Fact]
    public void GetDbContextInfo_WithExistingDbContext_PopulatesNewDbSetStatement_WhenDbSetIsMissing()
    {
        // Arrange — context exists but has NO DbSet for Movie
        string code = @"
using Microsoft.EntityFrameworkCore;
namespace MyApp.Data
{
    public class ApplicationDbContext : DbContext
    {
        public DbSet<Customer> Customers { get; set; }
    }

    public class Customer { public int Id { get; set; } }
    public class Movie { public int Id { get; set; } }
}";
        CSharpCompilation compilation = CreateCompilation(code);
        INamedTypeSymbol dbContextSymbol = GetTypeSymbol(compilation, "ApplicationDbContext");
        ModelInfo modelInfo = new ModelInfo
        {
            ModelTypeName = "Movie",
            ModelFullName = "MyApp.Data.Movie"
        };

        // Act
        DbContextInfo result = ClassAnalyzers.GetDbContextInfo(
            "TestProject.csproj",
            dbContextSymbol,
            "ApplicationDbContext",
            "SqlServer",
            modelInfo);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("ApplicationDbContext", result.DbContextClassName);
        // EntitySetVariableName should fall back to model name when DbSet is missing.
        Assert.Equal("Movie", result.EntitySetVariableName);
        // NewDbSetStatement must be set so AddDbSetToExistingContextStep can insert it
        Assert.NotNull(result.NewDbSetStatement);
        Assert.Contains("DbSet<MyApp.Data.Movie>", result.NewDbSetStatement);
        Assert.Contains("Movie", result.NewDbSetStatement);
        Assert.Contains("default!", result.NewDbSetStatement);
    }

    [Fact]
    public void GetDbContextInfo_WithExistingDbContext_DoesNotPopulateNewDbSetStatement_WhenDbSetAlreadyPresent()
    {
        // Arrange — context already has a DbSet<Movie>
        string code = @"
using Microsoft.EntityFrameworkCore;
namespace MyApp.Data
{
    public class ApplicationDbContext : DbContext
    {
        public DbSet<Movie> Movie { get; set; }
    }

    public class Movie { public int Id { get; set; } }
}";
        CSharpCompilation compilation = CreateCompilation(code);
        INamedTypeSymbol dbContextSymbol = GetTypeSymbol(compilation, "ApplicationDbContext");
        ModelInfo modelInfo = new ModelInfo
        {
            ModelTypeName = "Movie",
            ModelFullName = "MyApp.Data.Movie"
        };

        // Act
        DbContextInfo result = ClassAnalyzers.GetDbContextInfo(
            "TestProject.csproj",
            dbContextSymbol,
            "ApplicationDbContext",
            "SqlServer",
            modelInfo);

        // Assert
        Assert.NotNull(result);
        Assert.Equal("Movie", result.EntitySetVariableName);
        // DbSet exists → no statement to inject
        Assert.Null(result.NewDbSetStatement);
    }

    [Fact]
    public void GetDbContextInfo_WithExistingDbContext_NullModelInfo_DoesNotPopulateNewDbSetStatement()
    {
        // Arrange
        string code = @"
using Microsoft.EntityFrameworkCore;
namespace MyApp.Data
{
    public class ApplicationDbContext : DbContext { }
}";
        CSharpCompilation compilation = CreateCompilation(code);
        INamedTypeSymbol dbContextSymbol = GetTypeSymbol(compilation, "ApplicationDbContext");

        // Act — no modelInfo provided
        DbContextInfo result = ClassAnalyzers.GetDbContextInfo(
            "TestProject.csproj",
            dbContextSymbol,
            "ApplicationDbContext",
            "SqlServer",
            modelInfo: null);

        // Assert
        Assert.NotNull(result);
        Assert.Equal(string.Empty, result.EntitySetVariableName);
        Assert.Null(result.NewDbSetStatement);
    }

    private static CSharpCompilation CreateCompilation(string source)
    {
        SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(source);
        string baseDir = System.AppContext.BaseDirectory;

        // Start with all currently-loaded assemblies so framework + DI/logging transitive deps are present
        System.Collections.Generic.HashSet<string> addedFileNames =
            new System.Collections.Generic.HashSet<string>(StringComparer.OrdinalIgnoreCase);
        System.Collections.Generic.List<MetadataReference> references = new System.Collections.Generic.List<MetadataReference>();

        foreach (System.Reflection.Assembly asm in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!asm.IsDynamic && !string.IsNullOrEmpty(asm.Location) &&
                addedFileNames.Add(System.IO.Path.GetFileName(asm.Location)))
            {
                references.Add(MetadataReference.CreateFromFile(asm.Location));
            }
        }

        // Explicitly add EF Core assemblies from the test output directory if not already loaded
        string[] efCoreNames = { "Microsoft.EntityFrameworkCore.dll", "Microsoft.EntityFrameworkCore.Abstractions.dll" };
        foreach (string asmName in efCoreNames)
        {
            if (addedFileNames.Add(asmName))
            {
                string path = System.IO.Path.Combine(baseDir, asmName);
                if (System.IO.File.Exists(path))
                {
                    references.Add(MetadataReference.CreateFromFile(path));
                }
            }
        }

        return CSharpCompilation.Create(
            "TestAssembly",
            new[] { syntaxTree },
            references.ToArray(),
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
    }

    private static INamedTypeSymbol GetTypeSymbol(Compilation compilation, string typeName)
    {
        INamedTypeSymbol? symbol = compilation.GetTypeByMetadataName(typeName);
        if (symbol == null)
        {
            // If not found in root, search in all types
            IEnumerable<INamedTypeSymbol> allTypes = compilation.GetSymbolsWithName(typeName, SymbolFilter.Type).OfType<INamedTypeSymbol>();
            symbol = allTypes.FirstOrDefault();
        }
        return symbol ?? throw new System.Exception($"Type '{typeName}' not found in compilation");
    }
}
