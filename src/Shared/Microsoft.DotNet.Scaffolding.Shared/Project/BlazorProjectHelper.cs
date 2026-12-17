// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Microsoft.DotNet.Scaffolding.Shared.Project
{
    internal static class BlazorProjectHelper
    {
        internal static bool IsClassicBlazorServer(string projectDirectory, IEnumerable<string> sourceFiles, Func<string, string> readAllText)
        {
            bool usesClassicHosting = false;
            foreach (var sourceFile in sourceFiles)
            {
                if (IsBuildArtifact(projectDirectory, sourceFile))
                {
                    continue;
                }

                var root = CSharpSyntaxTree.ParseText(readAllText(sourceFile)).GetRoot();
                foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
                {
                    var name = invocation.Expression switch
                    {
                        SimpleNameSyntax simpleName => simpleName.Identifier.ValueText,
                        MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText,
                        MemberBindingExpressionSyntax binding => binding.Name.Identifier.ValueText,
                        _ => null
                    };
                    if (name == "MapRazorComponents")
                    {
                        return false;
                    }

                    usesClassicHosting |= name is "AddServerSideBlazor" or "MapBlazorHub";
                }
            }

            return usesClassicHosting;
        }

        internal static bool IsBuildArtifact(string projectDirectory, string filePath)
            => Path.GetRelativePath(projectDirectory, filePath)
                .Split(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar)
                .Any(part => part.Equals("bin", StringComparison.OrdinalIgnoreCase) || part.Equals("obj", StringComparison.OrdinalIgnoreCase));

        internal static string GetServerLayoutNamespace(
            string projectDirectory,
            string rootNamespace,
            Func<string, bool> fileExists,
            Func<string, string> readAllText)
        {
            projectDirectory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(projectDirectory));
            foreach (var relativeDirectory in new[] { Path.Combine("Components", "Layout"), "Shared" })
            {
                var layoutDirectory = Path.Combine(projectDirectory, relativeDirectory);
                var layoutPath = Path.Combine(layoutDirectory, "MainLayout.razor");
                if (!fileExists(layoutPath))
                {
                    continue;
                }

                var componentNamespace = GetNamespaceDirective(readAllText(layoutPath));
                if (componentNamespace is not null)
                {
                    return $"{componentNamespace}.MainLayout";
                }

                var directory = layoutDirectory;
                while (true)
                {
                    var importsPath = Path.Combine(directory, "_Imports.razor");
                    var importsNamespace = fileExists(importsPath) ? GetNamespaceDirective(readAllText(importsPath)) : null;
                    if (importsNamespace is not null)
                    {
                        var suffix = Path.GetRelativePath(directory, layoutDirectory);
                        return suffix == "."
                            ? $"{importsNamespace}.MainLayout"
                            : $"{importsNamespace}.{suffix.Replace(Path.DirectorySeparatorChar, '.')}.MainLayout";
                    }

                    if (directory == projectDirectory)
                    {
                        break;
                    }

                    directory = Path.GetDirectoryName(directory);
                }

                return $"{rootNamespace}.{relativeDirectory.Replace(Path.DirectorySeparatorChar, '.')}.MainLayout";
            }

            return null;
        }

        internal static string RemoveRazorComments(string content)
        {
            var commentStart = content.IndexOf("@*", StringComparison.Ordinal);
            if (commentStart < 0)
            {
                return content;
            }

            var result = new StringBuilder(content.Length);
            var position = 0;
            while (commentStart >= 0)
            {
                result.Append(content, position, commentStart - position);
                var commentEnd = content.IndexOf("*@", commentStart + 2, StringComparison.Ordinal);
                if (commentEnd < 0)
                {
                    return result.ToString();
                }

                position = commentEnd + 2;
                commentStart = content.IndexOf("@*", position, StringComparison.Ordinal);
            }

            return result.Append(content, position, content.Length - position).ToString();
        }

        private static string GetNamespaceDirective(string content)
        {
            using var reader = new StringReader(RemoveRazorComments(content));
            while (reader.ReadLine() is string line)
            {
                line = line.Trim();
                const string directive = "@namespace";
                if (line.Length > directive.Length && line.StartsWith(directive, StringComparison.Ordinal) &&
                    char.IsWhiteSpace(line[directive.Length]))
                {
                    var namespaceName = line.Substring(directive.Length).Trim();
                    var end = namespaceName.IndexOfAny(new[] { ' ', '\t', '\r', '\n' });
                    return end < 0 ? namespaceName : namespaceName.Substring(0, end);
                }
            }

            return null;
        }
    }
}
