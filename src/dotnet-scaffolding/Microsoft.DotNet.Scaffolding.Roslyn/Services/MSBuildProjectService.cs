// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.Build.Evaluation;
using Microsoft.Build.Exceptions;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Roslyn.Helpers;

namespace Microsoft.DotNet.Scaffolding.Roslyn.Services;

/// <summary>
/// Provides project capabilities, target frameworks, evaluated project references, and properties.
/// </summary>
/// <remarks>
/// Call <see cref="MsBuildInitializer.Initialize"/> before using this service so MSBuild is registered
/// before Microsoft.Build assemblies are loaded.
/// </remarks>
public class MSBuildProjectService : IMSBuildProjectService
{
    private readonly string _projectPath;
    private Project? _project;
    private bool _initialized;
    private readonly object _initLock = new();
    public MSBuildProjectService(string projectPath)
    {
        _projectPath = projectPath;
    }

    /// <summary>
    /// Evaluates Compile items and C# parse options for the project's lowest target framework without running targets.
    /// </summary>
    /// <param name="sourceFiles">Absolute paths of the evaluated Compile items, or an empty list on failure.</param>
    /// <param name="parseOptions">Parse options using the evaluated language version and preprocessor symbols.</param>
    /// <param name="error">The evaluation or compiler-option diagnostic on failure, or null on success.</param>
    /// <returns>True when project evaluation and parse-option validation succeed.</returns>
    public bool TryGetCSharpSources(
        out IReadOnlyList<string> sourceFiles,
        out CSharpParseOptions parseOptions,
        out string? error)
    {
        sourceFiles = [];
        parseOptions = CSharpParseOptions.Default;
        try
        {
            using var projects = new ProjectCollection();
            var project = new Project(_projectPath, null, null, projects);
            var targetFramework = MSBuildProjectServiceHelper.GetLowestTargetFramework(project);
            if (!string.IsNullOrEmpty(targetFramework))
            {
                project.SetGlobalProperty("TargetFramework", targetFramework);
                project.ReevaluateIfNecessary();
            }

            var options = CSharpParseOptions.Default;
            var languageVersion = project.GetPropertyValue("LangVersion");
            if (!string.IsNullOrEmpty(languageVersion))
            {
                if (!LanguageVersionFacts.TryParse(languageVersion, out var version))
                {
                    error = $"Invalid C# language version '{languageVersion}' in '{_projectPath}'.";
                    return false;
                }

                options = options.WithLanguageVersion(version);
            }

            var constants = project.GetPropertyValue("DefineConstants");
            if (!string.IsNullOrEmpty(constants))
            {
                options = options.WithPreprocessorSymbols(
                    constants.Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
            }

            var errors = options.Errors.Where(diagnostic => diagnostic.Severity == Microsoft.CodeAnalysis.DiagnosticSeverity.Error).ToArray();
            if (errors.Length > 0)
            {
                error = string.Join(Environment.NewLine, errors.Select(diagnostic => diagnostic.ToString()));
                return false;
            }

            sourceFiles = project.GetItems("Compile").Select(item => item.GetMetadataValue("FullPath")).ToArray();
            parseOptions = options;
            error = null;
            return true;
        }
        catch (InvalidProjectFileException ex)
        {
            error = ex.Message;
            return false;
        }
    }

    public string? GetLowestTargetFramework(bool refresh = false)
    {
        EnsureInitialized(refresh);
        if (_project is not null)
        {
            return MSBuildProjectServiceHelper.GetLowestTargetFramework(_project);
        }

        return null;
    }

    public IEnumerable<string> GetProjectCapabilities(bool refresh = false)
    {
        EnsureInitialized();
        if (_project is not null)
        {
            return MSBuildProjectServiceHelper.GetProjectCapabilities(_project);
        }

        return [];
    }

    /// <summary>
    /// Gets the absolute paths of evaluated ProjectReference items.
    /// </summary>
    /// <remarks>
    /// Resolves imports, conditions, and property substitutions using a fresh project collection that is disposed after evaluation.
    /// Unlike the cached capabilities evaluation, missing required SDKs or imports cause evaluation to fail.
    /// Check the return value before treating an empty reference list as valid.
    /// </remarks>
    /// <param name="projectReferences">The evaluated reference paths, or an empty list on evaluation failure.</param>
    /// <param name="error">The project evaluation diagnostic on failure, or null on success.</param>
    /// <returns>True if evaluation succeeds, including when there are no references; otherwise, false.</returns>
    public bool TryGetProjectReferences(out IReadOnlyList<string> projectReferences, out string? error)
    {
        try
        {
            // Do not reuse the capabilities evaluation: it permits missing imports.
            using var projects = new ProjectCollection();
            var project = new Project(_projectPath, null, null, projects);
            projectReferences = project.GetItems("ProjectReference")
                .Select(reference => reference.GetMetadataValue("FullPath"))
                .ToList();
            error = null;
            return true;
        }
        catch (InvalidProjectFileException ex)
        {
            projectReferences = [];
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Gets the evaluated items of the given type (for example <c>Compile</c> or <c>PackageReference</c>),
    /// after SDK default globbing, imports, conditions and Remove/Update operations are applied.
    /// </summary>
    /// <param name="itemType">The MSBuild item type to read.</param>
    /// <param name="items">The evaluated (Include, FullPath) pairs, or an empty list on evaluation failure.</param>
    /// <param name="error">The project evaluation diagnostic on failure, or null on success.</param>
    /// <returns>True if evaluation succeeds; otherwise, false.</returns>
    public bool TryGetEvaluatedItems(
        string itemType,
        out IReadOnlyList<(string Include, string FullPath)> items,
        out string? error)
    {
        if (!TryGetEvaluatedItems(itemType, "FullPath", out var withMetadata, out error))
        {
            items = [];
            return false;
        }

        items = withMetadata.Select(item => (item.Include, item.Metadata)).ToList();
        return true;
    }

    /// <summary>
    /// Gets the evaluated items of the given type together with one metadata value
    /// (for example the <c>Version</c> of a <c>PackageReference</c>).
    /// </summary>
    /// <param name="itemType">The MSBuild item type to read.</param>
    /// <param name="metadataName">The metadata to read; empty string when the item has none.</param>
    /// <param name="items">The evaluated (Include, Metadata) pairs, or an empty list on evaluation failure.</param>
    /// <param name="error">The project evaluation diagnostic on failure, or null on success.</param>
    /// <returns>True if evaluation succeeds; otherwise, false.</returns>
    public bool TryGetEvaluatedItems(
        string itemType,
        string metadataName,
        out IReadOnlyList<(string Include, string Metadata)> items,
        out string? error)
    {
        try
        {
            using var projects = new ProjectCollection();
            var project = new Project(_projectPath, null, null, projects);
            items = project.GetItems(itemType)
                .Select(item => (item.EvaluatedInclude, item.GetMetadataValue(metadataName)))
                .ToList();
            error = null;
            return true;
        }
        catch (InvalidProjectFileException ex)
        {
            items = [];
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Gets the evaluated values of the requested MSBuild properties.
    /// </summary>
    /// <remarks>
    /// Resolves imports, conditions, and property substitutions using a fresh project collection that is disposed after evaluation.
    /// Missing required SDKs or imports cause evaluation to fail.
    /// </remarks>
    /// <param name="propertyNames">The names of the properties to evaluate.</param>
    /// <param name="propertyValues">
    /// A case-insensitive dictionary of requested properties, or an empty dictionary on evaluation failure.
    /// Properties that are not defined have empty string values.
    /// </param>
    /// <param name="error">The project evaluation diagnostic on failure, or null on success.</param>
    /// <returns>True if evaluation succeeds; otherwise, false.</returns>
    public bool TryGetEvaluatedProperties(
        IEnumerable<string> propertyNames,
        out IReadOnlyDictionary<string, string> propertyValues,
        out string? error)
    {
        try
        {
            using var projects = new ProjectCollection();
            var project = new Project(_projectPath, null, null, projects);
            propertyValues = propertyNames.ToDictionary(
                propertyName => propertyName,
                project.GetPropertyValue,
                StringComparer.OrdinalIgnoreCase);
            error = null;
            return true;
        }
        catch (InvalidProjectFileException ex)
        {
            propertyValues = new Dictionary<string, string>();
            error = ex.Message;
            return false;
        }
    }

    /// <summary>
    /// Gets the evaluated items of the requested item types.
    /// </summary>
    /// <remarks>
    /// Resolves imports, conditions, globs, and property substitutions using a fresh project collection that is disposed after evaluation.
    /// Missing required SDKs or imports cause evaluation to fail.
    /// </remarks>
    /// <param name="itemTypes">The item types to return, e.g. 'PackageReference'.</param>
    /// <param name="items">The evaluated items in evaluation order, or an empty list on evaluation failure.</param>
    /// <param name="error">The project evaluation diagnostic on failure, or null on success.</param>
    /// <returns>True if evaluation succeeds, including when there are no matching items; otherwise, false.</returns>
    public bool TryGetEvaluatedItems(
        IEnumerable<string> itemTypes,
        out IReadOnlyList<EvaluatedProjectItem> items,
        out string? error)
    {
        try
        {
            using var projects = new ProjectCollection();
            var project = new Project(_projectPath, null, null, projects);
            items = itemTypes
                .SelectMany(project.GetItems)
                .Select(item => new EvaluatedProjectItem(item.ItemType, item.EvaluatedInclude, item.Xml.ContainingProject.FullPath))
                .ToList();
            error = null;
            return true;
        }
        catch (InvalidProjectFileException ex)
        {
            items = [];
            error = ex.Message;
            return false;
        }
    }

    private void Initialize(bool refresh = false)
    {
        lock (_initLock)
        {
            if (_initialized)
            {
                return;
            }

            if (_project is not null && !refresh)
            {
                return;
            }

            try
            {
                //try loading MSBuild project the faster way.
                _project = new Project(_projectPath, null, null, new ProjectCollection(), ProjectLoadSettings.IgnoreMissingImports);
            }
            catch (Exception) { }
        }
    }

    private void EnsureInitialized(bool refresh = false)
    {
        if (!_initialized)
        {
            Initialize(refresh);
        }

        _initialized = true;
    }
}
