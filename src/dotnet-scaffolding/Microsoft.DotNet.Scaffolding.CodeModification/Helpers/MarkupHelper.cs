// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.Text;
using Microsoft.CodeAnalysis.CSharp;

namespace Microsoft.DotNet.Scaffolding.CodeModification.Helpers;

/// <summary>
/// Text helpers for the markup files that scaffolders edit as plain text (host pages, _Imports.razor).
/// </summary>
internal static class MarkupHelper
{
    private const string HtmlCommentStart = "<!--";
    private const string HtmlCommentEnd = "-->";
    private const string RazorCommentStart = "@*";
    private const string RazorCommentEnd = "*@";
    private static readonly string[] RawTextTags = ["script", "style", "textarea", "title"];
    private static readonly string[] CodeDirectives = ["code", "functions"];

    /// <summary>
    /// Returns true when <paramref name="path"/> is a Razor file (.razor or .cshtml), in which <c>@* ... *@</c> is a comment.
    /// </summary>
    internal static bool IsRazorFile(string? path)
        => !string.IsNullOrEmpty(path) &&
           (path.EndsWith(".razor", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".cshtml", StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Returns <paramref name="content"/> with the text of every comment replaced by spaces, so that code inside comments is
    /// not mistaken for active code. Line breaks are kept and the length is unchanged, so an index into the result is the
    /// same index into <paramref name="content"/>. HTML comment markers in quoted attributes and script, style,
    /// textarea, or title content are preserved. A comment that is never closed is left as is.
    /// </summary>
    /// <param name="content">The markup to mask.</param>
    /// <param name="htmlComments">Mask HTML comments (<c>&lt;!-- ... --&gt;</c>).</param>
    /// <param name="razorComments">Mask Razor comments (<c>@* ... *@</c>).</param>
    internal static string MaskComments(string? content, bool htmlComments, bool razorComments)
    {
        if (string.IsNullOrEmpty(content) || (!htmlComments && !razorComments))
        {
            return content ?? string.Empty;
        }

        var masked = new StringBuilder(content);
        var index = 0;
        var inTag = false;
        var quote = '\0';
        string? rawTextTag = null;
        var codeDepth = 0;
        var expressionDepth = 0;
        while (index < content.Length)
        {
            var remaining = content.AsSpan(index);
            if (razorComments && !inTag && rawTextTag is null)
            {
                if (codeDepth == 0 && expressionDepth == 0 && content[index] == '@')
                {
                    if (remaining.StartsWith("@(", StringComparison.Ordinal))
                    {
                        expressionDepth = 1;
                        index += 2;
                        continue;
                    }
                    var brace = index + 1;
                    foreach (var directive in CodeDirectives)
                    {
                        if (content.AsSpan(brace).StartsWith(directive, StringComparison.Ordinal))
                        {
                            brace += directive.Length;
                            break;
                        }
                    }
                    while (brace < content.Length && char.IsWhiteSpace(content[brace]))
                    {
                        brace++;
                    }
                    if (brace < content.Length && content[brace] == '{')
                    {
                        codeDepth = 1;
                        index = brace + 1;
                        continue;
                    }
                }
                else if (codeDepth > 0 || expressionDepth > 0)
                {
                    // Let the C# lexer consume escaped, verbatim, interpolated and raw string literals.
                    if (content[index] is '"' or '\'' ||
                        remaining.StartsWith("@\"", StringComparison.Ordinal) ||
                        remaining.StartsWith("$\"", StringComparison.Ordinal) ||
                        remaining.StartsWith("$@", StringComparison.Ordinal) ||
                        remaining.StartsWith("@$", StringComparison.Ordinal) ||
                        remaining.StartsWith("$$", StringComparison.Ordinal))
                    {
                        var token = SyntaxFactory.ParseTokens(content.Substring(index)).First();
                        index += token.FullSpan.End;
                        continue;
                    }
                    if (remaining.StartsWith("//", StringComparison.Ordinal))
                    {
                        var endOfLine = content.IndexOf('\n', index);
                        index = endOfLine < 0 ? content.Length : endOfLine;
                        continue;
                    }
                    if (remaining.StartsWith("/*", StringComparison.Ordinal))
                    {
                        var endOfComment = content.IndexOf("*/", index + 2, StringComparison.Ordinal);
                        index = endOfComment < 0 ? content.Length : endOfComment + 2;
                        continue;
                    }
                    if (expressionDepth > 0)
                    {
                        if (content[index] == '(')
                        {
                            expressionDepth++;
                        }
                        else if (content[index] == ')')
                        {
                            expressionDepth--;
                        }
                    }
                    else if (content[index] == '{')
                    {
                        codeDepth++;
                    }
                    else if (content[index] == '}')
                    {
                        codeDepth--;
                    }
                }
            }
            var isRazor = razorComments && remaining.StartsWith(RazorCommentStart, StringComparison.Ordinal);
            var isHtml = htmlComments && !inTag && rawTextTag is null &&
                remaining.StartsWith(HtmlCommentStart, StringComparison.Ordinal);
            if (!isRazor && !isHtml)
            {
                if (inTag)
                {
                    if (quote != '\0')
                    {
                        if (content[index] == quote)
                        {
                            quote = '\0';
                        }
                    }
                    else if (content[index] is '"' or '\'')
                    {
                        quote = content[index];
                    }
                    else if (content[index] == '>')
                    {
                        inTag = false;
                    }
                }
                else if (rawTextTag is not null)
                {
                    if (remaining.StartsWith("</", StringComparison.Ordinal) && IsTag(remaining, "/" + rawTextTag))
                    {
                        rawTextTag = null;
                        inTag = true;
                    }
                }
                else if (content[index] == '<' && remaining.Length > 1 &&
                    (char.IsAsciiLetter(remaining[1]) || remaining[1] == '/'))
                {
                    foreach (var tag in RawTextTags)
                    {
                        if (IsTag(remaining, tag))
                        {
                            rawTextTag = tag;
                            break;
                        }
                    }
                    inTag = true;
                }

                index++;
                continue;
            }

            var start = index;
            var (opening, closing) = isRazor ? (RazorCommentStart, RazorCommentEnd) : (HtmlCommentStart, HtmlCommentEnd);
            var closingIndex = content.IndexOf(closing, start + opening.Length, StringComparison.Ordinal);
            if (closingIndex < 0)
            {
                break;
            }

            var end = closingIndex + closing.Length;
            for (var i = start; i < end; i++)
            {
                if (content[i] is not ('\r' or '\n'))
                {
                    masked[i] = ' ';
                }
            }

            index = end;
        }

        return masked.ToString();
    }

    private static bool IsTag(ReadOnlySpan<char> content, string name)
        => content.Length > name.Length + 1 &&
           content[0] == '<' &&
           content.Slice(1, name.Length).Equals(name, StringComparison.OrdinalIgnoreCase) &&
           (char.IsWhiteSpace(content[name.Length + 1]) || content[name.Length + 1] is '>' or '/');

    /// <summary>
    /// Masks the comments that apply to the file at <paramref name="path"/>: HTML comments, and Razor comments in a
    /// .razor or .cshtml file. See <see cref="MaskComments(string?, bool, bool)"/>.
    /// </summary>
    internal static string MaskComments(string? path, string? content)
        => MaskComments(content, htmlComments: true, razorComments: IsRazorFile(path));

    /// <summary>
    /// Detects the dominant line ending of the given text ("\r\n" or "\n").
    /// </summary>
    internal static string DetectLineEnding(string? content)
        => !string.IsNullOrEmpty(content) && content.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
}
