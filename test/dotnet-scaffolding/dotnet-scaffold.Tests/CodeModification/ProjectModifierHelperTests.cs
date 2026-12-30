// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.DotNet.Scaffolding.CodeModification;
using Microsoft.DotNet.Scaffolding.CodeModification.CodeChange;
using Microsoft.DotNet.Scaffolding.CodeModification.Helpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.CodeModification;

public class ProjectModifierHelperTests
{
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

    [Theory]
    [InlineData("Page.html", "<!--", "-->")]
    [InlineData("Page.razor", "<!--", "-->")]
    [InlineData("Page.cshtml", "<!--", "-->")]
    [InlineData("Page.razor", "@*", "*@")]
    [InlineData("Page.cshtml", "@*", "*@")]
    [InlineData("Page.RAZOR", "@*", "*@")]
    [InlineData("Page.CSHTML", "@*", "*@")]
    [InlineData("Page.HTML", "<!--", "-->")]
    public async Task Replacements_IgnoreCommentedOutHtmlMarkup(string fileName, string opening, string closing)
    {
        const string oldTheme = "<link href=\"_content/IgniteUI.Blazor/themes/light/bootstrap.css\" rel=\"stylesheet\" />";
        const string newTheme = "<link href=\"_content/IgniteUI.Blazor/themes/dark/material.css\" rel=\"stylesheet\" />";

        var input = $"{opening}\r\n{newTheme}\r\n{closing}\n{oldTheme}";
        var expected = $"{opening}\r\n{newTheme}\r\n{closing}\n{newTheme}";

        var snippet = new CodeSnippet
        {
            ReplaceSnippet = [oldTheme],
            Block = newTheme
        };

        await AssertBothReplacementPathsAsync(input, snippet, expected, fileName);

        snippet.CheckBlock = "theme already configured";
        input = $"{opening} {snippet.CheckBlock} {closing}\n{oldTheme}";
        expected = $"{opening} {snippet.CheckBlock} {closing}\n{newTheme}";
        await AssertBothReplacementPathsAsync(input, snippet, expected, fileName);

        var alreadyApplied = $"{newTheme}\n{oldTheme}";
        await AssertBothReplacementPathsAsync(alreadyApplied, snippet, alreadyApplied, fileName);

        var activeGuard = $"{snippet.CheckBlock}\n{oldTheme}";
        await AssertBothReplacementPathsAsync(activeGuard, snippet, activeGuard, fileName);
    }

    [Theory]
    [InlineData("Program.cs", "<!-- replacement -->")]
    [InlineData("Notes.txt", "<!-- replacement -->")]
    [InlineData("Program.cs", "@* replacement *@")]
    [InlineData("Page.html", "@* replacement *@")]
    public async Task Replacements_PreserveChecksOutsideSupportedComments(string fileName, string comment)
    {
        var input = $"{comment}\noriginal";
        await AssertBothReplacementPathsAsync(input,
            new CodeSnippet { ReplaceSnippet = ["original"], Block = "replacement" }, input, fileName);
        await AssertBothReplacementPathsAsync(input,
            new CodeSnippet { ReplaceSnippet = ["original"], Block = "updated", CheckBlock = "replacement" }, input, fileName);
    }

    [Fact]
    public Task Replacements_MarkupChecksSeeEarlierChanges() =>
        AssertBothReplacementPathsAsync("original",
            [
                new CodeSnippet { Block = "<link />" },
                new CodeSnippet { Block = "<link />" },
                new CodeSnippet { Block = "unexpected", CheckBlock = "<link />" }
            ],
            "original<link />", "Page.razor");

    [Theory]
    [InlineData("Page.html", "<!-- Theme -->\n<link />", false)]
    [InlineData("Page.html", "<!-- Theme -->", false)]
    [InlineData("Page.razor", "@* Theme *@\n<link />", true)]
    [InlineData("Page.razor", "@* Theme *@", true)]
    public Task Replacements_CommentContainingBlocksAreIdempotent(string fileName, string block, bool prepend) =>
        AssertBothReplacementPathsAsync("original",
            new CodeSnippet { Block = block, Prepend = prepend },
            prepend ? block + "original" : "original" + block, fileName);

    [Theory]
    [InlineData("<script>const marker = \"<!--\";</script>")]
    [InlineData("<style>p::after { content: '<!--'; }</style>")]
    [InlineData("<div data-marker=\"<!--\"></div>")]
    [InlineData("<div data-marker='<!--'></div>")]
    public async Task Replacements_LiteralCommentMarkersDoNotHideActiveGuards(string prefix)
    {
        var input = $"{prefix}\n<link />\n<!-- unrelated -->\noriginal";
        await AssertBothReplacementPathsAsync(input,
            new CodeSnippet { ReplaceSnippet = ["original"], Block = "<link />" }, input, "Page.html");
        await AssertBothReplacementPathsAsync(input,
            new CodeSnippet { ReplaceSnippet = ["original"], Block = "updated", CheckBlock = "<link />" }, input, "Page.html");
    }

