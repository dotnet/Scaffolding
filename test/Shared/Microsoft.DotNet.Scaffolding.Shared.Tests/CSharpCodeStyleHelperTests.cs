// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.DotNet.Scaffolding.Shared.CodeModifier;
using Xunit;

namespace Microsoft.DotNet.Scaffolding.Shared.Tests;

public class CSharpCodeStyleHelperTests
{
    [Theory]
    [InlineData("true", "true", true, true)]
    [InlineData("false", "false", false, false)]
    [InlineData("true", "false", true, false)]
    [InlineData("unset", "unset", true, true)]
    public void GetVarPreferences_UsesEditorConfig(
        string preferVarElsewhere,
        string preferVarWhenTypeIsApparent,
        bool expectedElsewhere,
        bool expectedWhenTypeIsApparent)
    {
        string projectDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string projectPath = Path.Combine(projectDirectory, "Test.csproj");
        string editorConfigPath = Path.Combine(projectDirectory, ".editorconfig");
        string generatedFilePath = Path.Combine(projectDirectory, "Areas", "Identity", "Pages", "Account", "Register.cshtml.cs");

        using var workspace = new AdhocWorkspace();
        var projectId = ProjectId.CreateNewId();
        var project = Microsoft.CodeAnalysis.ProjectInfo.Create(
            projectId,
            VersionStamp.Create(),
            "Test",
            "Test",
            LanguageNames.CSharp,
            filePath: projectPath);
        var solution = workspace.CurrentSolution
            .AddProject(project)
            .AddAnalyzerConfigDocument(
                DocumentId.CreateNewId(projectId),
                ".editorconfig",
                SourceText.From(
                    $"root = true\n\n[*.cs]\ncsharp_style_var_elsewhere = {preferVarElsewhere}:suggestion\ncsharp_style_var_when_type_is_apparent = {preferVarWhenTypeIsApparent}:suggestion\n"),
                filePath: editorConfigPath);

        Assert.True(workspace.TryApplyChanges(solution));

        var preferences = CSharpCodeStyleHelper.GetVarPreferences(workspace, projectPath, generatedFilePath);

        Assert.Equal(expectedElsewhere, preferences.PreferVarElsewhere);
        Assert.Equal(expectedWhenTypeIsApparent, preferences.PreferVarWhenTypeIsApparent);
    }

    [Fact]
    public void GetVarPreferences_WithoutEditorConfig_PreservesVarOutput()
    {
        string projectDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
        string projectPath = Path.Combine(projectDirectory, "Test.csproj");
        string generatedFilePath = Path.Combine(projectDirectory, "Areas", "Identity", "Pages", "Account", "Register.cshtml.cs");

        using var workspace = new AdhocWorkspace();
        var project = Microsoft.CodeAnalysis.ProjectInfo.Create(
            ProjectId.CreateNewId(),
            VersionStamp.Create(),
            "Test",
            "Test",
            LanguageNames.CSharp,
            filePath: projectPath);
        Assert.True(workspace.TryApplyChanges(workspace.CurrentSolution.AddProject(project)));

        var preferences = CSharpCodeStyleHelper.GetVarPreferences(workspace, projectPath, generatedFilePath);

        Assert.True(preferences.PreferVarElsewhere);
        Assert.True(preferences.PreferVarWhenTypeIsApparent);
    }
}
