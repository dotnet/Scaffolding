// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.DotNet.Scaffolding.CodeModification;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Core.Steps;
using Microsoft.DotNet.Scaffolding.TextTemplating.DbContext;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Models;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;

/// <summary>
/// Scaffold step that adds a missing DbSet property to an existing DbContext class.
/// This is needed when a pre-existing DbContext is selected for CRUD scaffolding but does
/// not yet contain a DbSet property for the model being scaffolded.
/// EF controller contexts are edited through their exact source declaration and owning project.
/// Other scaffolders retain the <see cref="CodeModificationStep"/> configuration path.
/// </summary>
internal class AddDbSetToExistingContextStep : ScaffoldStep
{
    /// <summary>
    /// Path to the .csproj of the project being scaffolded. Required to open the Roslyn workspace.
    /// </summary>
    public string? ProjectPath { get; set; }

    /// <summary>
    /// Code change options forwarded to the underlying <see cref="CodeModificationStep"/>.
    /// Defaults to an empty list, which is correct when no option-filtered blocks are defined.
    /// </summary>
    public IList<string> CodeChangeOptions { get; set; } = [];

    private readonly ILogger _logger;

    public AddDbSetToExistingContextStep(ILogger<AddDbSetToExistingContextStep> logger)
    {
        _logger = logger;
    }

    public override async Task<bool> ExecuteAsync(ScaffolderContext context, CancellationToken cancellationToken = default)
    {
        if (!context.Properties.TryGetValue(nameof(DbContextProperties), out object? dbContextPropertiesObj) ||
            dbContextPropertiesObj is not DbContextProperties dbContextProperties)
        {
            return true;
        }

        string? dbContextPath = dbContextProperties.DbContextPath;
        string? dbSetStatement = dbContextProperties.DbSetStatement;

        if (!string.IsNullOrWhiteSpace(dbSetStatement) &&
            context.Properties.TryGetValue(nameof(EfControllerModel), out var controllerModel) &&
            controllerModel is EfControllerModel efModel &&
            efModel.DbContextInfo.RegistrationTypeName is not null)
        {
            return await AddControllerDbSetAsync(efModel, cancellationToken);
        }

        // Only act when:
        //   The target file already exists on disk (existing context — new contexts are
        //     handled by WithDbContextStep via its T4 template which already includes the DbSet).
        //   A DbSet statement was produced (only set when GetDbContextInfo found no existing DbSet).
        //   The project path is available to initialise the Roslyn workspace.
        if (string.IsNullOrEmpty(dbContextPath) || !File.Exists(dbContextPath) || string.IsNullOrWhiteSpace(dbSetStatement) || string.IsNullOrEmpty(ProjectPath))
        {
            return true;
        }

        dbSetStatement = NormalizeDbSetStatement(dbSetStatement);
        if (string.IsNullOrWhiteSpace(dbSetStatement))
        {
            return true;
        }

        // Fast pre-check: if the DbSet property is already present in the file
        // (e.g. because WithDbContextStep just created the file with the DbSet included),
        // skip the modification pass to avoid a redundant Roslyn workspace update.
        string fileContent = await File.ReadAllTextAsync(dbContextPath, cancellationToken);
        if (DbSetAlreadyPresent(fileContent, dbSetStatement))
        {
            return true;
        }

        string dbContextFileName = Path.GetFileName(dbContextPath);
        string configJson = BuildCodeModifierConfig(dbContextFileName, dbSetStatement);

        _logger.LogInformation($"Adding DbSet property to '{dbContextFileName}'...");

        CodeModificationStep codeModificationStep = new CodeModificationStep(NullLogger<CodeModificationStep>.Instance)
        {
            CodeModifierConfigJsonText = configJson,
            ProjectPath = ProjectPath,
            CodeChangeOptions = CodeChangeOptions
        };

        bool result = await codeModificationStep.ExecuteAsync(context, cancellationToken);
        if (!result)
        {
            _logger.LogError($"Failed to add '{dbSetStatement}' to '{dbContextFileName}'.");
        }

        return result;
    }

