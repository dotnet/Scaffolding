// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;

namespace Microsoft.DotNet.Scaffolding.Shared.CodeModifier;

public static class CSharpCodeStyleHelper
{
    public static (bool PreferVarElsewhere, bool PreferVarWhenTypeIsApparent, bool PreferVarForBuiltInTypes) GetVarPreferences(
        Workspace workspace,
        string projectPath,
        string generatedFilePath)
    {
        ArgumentNullException.ThrowIfNull(workspace);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(generatedFilePath);

        string fullProjectPath = Path.GetFullPath(projectPath);
        Microsoft.CodeAnalysis.Project project = workspace.CurrentSolution.Projects.FirstOrDefault(candidate =>
            !string.IsNullOrEmpty(candidate.FilePath) &&
            string.Equals(Path.GetFullPath(candidate.FilePath), fullProjectPath, StringComparison.OrdinalIgnoreCase));

        if (project is null)
        {
            throw new InvalidOperationException($"The project '{fullProjectPath}' is not loaded in the Roslyn workspace.");
        }

        string fullGeneratedFilePath = Path.GetFullPath(generatedFilePath);
        var options = project.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(
            CSharpSyntaxTree.ParseText(string.Empty, path: fullGeneratedFilePath));
        var filePreferences = ReadEditorConfigPreferences(fullGeneratedFilePath);
        return (
            GetBooleanPreference(options, "csharp_style_var_elsewhere", filePreferences),
            GetBooleanPreference(options, "csharp_style_var_when_type_is_apparent", filePreferences),
            GetBooleanPreference(options, "csharp_style_var_for_built_in_types", filePreferences));
    }

    private static bool GetBooleanPreference(
        AnalyzerConfigOptions options,
        string key,
        IReadOnlyDictionary<string, string> filePreferences)
    {
        if (!options.TryGetValue(key, out string value) &&
            !filePreferences.TryGetValue(key, out value))
        {
            return true;
        }

        string preference = value.Split(':', 2)[0].Trim();
        if (string.Equals(preference, "unset", StringComparison.OrdinalIgnoreCase))
        {
            return true;
        }

        if (!bool.TryParse(preference, out bool preferVar))
        {
            return true;
        }

        return preferVar;
    }

    private static IReadOnlyDictionary<string, string> ReadEditorConfigPreferences(string generatedFilePath)
    {
        var preferences = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        string currentDirectory = Path.GetDirectoryName(generatedFilePath);
        if (string.IsNullOrEmpty(currentDirectory))
        {
            return preferences;
        }

        var editorConfigPaths = new List<(string Directory, string Path)>();
        for (string directory = Path.GetFullPath(currentDirectory); directory is not null; directory = Path.GetDirectoryName(directory))
        {
            string editorConfigPath = Path.Combine(directory, ".editorconfig");
            if (File.Exists(editorConfigPath))
            {
                editorConfigPaths.Add((directory, editorConfigPath));
                string rootValue = ReadEditorConfigProperty(editorConfigPath, "root");
                if (string.Equals(rootValue, "true", StringComparison.OrdinalIgnoreCase))
                {
                    break;
                }
            }

            if (Path.GetDirectoryName(directory) == directory)
            {
                break;
            }
        }

        editorConfigPaths.Reverse();
        foreach ((string directory, string editorConfigPath) in editorConfigPaths)
        {
            ApplyEditorConfig(editorConfigPath, directory, generatedFilePath, preferences);
        }

        return preferences;
    }

    private static string ReadEditorConfigProperty(string editorConfigPath, string propertyName)
    {
        foreach (string line in File.ReadLines(editorConfigPath))
        {
            string trimmedLine = line.Trim();
            if (trimmedLine.Length == 0 || trimmedLine.StartsWith("#", StringComparison.Ordinal) || trimmedLine.StartsWith(";", StringComparison.Ordinal))
            {
                continue;
            }

            int separatorIndex = trimmedLine.IndexOf('=');
            if (separatorIndex <= 0)
            {
                continue;
            }

            string name = trimmedLine[..separatorIndex].Trim();
            if (string.Equals(name, propertyName, StringComparison.OrdinalIgnoreCase))
            {
                return trimmedLine[(separatorIndex + 1)..].Trim();
            }
        }

        return null;
    }

    private static void ApplyEditorConfig(
        string editorConfigPath,
        string configDirectory,
        string generatedFilePath,
        IDictionary<string, string> preferences)
    {
        bool isInSection = false;
        foreach (string line in File.ReadLines(editorConfigPath))
        {
            string trimmedLine = line.Trim();
            if (trimmedLine.Length == 0 || trimmedLine.StartsWith("#", StringComparison.Ordinal) || trimmedLine.StartsWith(";", StringComparison.Ordinal))
            {
                continue;
            }

            if (trimmedLine.StartsWith("[", StringComparison.Ordinal) && trimmedLine.EndsWith("]", StringComparison.Ordinal))
            {
                string pattern = trimmedLine[1..^1].Trim();
                isInSection = IsEditorConfigMatch(pattern, configDirectory, generatedFilePath);
                continue;
            }

            if (!isInSection)
            {
                continue;
            }

            int separatorIndex = trimmedLine.IndexOf('=');
            if (separatorIndex <= 0)
            {
                continue;
            }

            string name = trimmedLine[..separatorIndex].Trim();
            string value = trimmedLine[(separatorIndex + 1)..].Trim();
            if (name.Equals("csharp_style_var_elsewhere", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("csharp_style_var_when_type_is_apparent", StringComparison.OrdinalIgnoreCase) ||
                name.Equals("csharp_style_var_for_built_in_types", StringComparison.OrdinalIgnoreCase))
            {
                preferences[name] = value;
            }
        }
    }

    private static bool IsEditorConfigMatch(string pattern, string configDirectory, string generatedFilePath)
    {
        string relativePath = Path.GetRelativePath(configDirectory, generatedFilePath).Replace('\\', '/');
        pattern = pattern.Replace('\\', '/');
        if (pattern.StartsWith("/", StringComparison.Ordinal))
        {
            pattern = pattern[1..];
        }
        else if (!pattern.Contains('/'))
        {
            pattern = "**/" + pattern;
        }

        var regexPattern = new StringBuilder("^");
        for (int i = 0; i < pattern.Length; i++)
        {
            char character = pattern[i];
            if (character == '*')
            {
                if (i + 1 < pattern.Length && pattern[i + 1] == '*')
                {
                    regexPattern.Append(".*");
                    i++;
                }
                else
                {
                    regexPattern.Append("[^/]*");
                }
            }
            else if (character == '?')
            {
                regexPattern.Append("[^/]");
            }
            else
            {
                regexPattern.Append(Regex.Escape(character.ToString()));
            }
        }

        regexPattern.Append('$');
        return Regex.IsMatch(relativePath, regexPattern.ToString(), RegexOptions.IgnoreCase);
    }
}
