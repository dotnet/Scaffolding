// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Text;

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
        var options = GetEditorConfigOptions(project, fullGeneratedFilePath);
        return (
            GetBooleanPreference(options, "csharp_style_var_elsewhere"),
            GetBooleanPreference(options, "csharp_style_var_when_type_is_apparent"),
            GetBooleanPreference(options, "csharp_style_var_for_built_in_types"));
    }

    private static bool GetBooleanPreference(AnalyzerConfigOptions options, string key)
    {
        if (!options.TryGetValue(key, out string value))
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

    private static AnalyzerConfigOptions GetEditorConfigOptions(Microsoft.CodeAnalysis.Project project, string generatedFilePath)
    {
        string currentDirectory = Path.GetDirectoryName(generatedFilePath);
        var editorConfigPaths = new List<string>();
        if (!string.IsNullOrEmpty(currentDirectory))
        {
            for (string directory = Path.GetFullPath(currentDirectory); directory is not null; directory = Path.GetDirectoryName(directory))
            {
                string editorConfigPath = Path.Combine(directory, ".editorconfig");
                if (File.Exists(editorConfigPath))
                {
                    editorConfigPaths.Add(editorConfigPath);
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
        }

        Solution solution = project.Solution;
        var existingConfigPaths = project.AnalyzerConfigDocuments
            .Where(document => !string.IsNullOrEmpty(document.FilePath))
            .Select(document => Path.GetFullPath(document.FilePath))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        foreach (string editorConfigPath in editorConfigPaths)
        {
            string fullEditorConfigPath = Path.GetFullPath(editorConfigPath);
            if (existingConfigPaths.Add(fullEditorConfigPath))
            {
                solution = solution.AddAnalyzerConfigDocument(
                    DocumentId.CreateNewId(project.Id),
                    Path.GetFileName(editorConfigPath),
                    SourceText.From(File.ReadAllText(editorConfigPath)),
                    filePath: fullEditorConfigPath);
            }
        }

        Microsoft.CodeAnalysis.Project projectWithDiskConfigs = solution.GetProject(project.Id);
        return projectWithDiskConfigs.AnalyzerOptions.AnalyzerConfigOptionsProvider.GetOptions(
            CSharpSyntaxTree.ParseText(string.Empty, path: generatedFilePath));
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

}
