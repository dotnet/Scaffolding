// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.Extensions.Logging;
using AspNetConstants = Microsoft.DotNet.Tools.Scaffold.AspNet.Common.Constants;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;

internal enum ReferencedProjectLookupStatus
{
    Found,
    NotFound,
    Ambiguous
}

internal sealed record ReferencedProjectLookupResult(ReferencedProjectLookupStatus Status, INamedTypeSymbol? Symbol = null)
{
    internal Compilation? Compilation { get; init; }
}

/// <summary>
/// Fallback lookup in source projects visible to the target project's compilation.
/// </summary>
internal static class ReferencedProjectModelResolver
{
    internal static async Task<ReferencedProjectLookupResult> FindModelAsync(string projectPath, string modelName, ILogger logger, CancellationToken cancellationToken = default)
    {
        var results = await ResolveAsync(projectPath, modelName, null, logger, cancellationToken);
        return results.Model;
    }

    // Resolve both local misses together, so at most one MSBuild workspace is opened.
    internal static async Task<(ReferencedProjectLookupResult Model, ReferencedProjectLookupResult Context)> ResolveAsync(
        string projectPath, string? modelName, string? contextName, ILogger logger, CancellationToken cancellationToken = default,
        Func<CancellationToken, Task<Project>>? loadProject = null, string? targetFramework = null)
    {
        var notFound = new ReferencedProjectLookupResult(ReferencedProjectLookupStatus.NotFound);
        if (string.IsNullOrEmpty(modelName) && string.IsNullOrEmpty(contextName))
        {
            return (notFound, notFound);
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (loadProject is not null)
        {
            return await ResolveProjectAsync(await loadProject(cancellationToken), modelName, contextName, logger, cancellationToken);
        }

        return await ResolveWithMSBuildAsync(Path.GetFullPath(projectPath), modelName, contextName, logger, cancellationToken, targetFramework);
    }

    // Keep MSBuild workspace types off the local-only path.
    private static async Task<(ReferencedProjectLookupResult Model, ReferencedProjectLookupResult Context)> ResolveWithMSBuildAsync(
        string projectPath, string? modelName, string? contextName, ILogger logger, CancellationToken cancellationToken, string? targetFramework)
    {
        var properties = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(targetFramework))
        {
            properties["TargetFramework"] = targetFramework;
        }

        using var workspace = MSBuildWorkspace.Create(properties);
        workspace.LoadMetadataForReferencedProjects = false;
        return await ResolveWorkspaceAsync(workspace,
            token => workspace.OpenProjectAsync(projectPath, cancellationToken: token),
            modelName, contextName, logger, cancellationToken);
    }

    internal static async Task<(ReferencedProjectLookupResult Model, ReferencedProjectLookupResult Context)> ResolveWorkspaceAsync(
        MSBuildWorkspace workspace, Func<CancellationToken, Task<Project>> loadProject,
        string? modelName, string? contextName, ILogger logger, CancellationToken cancellationToken = default)
    {
        var failures = new System.Collections.Concurrent.ConcurrentQueue<string>();
        using var registration = workspace.RegisterWorkspaceFailedHandler(e =>
        {
            if (e.Diagnostic.Kind == WorkspaceDiagnosticKind.Failure)
            {
                failures.Enqueue(e.Diagnostic.Message);
            }
        });
        var project = await loadProject(cancellationToken);
        var results = await ResolveProjectAsync(project, modelName, contextName, logger, cancellationToken);
        if (!failures.IsEmpty)
        {
            throw new InvalidOperationException($"Referenced project could not be loaded: {string.Join(Environment.NewLine, failures)}");
        }

        return results;
    }

    private static async Task<(ReferencedProjectLookupResult Model, ReferencedProjectLookupResult Context)> ResolveProjectAsync(
        Project project, string? modelName, string? contextName, ILogger logger, CancellationToken cancellationToken)
    {
        // Even a context-only lookup must reject an unavailable compilation rather than create a context.
        var compilation = await project.GetCompilationAsync(cancellationToken)
            ?? throw new InvalidOperationException("Referenced project compilation is unavailable.");
        var types = GetReferencedTypes(compilation);
        var modelMatches = types.Where(t => !string.IsNullOrEmpty(modelName) && IsNameMatch(t, modelName!, modelName!.Contains('.'))).ToList();
        var contextMatches = types.Where(t => !string.IsNullOrEmpty(contextName) &&
            t.Name.Equals(contextName, StringComparison.OrdinalIgnoreCase) && IsDbContext(t)).ToList();
        return (SelectSingleMatch(modelMatches, modelName ?? string.Empty, logger),
            SelectSingleMatch(contextMatches, contextName ?? string.Empty, logger, isContext: true) with { Compilation = compilation });
    }