    [Theory]
    [InlineData("@code { private const string Tag = \"<script>\"; }", "Page.razor")]
    [InlineData("@(\"<script>\")", "Page.razor")]
    [InlineData("@(\"<script>\")", "Page.cshtml")]
    [InlineData("@((\"<script>\"))", "Page.razor")]
    [InlineData("@(string.Concat(\"(\", \"<script>\", \")\"))", "Page.razor")]
    [InlineData("@(/* ) <style> */ \"<script>\")", "Page.cshtml")]
    [InlineData("@functions { private const string Tag = @\"<script>\"; }", "Page.cshtml")]
    [InlineData("@{ var tag = \"<script>\"; }", "Page.cshtml")]
    [InlineData("@code { private const string Tag = \"\"\"<script>\"\"\"; }", "Page.razor")]
    [InlineData("@code { private string Tag = $\"<script>{1}\"; }", "Page.razor")]
    [InlineData("@code { /* <script> } */ private int Count; }", "Page.razor")]
    [InlineData("@code { // <script> }\n private int Count; }", "Page.razor")]
    public Task Replacements_RazorCodeStringsDoNotHideComments(string code, string fileName) =>
        AssertBothReplacementPathsAsync(
            code + "\n<!-- <link href=\"new.css\" /> -->\n<link href=\"old.css\" />",
            new CodeSnippet { ReplaceSnippet = ["<link href=\"old.css\" />"], Block = "<link href=\"new.css\" />" },
            code + "\n<!-- <link href=\"new.css\" /> -->\n<link href=\"new.css\" />", fileName);

    [Theory]
    [InlineData("Page.html", "<!--", "-->")]
    [InlineData("Page.razor", "@*", "*@")]
    public Task Replacements_PreserveCommentedAlternatives(string fileName, string opening, string closing)
    {
        const string oldLink = "<link href=\"old.css\" />";
        const string newLink = "<link href=\"new.css\" />";
        var comment = $"{opening}\n{oldLink}\n{newLink}\n{closing}\n";
        return AssertBothReplacementPathsAsync(comment + oldLink,
            new CodeSnippet { ReplaceSnippet = [oldLink], Block = newLink },
            comment + newLink, fileName);
    }

    [Fact]
    public Task Replacements_MarkupPreservesCommentedMultilineMatchesAndOffsets()
    {
        const string comment = "<!-- first\r\nsecond -->\r\n";
        const string replacement = "<link href=\"$1.css\" />";
        return AssertBothReplacementPathsAsync(comment + "first\r\nsecond\nfirst\nsecond",
            new CodeSnippet { ReplaceSnippet = ["first", "second"], Block = replacement },
            comment + replacement + "\n" + replacement, "Page.html");
    }

    private static Task AssertBothReplacementPathsAsync(string input, CodeSnippet snippet, string expected, string fileName = "Program.cs") =>
        AssertBothReplacementPathsAsync(input, [snippet], expected, fileName);

    private static async Task AssertBothReplacementPathsAsync(string input, CodeSnippet[] snippets, string expected, string fileName)
    {
        using var workspace = new AdhocWorkspace();
        var project = workspace.AddProject("TestProject", LanguageNames.CSharp);
        var document = workspace.AddDocument(project.Id, fileName, SourceText.From(input));
        var updated = await ProjectModifierHelper.ModifyDocumentTextAsync(document, snippets) ?? document;
        Assert.Equal(expected, (await updated.GetTextAsync()).ToString());
        var rerun = await ProjectModifierHelper.ModifyDocumentTextAsync(updated, snippets);
        Assert.Null(rerun);

        var additionalDocument = document.Project.AddAdditionalDocument(fileName, SourceText.From(input));
        var updatedAdditional = await ProjectModifierHelper.ModifyDocumentTextAsync(additionalDocument, snippets) ?? additionalDocument;
        Assert.Equal(expected, (await updatedAdditional.GetTextAsync()).ToString());
        Assert.Null(await ProjectModifierHelper.ModifyDocumentTextAsync(updatedAdditional, snippets));

        var path = Path.Combine(Path.GetTempPath(), $"{nameof(ProjectModifierHelperTests)}-{Guid.NewGuid():N}{Path.GetExtension(fileName)}");
        try
        {
            File.WriteAllText(path, input);
            ProjectModifierHelper.ApplyReplacementsOnFileOnDisk(path, snippets);
            Assert.Equal(expected, File.ReadAllText(path));
            ProjectModifierHelper.ApplyReplacementsOnFileOnDisk(path, snippets);
            Assert.Equal(expected, File.ReadAllText(path));
        }
        finally
        {
            File.Delete(path);
        }
    }
}
