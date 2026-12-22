// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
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
            throw new InvalidOperationException($"The EditorConfig value '{value}' for '{key}' is not a boolean preference.");
        }

        return preferVar;
    }
}
