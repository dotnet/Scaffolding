// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
    public void IdentityRecipe_PreservesIdentityAndOnlyAddsConnectionLookupWhenNeeded(bool useAspire)
    {
        var existing = useAspire ? "builder.AddNpgsqlDbContext<AppDbContext>(\"db\");" : "";
        var root = SyntaxFactory.ParseCompilationUnit($"var builder = WebApplication.CreateBuilder(args);\n{existing}\nvar app = builder.Build();");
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
        ])!.ToFullString();

        Assert.Contains("AddDefaultIdentity<AppUser>().AddEntityFrameworkStores<AppDbContext>()", updated);
        Assert.Equal(!useAspire, updated.Contains("GetConnectionString("));
        Assert.Equal(!useAspire, updated.Contains(".AddDbContext<"));
    }

    [Theory]
    [InlineData("builder.AddSqlServerDbContext<AppDbContext>(\"db\");", true)]
    [InlineData("builder.AddNpgsqlDbContext<AppDbContext>(\"db\");", true)]
    [InlineData("builder.AddNpgsqlDbContext<OtherDbContext>(\"db\");", false)]
    [InlineData("// builder.AddNpgsqlDbContext<AppDbContext>(\"db\");", false)]
    public void DbContextRegistration_PreservesAspireRegistrationForSameContext(string registration, bool alreadyRegistered)
    {
        var root = SyntaxFactory.ParseCompilationUnit($"var builder = WebApplication.CreateBuilder(args);\n{registration}\nbuilder.Build();");
        const string efRegistration = "builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlServer(\"db\"))";
        var updated = DocumentBuilder.UpdateMethod(root, new CodeSnippet
        {
            Block = efRegistration,
            CheckBlock = "builder.Services.AddDbContext"
        });

        if (alreadyRegistered)
        {
            Assert.Same(root, updated);
        }
        else
        {
            Assert.Contains(efRegistration, updated.ToFullString());
        }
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
