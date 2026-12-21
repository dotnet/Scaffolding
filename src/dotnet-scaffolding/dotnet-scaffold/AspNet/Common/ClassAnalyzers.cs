// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.DotNet.Scaffolding.CodeModification.Helpers;
using Microsoft.DotNet.Scaffolding.Roslyn.Services;
using Microsoft.DotNet.Scaffolding.Roslyn.Extensions;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;
using Microsoft.Extensions.Logging;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.Common;

/// <summary>
/// Provides static methods for analyzing classes related to Entity Framework DbContext and model classes.
/// </summary>
internal static class ClassAnalyzers
{
    internal static ModelInfo? GetValidatedModelInfo(
        ISymbol? symbol, string modelName, ILogger logger, Compilation consumer, bool validateAllProperties = true)
    {
        if (symbol is not null)
        {
            var modelInfo = GetModelClassInfo(symbol);
            if (ValidateModelForCrudScaffolders(modelInfo, logger))
            {
                var consumedModel = GetConsumerType(symbol, consumer);
                if (consumedModel is null)
                {
                    logger.LogError($"Unable to resolve model '{symbol.ToDisplayString()}' in the target project's compilation.");
                    return null;
                }
                var efModelProperties = EfDbContextHelpers.GetModelProperties(consumedModel);
                if (efModelProperties is not null && efModelProperties.AllModelProperties.Any(property =>
                    (validateAllProperties || SymbolEqualityComparer.Default.Equals(property, efModelProperties.PrimaryKeyProperty)) &&
                    (property.IsStatic || property.IsIndexer || property.GetMethod is null ||
                    !consumer.IsSymbolAccessibleWithin(property.GetMethod, consumer.Assembly, consumedModel))))
                {
                    logger.LogError($"Model '{symbol.ToDisplayString()}' has properties that cannot be read from the target project.");
                    return null;
                }
                modelInfo.ModelTypeReference = consumedModel.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat);
                return modelInfo;
            }
        }

