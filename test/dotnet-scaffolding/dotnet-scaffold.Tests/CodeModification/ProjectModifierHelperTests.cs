// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Text;
using Microsoft.DotNet.Scaffolding.CodeModification;
using Microsoft.DotNet.Scaffolding.CodeModification.CodeChange;
using Microsoft.DotNet.Scaffolding.CodeModification.Helpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.CodeModification;

public class ProjectModifierHelperTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    [InlineData(true, false)]
    public void IdentityRecipe_PreservesIdentityAndOnlyAddsConnectionLookupWhenNeeded(bool useAspire, bool importContextNamespace = true)
    {
        var existing = useAspire ? "builder.AddNpgsqlDbContext<Data.AppDbContext>(\"db\");" : "";
        var (root, model) = CreateAspireProgram(existing, importContextNamespace);
        var updated = DocumentBuilder.ApplyChangesToMethod(root,
        [
            new CodeSnippet
            {
                InsertAfter = "WebApplication.CreateBuilder",
                CheckBlock = "builder.Configuration.GetConnectionString",
                Block = "var connectionString = builder.Configuration.GetConnectionString(\"AppDbContext\") ?? throw new InvalidOperationException()"
            },
            new CodeSnippet
            {
                InsertAfter = "builder.Configuration.GetConnectionString",
                Block = "builder.Services.AddDbContext<AppDbContext>(options => options.UseNpgsql(connectionString))"
            },
            new CodeSnippet
            {
                InsertAfter = "builder.Services.AddDbContext",
                Block = "builder.Services.AddDefaultIdentity<AppUser>().AddEntityFrameworkStores<AppDbContext>()"
            }
        ], semanticModel: model, dbContextNamespace: "Data")!.ToFullString();

        Assert.Contains("AddDefaultIdentity<AppUser>().AddEntityFrameworkStores<", updated);
        Assert.Contains("AppDbContext>()", updated);
        Assert.Contains("AppDbContext>()", updated);
        Assert.Equal(!useAspire, updated.Contains("GetConnectionString("));
        Assert.Equal(!useAspire, updated.Contains(".AddDbContext<"));
    }

    [Fact]
    public void IdentityRecipe_UsesRenamedBuilderAndQualifiedContext()
    {
        var (root, model) = CreateAspireProgram(
            "webBuilder.AddNpgsqlDbContext<Data.AppDbContext>(\"db\");",
            importContextNamespace: false);
        var updated = DocumentBuilder.ApplyChangesToMethod(root,
        [
            new CodeSnippet
            {
                Block = "webBuilder.Services.AddDbContext<AppDbContext>()",
                CheckBlock = "webBuilder.Services.AddDbContext"
            },
            new CodeSnippet
            {
                InsertAfter = "webBuilder.Services.AddDbContext",
                Block = "webBuilder.Services.AddDefaultIdentity<AppUser>().AddEntityFrameworkStores<AppDbContext>()"
            }
        ], semanticModel: model, dbContextNamespace: "Data")!.ToFullString();

        Assert.Contains("AddEntityFrameworkStores<global::Data.AppDbContext>()", updated);
        Assert.DoesNotContain("builder.Services.AddDefaultIdentity", updated);
        Assert.True(updated.IndexOf("AddEntityFrameworkStores", StringComparison.Ordinal) <
                    updated.IndexOf("webBuilder.Build()", StringComparison.Ordinal));
    }

    [Fact]
    public void IdentityRecipe_InsertsOutsideConditionalAndBeforeBuild()
    {
        var (root, model) = CreateAspireProgram(
            "#if USE_ASPIRE\nbuilder.AddNpgsqlDbContext<Data.AppDbContext>(\"db\");\n#else\nbuilder.AddNpgsqlDbContext<Data.AppDbContext>(\"db\");\n#endif");
        var updated = DocumentBuilder.ApplyChangesToMethod(root,
        [
            new CodeSnippet
            {
                Block = "builder.Services.AddDbContext<AppDbContext>()",
                CheckBlock = "builder.Services.AddDbContext"
            },
            new CodeSnippet
            {
                InsertAfter = "builder.Services.AddDbContext",
                Block = "builder.Services.AddDefaultIdentity<AppUser>().AddEntityFrameworkStores<AppDbContext>()"
            }
        ], semanticModel: model, dbContextNamespace: "Data")!.ToFullString();

        var identityIndex = updated.IndexOf("AddEntityFrameworkStores", StringComparison.Ordinal);
        var buildIndex = updated.IndexOf("builder.Build()", StringComparison.Ordinal);
        Assert.True(identityIndex >= 0);
        Assert.True(buildIndex >= 0);
        Assert.True(identityIndex < buildIndex);
    }

    [Fact]
    public void IdentityRecipe_IgnoresAddDbContextTextAndUsesAspireAnchor()
    {
        var (root, model) = CreateAspireProgram(
            "Console.WriteLine(\"builder.Services.AddDbContext\");\nbuilder.AddNpgsqlDbContext<Data.AppDbContext>(\"db\");");
        var updated = DocumentBuilder.ApplyChangesToMethod(root,
        [
            new CodeSnippet
            {
                Block = "builder.Services.AddDbContext<AppDbContext>()",
                CheckBlock = "builder.Services.AddDbContext"
            },
            new CodeSnippet
            {
                InsertAfter = "builder.Services.AddDbContext",
                Block = "builder.Services.AddDefaultIdentity<AppUser>().AddEntityFrameworkStores<AppDbContext>()"
            }
        ], semanticModel: model, dbContextNamespace: "Data")!.ToFullString();

        var logIndex = updated.IndexOf("Console.WriteLine", StringComparison.Ordinal);
        var identityIndex = updated.IndexOf("AddEntityFrameworkStores", StringComparison.Ordinal);
        var buildIndex = updated.IndexOf("builder.Build()", StringComparison.Ordinal);
        Assert.True(logIndex < identityIndex);
        Assert.True(identityIndex < buildIndex);
    }

    [Theory]
    [InlineData("builder.AddSqlServerDbContext<AppDbContext>(\"db\");", true)]
    [InlineData("builder.AddNpgsqlDbContext<AppDbContext>(\"db\");", true)]
    [InlineData("builder.AddNpgsqlDbContext<Data.AppDbContext>(\"db\");", true)]
    [InlineData("builder.AddNpgsqlDbContext<ContextAlias>(\"db\");", true)]
    [InlineData("builder.AddNpgsqlDbContext<Other.AppDbContext>(\"db\");", false)]
    [InlineData("builder.AddNpgsqlDbContext<AppDbContext>(42);", false)]
    [InlineData("builder.AddNpgsqlDbContext<OtherDbContext>(\"db\");", false)]
    [InlineData("// builder.AddNpgsqlDbContext<AppDbContext>(\"db\");", false)]
    public void DbContextRegistration_PreservesAspireRegistrationForSameContext(string registration, bool alreadyRegistered)
    {
        var (root, model) = CreateAspireProgram(registration);
        const string efRegistration = "builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlServer(\"db\"))";
        var updated = DocumentBuilder.ApplyChangesToMethod(root, [new CodeSnippet
        {
            Block = efRegistration,
            CheckBlock = "builder.Services.AddDbContext"
        }], semanticModel: model)!;

        if (alreadyRegistered)
        {
            Assert.Same(root, updated);
        }
            else
            {
                Assert.Contains(efRegistration, updated.ToFullString());
            }
        }

        private static (CompilationUnitSyntax Root, SemanticModel Model) CreateAspireProgram(string registration, bool importContextNamespace = true)
        {
            var core = MetadataReference.CreateFromFile(typeof(object).Assembly.Location);
            var options = new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary);
            var builderIdentifier = registration.Contains("webBuilder.", StringComparison.Ordinal) ? "webBuilder" : "builder";
            MetadataReference CreateProvider(string assembly, string method)
            {
                var source = $$"""
                    namespace Microsoft.Extensions.Hosting;
                    public static class Provider
                    {
                        public static void {{method}}<T>(this object builder, string connectionName) {}
                    }
                    """;
                using var stream = new MemoryStream();
                var result = CSharpCompilation.Create(assembly, [CSharpSyntaxTree.ParseText(source)], [core], options).Emit(stream);
                Assert.True(result.Success, string.Join(Environment.NewLine, result.Diagnostics));
                return MetadataReference.CreateFromImage(stream.ToArray());
            }

            var tree = CSharpSyntaxTree.ParseText($$"""
                using Microsoft.Extensions.Hosting;
                {{(importContextNamespace ? "using Data;" : "")}}
                using ContextAlias = Data.AppDbContext;
                var {{builderIdentifier}} = WebApplication.CreateBuilder(args);
                {{registration}}
                var app = {{builderIdentifier}}.Build();
                class WebApplication
                {
                    public static WebApplication CreateBuilder(string[] args) => new();
                    public object Build() => new();
                }
                static class CustomExtensions
                {
                    public static void AddNpgsqlDbContext<T>(this WebApplication builder, int unrelated) {}
                }
                namespace Data { class AppDbContext {} class OtherDbContext {} }
                namespace Other { class AppDbContext {} }
                """);
            var compilation = CSharpCompilation.Create("App", [tree],
                [core,
                    CreateProvider("Aspire.Npgsql.EntityFrameworkCore.PostgreSQL", "AddNpgsqlDbContext"),
                    CreateProvider("Aspire.Microsoft.EntityFrameworkCore.SqlServer", "AddSqlServerDbContext")],
                new CSharpCompilationOptions(OutputKind.ConsoleApplication));
            return (tree.GetCompilationUnitRoot(), compilation.GetSemanticModel(tree));
        }
    [Theory]
    [InlineData("\n", "\n")]
    [InlineData("\r\n", "\r\n")]
    [InlineData("\r\n", "\n")]
    [InlineData("\n", "\r\n")]
    public async Task Replacements_MatchNewlineVariantsAndPreserveUnrelatedText(string firstNewline, string secondNewline)
    {
        const string prefix = "unchanged\r\nprefix\n";
        const string suffix = "\r\nunchanged\nsuffix\r\n";
        const string replacement = "replacement $1 ${value} \\literal\n";
        var snippet = new CodeSnippet
        {
            ReplaceSnippet = ["first(.*)", "    [second]$", "{third}"],
            Block = replacement
        };
        var input = $"{prefix}first(.*){firstNewline}    [second]${secondNewline}{{third}}{suffix}";

        await AssertBothReplacementPathsAsync(input, snippet, prefix + replacement + suffix);
    }

    [Fact]
    public Task Replacements_PreserveSingleLineLiteralAndCaseSensitiveMatching() =>
        AssertBothReplacementPathsAsync(
            "OLD(.*)$\r\nold(.*)$\n",
            new CodeSnippet { ReplaceSnippet = ["old(.*)$"], Block = "new $1" },
            "OLD(.*)$\r\nnew $1\n");

    [Fact]
    public Task Replacements_RespectExistingCheckBlock() =>
        AssertBothReplacementPathsAsync(
            "EXISTING GUARD\r\nfirst\nsecond",
            new CodeSnippet { ReplaceSnippet = ["first", "second"], Block = "replacement", CheckBlock = "existing guard" },
            "EXISTING GUARD\r\nfirst\nsecond");

    [Fact]
    public Task Replacements_DoNotIgnoreOtherWhitespace() =>
        AssertBothReplacementPathsAsync(
            "first\r\nsecond",
            new CodeSnippet { ReplaceSnippet = ["first", "    second"], Block = "replacement" },
            "first\r\nsecond");

    [Theory]
    [InlineData(null, false, "")]
    [InlineData(new string[0], true, "original")]
    [InlineData(new string[] { "" }, false, "original")]
    public Task Replacements_NullAndEmptyAnchorsInsert(string[]? anchor, bool prepend, string input) =>
        AssertBothReplacementPathsAsync(input,
            new CodeSnippet { ReplaceSnippet = anchor, Block = "inserted", Prepend = prepend },
            prepend ? "inserted" + input : input + "inserted");

    [Theory]
    [InlineData(" ", "a b", "areplacementb")]
    [InlineData("\n", "a\r\nb\nc", "areplacementbreplacementc")]
    public Task Replacements_WhitespaceAnchorsRemainLiteral(string anchor, string input, string expected) =>
        AssertBothReplacementPathsAsync(input,
            new CodeSnippet { ReplaceSnippet = [anchor], Block = "replacement" }, expected);

    [Fact]
    public async Task ApplyTextReplacements_NoOpPreservesTheCurrentDocument()
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("TestProject", LanguageNames.CSharp);
        var document = project.AddDocument("Program.cs", SourceText.From("earlier edit"));
        var file = new CodeFile
        {
            FileName = "Program.cs",
            Replacements = [new CodeSnippet { ReplaceSnippet = ["missing"], Block = "replacement" }]
        };

        Assert.Same(document, await ProjectModifier.ApplyTextReplacements(file, document, []));
    }

    private static async Task AssertBothReplacementPathsAsync(string input, CodeSnippet snippet, string expected)
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("TestProject", LanguageNames.CSharp);
        var document = workspace.AddDocument(project.Id, "Program.cs", SourceText.From(input));
        var updated = await ProjectModifierHelper.ModifyDocumentTextAsync(document, [snippet]) ?? document;
        Assert.Equal(expected, (await updated.GetTextAsync()).ToString());
        var rerun = await ProjectModifierHelper.ModifyDocumentTextAsync(updated, [snippet]);
        Assert.Null(rerun);

        var additionalDocument = document.Project.AddAdditionalDocument("Page.razor", SourceText.From(input));
        var updatedAdditional = await ProjectModifierHelper.ModifyDocumentTextAsync(additionalDocument, [snippet]) ?? additionalDocument;
        Assert.Equal(expected, (await updatedAdditional.GetTextAsync()).ToString());

        var path = Path.Combine(Path.GetTempPath(), $"{nameof(ProjectModifierHelperTests)}-{Guid.NewGuid():N}.txt");
        try
        {
            File.WriteAllText(path, input);
            ProjectModifierHelper.ApplyReplacementsOnFileOnDisk(path, [snippet]);
            Assert.Equal(expected, File.ReadAllText(path));
            ProjectModifierHelper.ApplyReplacementsOnFileOnDisk(path, [snippet]);
            Assert.Equal(expected, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
