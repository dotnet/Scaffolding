// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace Microsoft.DotNet.Scaffolding.Shared
{
    internal static class IdentityLayoutHelper
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
        private const string LoginPartialName = @"(?:[^""'\r\n]*/)?_LoginPartial(?:\.cshtml)?";
        private const string RenderExpression =
            @"@(?:\(\s*)*(?:await\s+Html\.PartialAsync|Html\.Partial)\s*\(\s*""" + LoginPartialName + @"""\s*[,)]";
        private const string PartialTag =
            @"^(?i:<partial)\s+(?:[\w:-]+\s*=\s*(?:""[^""]*""|'[^']*')\s+)*(?i:name)\s*=\s*(?<quote>[""'])" + LoginPartialName + @"\k<quote>(?=\s|/?>)";
        private const string IgnoredMarkupToken =
            @"@\*[\s\S]*?\*@|<!--[\s\S]*?-->|(?i:<script\b[^>]*>[\s\S]*?</script\s*>)";
        private const string TagToken =
            @"(?<tag></?[A-Za-z](?:[^<>""']|""[^""]*""|'[^']*')*>)";
        private static readonly Regex MarkupTokens = new Regex(
            IgnoredMarkupToken + @"|" + TagToken + @"|@@|(?<render>" + RenderExpression + @")" +
            @"|(?<code>@(?:(?<block>\{)|(?<expression>\()|(?:if|for|foreach|while|switch|lock|using)\b(?=\s*\()" +
            @"|(?:else|try|catch|finally|do|functions|code|section)\b(?=\s|\{|\()|(?<implicit>(?:await\s+)?[\w.]+\s*\()))",
            RegexOptions.None, RegexTimeout);
        private static readonly Regex CodeTokens = new Regex(
            @"//[^\r\n]*|/\*[\s\S]*?\*/" +
            @"|(?<raw>""{3,})[\s\S]*?\k<raw>|@""(?:[^""]|"""")*""|""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'" +
            @"|" + IgnoredMarkupToken + @"|(?<![\w.])" + TagToken +
            @"|(?<render>(?<![\w.])(?:await\s+Html\.RenderPartialAsync|Html\.RenderPartial)\s*\(\s*""" + LoginPartialName + @"""\s*[,)])" +
            @"|(?<branch>}(?:\s|/\*[\s\S]*?\*/|//[^\r\n]*(?:\r?\n|$)|@\*[\s\S]*?\*@)*(?:else|catch|finally)\b)" +
            @"|(?<open>[{(])|(?<close>[})])",
            RegexOptions.None, RegexTimeout);

        private static string GetRenderedMarkup(string layout, out bool rendersPartial)
        {
            rendersPartial = false;
            char[] markup = null;
            int braces = 0;
            int parentheses = 0;
            int markupDepth = 0;
            bool awaitingBody = false;
            Stack<(int Braces, int Parentheses, int MarkupDepth, bool AwaitingBody)> scopes = null;
            int position = 0;
            while (position < layout.Length)
            {
                bool inCode = markupDepth == 0 && (braces > 0 || parentheses > 0 || awaitingBody);
                Match token = (inCode ? CodeTokens : MarkupTokens).Match(layout, position);
                if (!token.Success)
                {
                    break;
                }

                position = token.Index + token.Length;
                if (token.Groups["render"].Success ||
                    (token.Groups["tag"].Success && Regex.IsMatch(token.Value, PartialTag, RegexOptions.None, RegexTimeout)))
                {
                    rendersPartial = true;
                    return layout;
                }

                if (token.Groups["tag"].Success)
                {
                    if (braces > 0 || parentheses > 0 || awaitingBody)
                    {
                        if (token.Value.StartsWith("</", StringComparison.Ordinal))
                        {
                            markupDepth = Math.Max(0, markupDepth - 1);
                        }
                        else if (!token.Value.EndsWith("/>", StringComparison.Ordinal) &&
                            !Regex.IsMatch(token.Value, @"^<(?i:area|base|br|col|embed|hr|img|input|link|meta|param|source|track|wbr)\b",
                                RegexOptions.None, RegexTimeout))
                        {
                            markupDepth++;
                        }
                    }

                    continue;
                }

                if (token.Groups["code"].Success)
                {
                    if (braces > 0 || parentheses > 0 || awaitingBody)
                    {
                        scopes ??= new Stack<(int, int, int, bool)>();
                        scopes.Push((braces, parentheses, markupDepth, awaitingBody));
                    }

                    braces = token.Groups["block"].Success ? 1 : 0;
                    parentheses = token.Groups["expression"].Success || token.Groups["implicit"].Success ? 1 : 0;
                    markupDepth = 0;
                    awaitingBody = braces == 0 && parentheses == 0;
                }
                else if (token.Groups["branch"].Success)
                {
                    braces--;
                    awaitingBody = true;
                }
                else if (token.Groups["open"].Success)
                {
                    if (token.Value == "{")
                    {
                        braces++;
                        awaitingBody = false;
                    }
                    else
                    {
                        parentheses++;
                    }
                }
                else if (token.Groups["close"].Success)
                {
                    if (token.Value == "}")
                    {
                        braces--;
                    }
                    else
                    {
                        parentheses--;
                    }

                    if (braces == 0 && parentheses == 0 && !awaitingBody && scopes != null && scopes.Count > 0)
                    {
                        (braces, parentheses, markupDepth, awaitingBody) = scopes.Pop();
                    }
                }

                // Mask code literals/comments only in Razor code, preserving source offsets.
                markup ??= layout.ToCharArray();
                Array.Fill(markup, ' ', token.Index, token.Length);
            }

            return markup == null ? layout : new string(markup);
        }

        internal static bool TryAddLoginPartial(string layout, out string updatedLayout)
        {
            updatedLayout = layout;
            string markup = GetRenderedMarkup(layout, out bool rendersPartial);
            if (rendersPartial)
            {
                return true;
            }

            Match container = null;
            foreach (Match match in Regex.Matches(markup,
                @"^(?<indent>[ \t]*)<div[ \t]+class[ \t]*=[ \t]*(?<quote>[""'])(?<classes>[^""'\r\n]*)\k<quote>[ \t]*>[ \t]*(?=\r?$)",
                RegexOptions.Multiline, RegexTimeout))
            {
                if (HasClass(match.Groups["classes"].Value, "navbar-collapse"))
                {
                    if (container != null)
                    {
                        return false;
                    }

                    container = match;
                }
            }

            if (container == null)
            {
                return false;
            }

            string indent = container.Groups["indent"].Value;
            int contentStart = container.Index + container.Length;
            var closing = new Regex("^" + Regex.Escape(indent) + @"</div>[ \t]*(?=\r?$)",
                RegexOptions.Multiline, RegexTimeout).Match(markup, contentStart);
            if (!closing.Success || Regex.IsMatch(markup.Substring(contentStart, closing.Index - contentStart),
                @"</?div\b", RegexOptions.IgnoreCase, RegexTimeout))
            {
                return false;
            }

            string newline = layout.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
            string partial = indent + "    <partial name=\"_LoginPartial\" />";
            updatedLayout = HasClass(container.Groups["classes"].Value, "flex-sm-row-reverse")
                ? layout.Insert(contentStart, newline + partial)
                : layout.Insert(closing.Index, partial + newline);
            return true;
        }

        private static bool HasClass(string classes, string name)
        {
            return Regex.IsMatch(classes, @"(?:^|[ \t])" + Regex.Escape(name) + @"(?:[ \t]|$)",
                RegexOptions.None, RegexTimeout);
        }
    }
}
