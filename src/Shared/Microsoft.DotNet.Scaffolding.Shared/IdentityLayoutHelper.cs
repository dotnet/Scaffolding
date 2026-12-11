// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Text.RegularExpressions;

namespace Microsoft.DotNet.Scaffolding.Shared
{
    internal static class IdentityLayoutHelper
    {
        private static readonly TimeSpan RegexTimeout = TimeSpan.FromSeconds(1);
        private const string LoginPartialName = @"(?:[^""'\r\n]*/)?_LoginPartial(?:\.cshtml)?";
        private const string RenderExpression =
            @"(?<!@)@(?:await\s+Html\.PartialAsync|Html\.Partial|\{\s*(?:await\s+Html\.RenderPartialAsync|Html\.RenderPartial))\(\s*""" + LoginPartialName + @"""\s*[,)]";
        private const string PartialTag =
            @"^(?i:<partial)\s+(?:[\w:-]+\s*=\s*(?:""[^""]*""|'[^']*')\s+)*(?i:name)\s*=\s*(?<quote>[""'])" + LoginPartialName + @"\k<quote>(?=\s|/?>)";

        internal static bool TryAddLoginPartial(string layout, out string updatedLayout)
        {
            updatedLayout = layout;
            bool rendersPartial = false;
            // Preserve offsets into the original layout while ignoring non-rendered markup.
            string markup = Regex.Replace(layout,
                @"@\*[\s\S]*?\*@|<!--[\s\S]*?-->|(?i:<script\b[^>]*>[\s\S]*?</script\s*>)" +
                @"|(?<tag></?[A-Za-z](?:[^<>""']|""[^""]*""|'[^']*')*>)" +
                @"|(?<render>" + RenderExpression + @")" +
                @"|(?<raw>""{3,})[\s\S]*?\k<raw>|@""(?:[^""]|"""")*""|""(?:\\.|[^""\\])*""|'(?:\\.|[^'\\])*'|//[^\r\n]*|/\*[\s\S]*?\*/",
                match =>
                {
                    if (match.Groups["render"].Success)
                    {
                        rendersPartial = true;
                        return match.Value;
                    }

                    if (match.Groups["tag"].Success)
                    {
                        if (!rendersPartial && match.Value.StartsWith("<partial", StringComparison.OrdinalIgnoreCase))
                        {
                            rendersPartial = Regex.IsMatch(match.Value, PartialTag, RegexOptions.None, RegexTimeout);
                        }

                        return match.Value;
                    }

                    return new string(' ', match.Length);
                }, RegexOptions.None, RegexTimeout);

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