        logger.LogError($"Invalid {Constants.CliOptions.ModelCliOption} '{modelName}'");
        return null;
    }

    internal static async Task<Compilation?> GetConsumerCompilationAsync(ProjectInfo projectInfo)
    {
        var project = (await projectInfo.CodeService!.GetWorkspaceAsync())?.CurrentSolution.GetProject(projectInfo.ProjectPath);
        return project is null ? null : await project.GetCompilationAsync();
    }

    internal static async Task<bool> CanCreateDbContextAsync(
        CodeService codeService, string projectPath, string contextName, ILogger logger)
    {
        if (await codeService.GetWorkspaceAsync() is MSBuildWorkspace)
        {
            return true;
        }

        var projectService = new MSBuildProjectService(projectPath);
        if (!projectService.TryGetProjectReferences(out var references, out var error) ||
            !projectService.TryGetEvaluatedProperties(["TargetFramework", "TargetFrameworks"], out var properties, out error))
        {
            logger.LogError($"Cannot create DbContext '{contextName}': project references could not be evaluated. " +
                $"Fix project loading and retry scaffolding. {error}");
            return false;
        }
        // An outer multi-target evaluation can omit references conditioned on TargetFramework.
        if (references.Count > 0 ||
            (string.IsNullOrEmpty(properties["TargetFramework"]) && !string.IsNullOrEmpty(properties["TargetFrameworks"])))
        {
            logger.LogError($"Cannot create DbContext '{contextName}': fallback discovery cannot search referenced projects. " +
                "Fix MSBuild workspace loading and retry scaffolding to reuse an existing context.");
            return false;
        }

        return true;
    }

    internal static bool TryResolveClass(
        IEnumerable<ISymbol> classes, string name, Compilation consumer, ILogger logger, out INamedTypeSymbol? symbol)
    {
        var matches = classes.OfType<INamedTypeSymbol>().Where(candidate =>
            (name.Contains('.') ? candidate.ToDisplayString() : candidate.Name).Equals(name, StringComparison.OrdinalIgnoreCase) ||
            (name.Contains('.') && GetMetadataName(candidate).Equals(name, StringComparison.OrdinalIgnoreCase))).ToList();
        var local = matches.Where(candidate => candidate.ContainingAssembly.Identity.Equals(consumer.Assembly.Identity)).ToList();
        if (local.Count > 0)
        {
            matches = [local[0]];
        }
        else if (matches.Count > 0)
        {
            matches.RemoveAll(candidate =>
                GetConsumerType(candidate, consumer) is not INamedTypeSymbol consumedType ||
                !consumer.IsSymbolAccessibleWithin(consumedType, consumer.Assembly));
            if (matches.Count == 0)
            {
                symbol = null;
                logger.LogError($"Type '{name}' is not accessible from the target project.");
                return false;
            }
        }

        symbol = null;
        if (matches.Count > 1)
        {
            logger.LogError($"Ambiguous type '{name}'. Specify a namespace-qualified name.");
            return false;
        }
        if (matches.Count == 0)
        {
            return true;
        }

        var selected = matches[0];
        var consumedType = GetConsumerType(selected, consumer);
        if (consumedType is null || !consumer.IsSymbolAccessibleWithin(consumedType, consumer.Assembly))
        {
            logger.LogError($"Type '{selected.ToDisplayString()}' is not accessible from the target project.");
            return false;
        }

        symbol = selected;
        return true;
    }

    private static INamedTypeSymbol? GetConsumerType(ISymbol symbol, Compilation consumer)
    {
        var assembly = symbol.ContainingAssembly.Identity.Equals(consumer.Assembly.Identity)
            ? consumer.Assembly
            : consumer.SourceModule.ReferencedAssemblySymbols.FirstOrDefault(
                candidate => candidate.Identity.Equals(symbol.ContainingAssembly.Identity));
        return assembly?.GetTypeByMetadataName(GetMetadataName(symbol));
    }

    private static string GetMetadataName(ISymbol symbol) => symbol.ContainingSymbol switch
    {
        INamespaceSymbol { IsGlobalNamespace: false } ns => $"{GetMetadataName(ns)}.{symbol.MetadataName}",
        INamedTypeSymbol type => $"{GetMetadataName(type)}+{symbol.MetadataName}",
        _ => symbol.MetadataName
    };

    internal static bool ValidateControllerTypes(
        INamedTypeSymbol model, INamedTypeSymbol context, Compilation consumer, DbContextInfo contextInfo, ILogger logger)
    {
        var consumedContext = GetConsumerType(context, consumer);
        var consumedModel = GetConsumerType(model, consumer);
        var efContext = consumer.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.DbContext");
        var efSet = consumer.GetTypeByMetadataName("Microsoft.EntityFrameworkCore.DbSet`1");
        var current = consumedContext;
        while (current is not null && !SymbolEqualityComparer.Default.Equals(current, efContext))
        {
            current = current.BaseType;
        }
        if (current is null || consumedContext is null || consumedModel is null || efSet is null)
        {
            logger.LogError($"Type '{context.ToDisplayString()}' must derive from Microsoft.EntityFrameworkCore.DbContext.");
            return false;
        }

        var accessibleNames = new HashSet<string>(StringComparer.Ordinal);
        bool memberNameInUse = false;
        IPropertySymbol? unreadableSet = null;
        for (current = consumedContext; current is not null; current = current.BaseType)
        {
            foreach (var member in current.GetMembers())
            {
                memberNameInUse |= member.Name == model.Name;
                if (accessibleNames.Contains(member.Name))
                {
                    continue;
                }
                if (consumer.IsSymbolAccessibleWithin(member, consumer.Assembly, consumedContext))
                {
                    accessibleNames.Add(member.Name);
                }
                if (member is not IPropertySymbol property ||
                    property.Type is not INamedTypeSymbol propertyType ||
                    !SymbolEqualityComparer.Default.Equals(propertyType.OriginalDefinition, efSet) ||
                    !SymbolEqualityComparer.Default.Equals(propertyType.TypeArguments[0], consumedModel))
                {
                    continue;
                }

                if (property.IsStatic || property.IsIndexer || property.GetMethod is null ||
                    !consumer.IsSymbolAccessibleWithin(property.GetMethod, consumer.Assembly, consumedContext))
                {
                    unreadableSet ??= property;
                    continue;
                }
                contextInfo.EntitySetVariableName = ToMemberAccessName(property.Name);
                contextInfo.NewDbSetStatement = null;
                return true;
            }
        }

        if (unreadableSet is not null)
        {
            logger.LogError($"DbSet '{unreadableSet.Name}' on '{context.ToDisplayString()}' must be readable from the target project.");
            return false;
        }

        // A missing set can be inserted, but never over an existing member with that name.
        if (memberNameInUse)
        {
            logger.LogError($"Cannot add DbSet '{model.Name}' to '{context.ToDisplayString()}': the member name is already in use.");
            return false;
        }
        contextInfo.EntitySetVariableName = model.Name;
        contextInfo.NewDbSetStatement = $"public DbSet<{model.ToDisplayString()}> {model.Name} {{ get; set; }} = default!;";
        return true;
    }

    private static string ToMemberAccessName(string name) =>
        SyntaxFacts.GetKeywordKind(name) != SyntaxKind.None ? "@" + name : name;

    /// <summary>
    /// Gets information about a DbContext, either existing or to be created, including its name, path, namespace, and entity set variable.
    /// </summary>
    /// <param name="projectPath">The path to the project.</param>
    /// <param name="existingDbContextClass">The symbol representing an existing DbContext class, or null if creating a new one.</param>
    /// <param name="dbContextClassName">The name of the DbContext class to use or create.</param>
    /// <param name="dbProvider">The database provider (e.g., SQL Server, SQLite).</param>
    /// <param name="modelInfo">Optional model information for generating entity set variable or DbSet statement.</param>
    /// <returns>A <see cref="DbContextInfo"/> object with details about the DbContext.</returns>
    internal static DbContextInfo GetDbContextInfo(
        string projectPath,
        ISymbol? existingDbContextClass,
        string dbContextClassName,
        string dbProvider,
        ModelInfo? modelInfo = null)
    {
        var dbContextInfo = new DbContextInfo();
        dbContextInfo.EfScenario = true;
        dbContextInfo.DatabaseProvider = dbProvider;
        if (existingDbContextClass is not null)
        {
            dbContextInfo.DbContextClassName = existingDbContextClass.Name;
            dbContextInfo.DbContextClassPath = existingDbContextClass.Locations.FirstOrDefault()?.SourceTree?.FilePath;
            dbContextInfo.DbContextNamespace = existingDbContextClass.ContainingNamespace.ToDisplayString();
            var discoveredEntitySetName = modelInfo is null
                ? string.Empty
                : EfDbContextHelpers.GetEntitySetVariableName(existingDbContextClass, modelInfo.ModelTypeName, modelInfo.ModelFullName) ?? string.Empty;

            // If the DbSet for this model doesn't exist in the existing context yet, prepare the statement to add it
            // and use the model type name as the controller's entity set reference.
            if (string.IsNullOrWhiteSpace(discoveredEntitySetName) && modelInfo is not null)
            {
                dbContextInfo.NewDbSetStatement = $"public DbSet<{modelInfo.ModelFullName}> {modelInfo.ModelTypeName} {{ get; set; }} = default!;";
                dbContextInfo.EntitySetVariableName = modelInfo.ModelTypeName;
            }
            else
            {
                dbContextInfo.EntitySetVariableName = ToMemberAccessName(discoveredEntitySetName);
            }
        }
        //properties for creating a new DbContext
        else
        {
            dbContextInfo.NewDbSetStatement = modelInfo is null ?
                string.Empty : $"public DbSet<{modelInfo.ModelFullName}> {modelInfo.ModelTypeName} {{ get; set; }} = default!;";
            dbContextInfo.DbContextClassName = dbContextClassName;
            dbContextInfo.DbContextClassPath = AspNetDbContextHelper.GetIdentityDataContextPath(projectPath, dbContextClassName);
            dbContextInfo.DatabaseProvider = dbProvider;
            dbContextInfo.EntitySetVariableName = modelInfo?.ModelTypeName;
        }

        if (!string.IsNullOrEmpty(dbContextInfo.DbContextNamespace) &&
            dbContextInfo.DbContextNamespace.Equals(Constants.GlobalNamespace, StringComparison.OrdinalIgnoreCase))
        {
            dbContextInfo.DbContextNamespace = string.Empty;
        }

        return dbContextInfo;
    }

    /// <summary>
    /// Gets information about an Identity DbContext, either existing or to be created, including its name, path, and namespace.
    /// </summary>
    /// <param name="projectPath">The path to the project.</param>
    /// <param name="existingDbContextClass">The symbol representing an existing Identity DbContext class, or null if creating a new one.</param>
    /// <param name="dbContextClassName">The name of the Identity DbContext class to use or create.</param>
    /// <param name="dbProvider">The database provider (e.g., SQL Server, SQLite).</param>
    /// <returns>A <see cref="DbContextInfo"/> object with details about the Identity DbContext.</returns>
    internal static DbContextInfo GetIdentityDbContextInfo(
        string projectPath,
        ISymbol? existingDbContextClass,
        string dbContextClassName,
        string dbProvider)
    {
        DbContextInfo dbContextInfo = new()
        {
            EfScenario = true,
            DatabaseProvider = dbProvider
        };

        if (existingDbContextClass is not null)
        {
            dbContextInfo.DbContextClassName = existingDbContextClass.Name;
            dbContextInfo.DbContextClassPath = existingDbContextClass.Locations.FirstOrDefault()?.SourceTree?.FilePath;
            dbContextInfo.DbContextNamespace = existingDbContextClass.ContainingNamespace.ToDisplayString();
            dbContextInfo.EntitySetVariableName = string.Empty;
        }
        //properties for creating a new DbContext
        else
        {
            dbContextInfo.NewDbSetStatement = string.Empty;
            dbContextInfo.DbContextClassName = dbContextClassName;
            dbContextInfo.DbContextClassPath = AspNetDbContextHelper.GetIdentityDataContextPath(projectPath, dbContextClassName);
            dbContextInfo.DbContextNamespace = $"{Path.GetFileNameWithoutExtension(projectPath)}.Data";
            dbContextInfo.DatabaseProvider = dbProvider;
            dbContextInfo.EntitySetVariableName = string.Empty;
        }

        //check for '<global namespace>' and remove it (for classes that don't define a namespace)
        if (!string.IsNullOrEmpty(dbContextInfo.DbContextNamespace) &&
            dbContextInfo.DbContextNamespace.Equals(Constants.GlobalNamespace, StringComparison.OrdinalIgnoreCase))
        {
            dbContextInfo.DbContextNamespace = string.Empty;
        }

        return dbContextInfo;
    }

    /// <summary>
    /// Gets information about a model class, including its name, namespace, full name, primary key, and properties.
    /// </summary>
    /// <param name="modelClassSymbol">The symbol representing the model class.</param>
    /// <param name="primaryKeyTypeFormat">Optional display format for the primary key type.</param>
    /// <returns>A <see cref="ModelInfo"/> object with details about the model class.</returns>
    internal static ModelInfo GetModelClassInfo(ISymbol modelClassSymbol, SymbolDisplayFormat? primaryKeyTypeFormat = null)
    {
        var modelInfo = new ModelInfo();
        modelInfo.ModelTypeName = modelClassSymbol.Name;
        modelInfo.ModelMetadataName = GetMetadataName(modelClassSymbol);
        modelInfo.ModelNamespace = modelClassSymbol.ContainingNamespace.ToDisplayString();
        if (!string.IsNullOrEmpty(modelInfo.ModelNamespace))
        {
            if (modelInfo.ModelNamespace.Equals(Constants.GlobalNamespace, StringComparison.OrdinalIgnoreCase))
            {
                modelInfo.ModelNamespace = string.Empty;
                modelInfo.ModelFullName = modelInfo.ModelTypeName;
            }
            else
            {
                modelInfo.ModelFullName = $"{modelInfo.ModelNamespace}.{modelInfo.ModelTypeName}";
            }
        }
        else
        {
            modelInfo.ModelFullName = modelInfo.ModelTypeName;
        }

        var efModelProperties = EfDbContextHelpers.GetModelProperties(modelClassSymbol, primaryKeyTypeFormat);
        if (efModelProperties != null)
        {
            modelInfo.PrimaryKeyName = efModelProperties.PrimaryKeyName;
            modelInfo.PrimaryKeyShortTypeName = efModelProperties.PrimaryKeyShortTypeName;
            modelInfo.PrimaryKeyTypeName = efModelProperties.PrimaryKeyTypeName;
            modelInfo.ModelProperties = efModelProperties.AllModelProperties;
        }

        return modelInfo;
    }

    /// <summary>
    /// Check if atleast one property and a primary key property were found for given --model class.
    /// </summary>
    /// <param name="modelInfo">The model information to validate.</param>
    /// <param name="logger">The logger to use for error messages.</param>
    /// <returns>True if the model is valid for CRUD scaffolders; otherwise, false.</returns>
    internal static bool ValidateModelForCrudScaffolders(ModelInfo modelInfo, ILogger logger)
    {
        if (modelInfo is null || string.IsNullOrEmpty(modelInfo.ModelTypeName))
        {
            return false;
        }
        else if (modelInfo.ModelProperties is null || modelInfo.ModelProperties.Count == 0)
        {
            logger.LogError($"No properties found for --model '{modelInfo.ModelTypeName}'");
            return false;
        }
        else if (string.IsNullOrEmpty(modelInfo.PrimaryKeyName))
        {
            logger.LogError($"No primary key found for --model '{modelInfo.ModelTypeName}'");
            return false;
        }

        return true;
    }

    /// <summary>
    /// Gets information about a project, including its path, code service, lowest target framework, and capabilities.
    /// </summary>
    /// <param name="projectPath">The path to the project.</param>
    /// <param name="logger">The logger to use for initialization and diagnostics.</param>
    /// <returns>A <see cref="ProjectInfo"/> object with details about the project.</returns>
    internal static ProjectInfo GetProjectInfo(string projectPath, ILogger logger)
    {
        /* to use MSBuildProjectService, we need to initialize the MsBuildInitializer
         * that is because MSBuildLocator.Register fails if Microsoft.Build assemblies are already pulled in
         * using MSBuildProjectService does that unfortunately so this initialization cannot happen in that helper service
         * unlike ICodeService, also no chance for a wasted op because at this point in the scaffolder,
         * we will definitely to have MSBuild initialized.*/
        new MsBuildInitializer(logger).Initialize();
        CodeService codeService = new(logger, projectPath);
        MSBuildProjectService msBuildProject = new(projectPath);
        List<string> capabilities = msBuildProject.GetProjectCapabilities().ToList();
        ProjectInfo projectInfo = new(projectPath)
        {
            CodeService = codeService,
            Capabilities = capabilities
        };

        return projectInfo;
    }
}