    internal static async Task<IReadOnlyList<INamedTypeSymbol>> FindMatchesAsync(Project rootProject, string modelName, CancellationToken cancellationToken = default)
    {
        var compilation = await rootProject.GetCompilationAsync(cancellationToken)
            ?? throw new InvalidOperationException("Referenced project compilation is unavailable.");
        return GetReferencedTypes(compilation).Where(t => IsNameMatch(t, modelName, modelName.Contains('.'))).ToList();
    }

    private static IReadOnlyList<INamedTypeSymbol> GetReferencedTypes(Compilation compilation)
    {
        var types = new List<INamedTypeSymbol>();
        foreach (var reference in compilation.References.OfType<CompilationReference>())
        {
            if (!reference.Properties.Aliases.IsDefaultOrEmpty && !reference.Properties.Aliases.Contains("global"))
            {
                continue;
            }

            if (compilation.GetAssemblyOrModuleSymbol(reference) is not IAssemblySymbol assembly)
            {
                throw new InvalidOperationException("Referenced project assembly is unavailable.");
            }

            foreach (var type in GetTopLevelTypes(assembly.GlobalNamespace))
            {
                if (IsCandidate(type) && !types.Contains(type, SymbolEqualityComparer.Default))
                {
                    types.Add(type);
                }
            }
        }

        return types.OrderBy(t => t.ContainingAssembly.Name, StringComparer.Ordinal)
            .ThenBy(t => t.ToDisplayString(), StringComparer.Ordinal).ToList();
    }

    internal static ReferencedProjectLookupResult SelectSingleMatch(IReadOnlyList<INamedTypeSymbol> matches, string name, ILogger logger, bool isContext = false)
    {
        if (matches.Count == 1)
        {
            return new(ReferencedProjectLookupStatus.Found, matches[0]);
        }

        if (matches.Count > 1)
        {
            var candidates = string.Join(", ", matches.Select(t => $"'{t.ToDisplayString()}' ({t.ContainingAssembly.Name})"));
            var option = isContext ? AspNetConstants.CliOptions.DataContextOption : AspNetConstants.CliOptions.ModelCliOption;
            var advice = isContext ? "Use a unique DbContext class name." : "Use a fully qualified class name.";
            logger.LogError($"Multiple classes match {option} '{name}' in referenced projects: {candidates}. {advice}");
            return new(ReferencedProjectLookupStatus.Ambiguous);
        }

        return new(ReferencedProjectLookupStatus.NotFound);
    }

    private static bool IsDbContext(INamedTypeSymbol type)
    {
        for (var baseType = type.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (baseType.ToDisplayString() == "Microsoft.EntityFrameworkCore.DbContext")
            {
                return true;
            }
        }

        return false;
    }

    internal static string? FindDbSetName(INamedTypeSymbol context, string? modelFullName, Compilation compilation)
    {
        var hiddenNames = new HashSet<string>(StringComparer.Ordinal);
        for (INamedTypeSymbol? type = context; type is not null; type = type.BaseType)
        {
            var members = type.GetMembers()
                .Where(member => compilation.IsSymbolAccessibleWithin(member, compilation.Assembly)).ToArray();
            foreach (var property in members.OfType<IPropertySymbol>())
            {
                if (!hiddenNames.Contains(property.Name) && !property.IsStatic && !property.IsIndexer &&
                    property.GetMethod is not null &&
                    compilation.IsSymbolAccessibleWithin(property.GetMethod, compilation.Assembly) &&
                    property.Type is INamedTypeSymbol propertyType && propertyType.Arity == 1 &&
                    propertyType.OriginalDefinition.ToDisplayString() == "Microsoft.EntityFrameworkCore.DbSet<TEntity>" &&
                    propertyType.TypeArguments[0].ToDisplayString() == modelFullName)
                {
                    return Microsoft.CodeAnalysis.CSharp.SyntaxFacts.GetKeywordKind(property.Name) != Microsoft.CodeAnalysis.CSharp.SyntaxKind.None
                        ? "@" + property.Name
                        : property.Name;
                }
            }

            hiddenNames.UnionWith(members.Select(member => member.Name));
        }

        return null;
    }

    private static IEnumerable<INamedTypeSymbol> GetTopLevelTypes(INamespaceSymbol namespaceSymbol)
    {
        foreach (var type in namespaceSymbol.GetTypeMembers())
        {
            yield return type;
        }

        foreach (var childNamespace in namespaceSymbol.GetNamespaceMembers())
        {
            foreach (var type in GetTopLevelTypes(childNamespace))
            {
                yield return type;
            }
        }
    }

    private static bool IsCandidate(INamedTypeSymbol type) => type.TypeKind == TypeKind.Class &&
        !type.IsRecord && !type.IsImplicitlyDeclared && type.Arity == 0 && type.DeclaredAccessibility == Accessibility.Public;

    private static bool IsNameMatch(INamedTypeSymbol type, string name, bool qualified) => qualified
        ? type.ToDisplayString().Equals(name, StringComparison.Ordinal)
        : type.Name.Equals(name, StringComparison.OrdinalIgnoreCase);
}