    private async Task<bool> AddControllerDbSetAsync(EfControllerModel model, CancellationToken cancellationToken)
    {
        var path = model.DbContextInfo.DbContextClassPath;
        var service = model.ProjectInfo.CodeService;
        var modelName = model.ModelInfo.ModelFullName;
        var name = model.DbContextInfo.EntitySetVariableName;
        if (service is null || string.IsNullOrEmpty(path) || string.IsNullOrEmpty(modelName) || string.IsNullOrEmpty(name))
        {
            _logger.LogError("Cannot insert DbSet: the context source, model, or code service is unavailable.");
            return false;
        }
        try
        {
            var solution = (await service.GetWorkspaceAsync())?.CurrentSolution;
            var documents = solution?.GetDocumentIdsWithFilePath(path).Select(id => solution.GetDocument(id))
                .OfType<Document>().ToList();
            if (documents is null || documents.Count == 0 || !File.Exists(path))
            {
                _logger.LogError($"Cannot find the source document for DbContext '{path}'.");
                return false;
            }

            // Resolve the declaration in its owning project, not by filename in the web project.
            foreach (var document in documents)
            {
                var root = await document.GetSyntaxRootAsync(cancellationToken);
                var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
                var declaration = root?.DescendantNodes().OfType<ClassDeclarationSyntax>().FirstOrDefault(candidate =>
                    semanticModel?.GetDeclaredSymbol(candidate, cancellationToken)?.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) ==
                    model.DbContextInfo.RegistrationTypeName);
                if (declaration is null)
                {
                    continue;
                }

                var entityType = semanticModel!.Compilation.GetTypeByMetadataName(model.ModelInfo.ModelMetadataName ?? modelName);
                if (entityType is null ||
                    !semanticModel.Compilation.IsSymbolAccessibleWithin(entityType, semanticModel.Compilation.Assembly))
                {
                    _logger.LogError($"Model '{model.ModelInfo.ModelFullName}' is not accessible from DbContext project '{document.Project.FilePath}'.");
                    return false;
                }
                if (declaration.Members.OfType<PropertyDeclarationSyntax>().Any(property => property.Identifier.ValueText == name))
                {
                    _logger.LogError($"Cannot insert DbSet '{name}' into '{path}': the member already exists.");
                    return false;
                }
                var property = SyntaxFactory.ParseMemberDeclaration(
                    $"public global::Microsoft.EntityFrameworkCore.DbSet<{entityType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}> {name} {{ get; set; }} = default!;");
                if (property is null || property.ContainsDiagnostics)
                {
                    _logger.LogError($"Cannot construct DbSet '{name}' for '{path}'.");
                    return false;
                }
                var updated = document.WithSyntaxRoot(root!.ReplaceNode(declaration,
                    declaration.AddMembers(property.WithAdditionalAnnotations(Formatter.Annotation))));
                updated = await Formatter.FormatAsync(updated, Formatter.Annotation, cancellationToken: cancellationToken);
                var expected = (await updated.GetTextAsync(cancellationToken)).ToString();
                if (!service.TryApplyChanges(updated.Project.Solution) ||
                    await File.ReadAllTextAsync(path, cancellationToken) != expected)
                {
                    _logger.LogError($"Failed to persist DbSet '{name}' in '{path}'.");
                    return false;
                }
                _logger.LogInformation($"Added DbSet '{name}' to '{path}'.");
                return true;
            }

            _logger.LogError($"Cannot find DbContext '{model.DbContextInfo.RegistrationTypeName}' in '{path}'.");
            return false;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            _logger.LogError(ex, "Failed to modify DbContext '{Path}': {Message}", path, ex.Message);
            return false;
        }
    }

    /// <summary>
    /// Builds a <see cref="CodeModificationStep"/>-compatible JSON config that instructs
    /// to insert <paramref name="dbSetStatement"/> as a class property via
    /// <c>ClassProperties</c>. Duplicate detection is built into DocumentBuilder.
    /// </summary>
    internal static string BuildCodeModifierConfig(string dbContextFileName, string dbSetStatement)
    {
        dbSetStatement = NormalizeDbSetStatement(dbSetStatement);

        object config = new
        {
            Files = new[]
            {
                new
                {
                    FileName = dbContextFileName,
                    ClassProperties = new[]
                    {
                        new { Block = dbSetStatement }
                    }
                }
            }
        };

        return JsonSerializer.Serialize(config);
    }

    internal static string NormalizeDbSetStatement(string dbSetStatement)
    {
        if (string.IsNullOrWhiteSpace(dbSetStatement))
        {
            return string.Empty;
        }

        string normalized = dbSetStatement.Trim();
        normalized = normalized.TrimEnd(';').TrimEnd();
        return string.IsNullOrWhiteSpace(normalized) ? string.Empty : $"{normalized};";
    }

    /// <summary>
    /// Returns <c>true</c> when <paramref name="fileContent"/> already contains a
    /// <c>DbSet&lt;T&gt;</c> property for the same type as <paramref name="dbSetStatement"/>
    /// would introduce, preventing a duplicate insertion.
    /// </summary>
    internal static bool DbSetAlreadyPresent(string fileContent, string dbSetStatement)
    {
        // dbSetStatement looks like:
        //   "public DbSet<Full.Type.Name> TypeName { get; set; } = default!;"
        // Extract "DbSet<Full.Type.Name>" to check whether the file already has it.
        int start = dbSetStatement.IndexOf("DbSet<", StringComparison.Ordinal);
        int end = start >= 0 ? dbSetStatement.IndexOf('>', start) : -1;
        if (start < 0 || end < 0)
        {
            return false;
        }

        string dbSetMarker = dbSetStatement[start..(end + 1)];
        return fileContent.Contains(dbSetMarker, StringComparison.Ordinal);
    }
}

