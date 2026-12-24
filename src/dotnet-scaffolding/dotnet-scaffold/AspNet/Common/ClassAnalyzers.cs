// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.DotNet.Scaffolding.CodeModification.Helpers;
using Microsoft.DotNet.Scaffolding.Roslyn.Services;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;
using Microsoft.Extensions.Logging;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.Common;

/// <summary>
/// Provides static methods for analyzing classes related to Entity Framework DbContext and model classes.
/// </summary>
internal static class ClassAnalyzers
{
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
                dbContextInfo.EntitySetVariableName = discoveredEntitySetName;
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
    /// Finds reference navigations on the model that are paired with a single bindable scalar foreign key property,
    /// using [ForeignKey] attributes or EF Core naming conventions.
    /// </summary>
    /// <remarks>
    /// Fluent API configuration is read with the semantic model, limited to configuration EF Core applies to the selected
    /// DbContext: its OnModelCreating, inherited OnModelCreating methods reached through an unconditional
    /// base.OnModelCreating call, and IEntityTypeConfiguration&lt;T&gt; instances applied there with ApplyConfiguration(new T()).
    /// Configuration that cannot be traced (ApplyConfigurationsFromAssembly, [EntityTypeConfiguration], helper or extension
    /// methods receiving builders, delegates that are not lambdas, virtual Configure implementations, configuration from
    /// other assemblies, unresolved symbols, or a compilation that does not contain the DbContext)
    /// suppresses every dropdown, so the output matches a model without foreign key support.
    /// </remarks>
    /// <param name="modelInfo">The model information whose properties are analyzed.</param>
    /// <param name="dbContextSymbol">The existing DbContext symbol used to resolve principal entity sets and configuration, or null.</param>
    /// <param name="compilation">The project compilation that contains the DbContext and its configuration, or null.</param>
    /// <returns>The foreign key navigations found on the model.</returns>
    internal static List<ForeignKeyNavigationInfo> GetForeignKeyNavigations(ModelInfo modelInfo, ISymbol? dbContextSymbol, Compilation? compilation = null)
    {
        var navigations = new List<ForeignKeyNavigationInfo>();
        var modelProperties = modelInfo.ModelProperties;
        if (modelProperties is null)
        {
            return navigations;
        }

        var candidates = new List<(IPropertySymbol Navigation, INamedTypeSymbol Principal)>();
        foreach (var property in modelProperties)
        {
            if (GetNavigationPrincipalType(property) is INamedTypeSymbol principal)
            {
                candidates.Add((property, principal));
            }
        }

        if (candidates.Count == 0)
        {
            return navigations;
        }

        var configuration = ModelConfiguration.Create(
            dbContextSymbol as INamedTypeSymbol,
            compilation,
            candidates.SelectMany(candidate => new[] { candidate.Navigation.ContainingType, candidate.Principal }));
        if (configuration.IsUnresolved)
        {
            return navigations;
        }

        var foreignKeyClaims = GetForeignKeyClaims(modelProperties);
        foreach (var (navigationProperty, principalType) in candidates)
        {
            // Multiple [Key] properties and class-level [PrimaryKey] are not supported.
            var principalProperties = new List<IPropertySymbol>();
            for (INamedTypeSymbol? type = principalType; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
            {
                principalProperties.AddRange(type.GetMembers().OfType<IPropertySymbol>());
            }

            var keyAttributeProperties = principalProperties.Where(p => HasAttribute(p, "KeyAttribute")).ToList();
            if (keyAttributeProperties.Count > 1 ||
                principalType.GetAttributes().Any(a => a.AttributeClass?.Name == "PrimaryKeyAttribute") ||
                keyAttributeProperties.Any(p => !IsMappableProperty(p, principalType, configuration.Calls)))
            {
                continue;
            }

            var principalKeyProperty = keyAttributeProperties.SingleOrDefault() ??
                principalProperties.FirstOrDefault(p =>
                    IsMappableProperty(p, principalType, configuration.Calls) && string.Equals(p.Name, "Id", StringComparison.OrdinalIgnoreCase)) ??
                principalProperties.FirstOrDefault(p =>
                    IsMappableProperty(p, principalType, configuration.Calls) && string.Equals(p.Name, $"{principalType.Name}Id", StringComparison.OrdinalIgnoreCase));

            // A fluent HasKey overrides attribute/convention keys only when exactly one certain call configures a single
            // existing property on the principal itself. HasNoKey, composite, unreadable, conflicting, conditional,
            // possibly-unapplied or untraceable key configuration for the principal (or its hierarchy) suppresses the dropdown.
            var keyCalls = configuration.Calls.Where(call => call.Name is "HasKey" or "HasNoKey" &&
                (call.Entity is null || IsRelatedType(call.Entity, principalType))).ToList();
            if (keyCalls.Count > 0)
            {
                var keyCall = keyCalls[0];
                if (keyCalls.Count != 1 || keyCall.Name != "HasKey" || !keyCall.IsCertain ||
                    !SymbolEqualityComparer.Default.Equals(keyCall.Entity, principalType))
                {
                    continue;
                }

                string? configuredKeyName = GetSingleForeignKeyName(keyCall.Invocation);
                principalKeyProperty = principalProperties.FirstOrDefault(p =>
                    !p.IsStatic && string.Equals(p.Name, configuredKeyName, StringComparison.Ordinal));
            }

            if (principalKeyProperty is null)
            {
                continue;
            }

            string principalKeyName = principalKeyProperty.Name;
            var foreignKeyProperty = FindForeignKeyProperty(navigationProperty, principalType, principalKeyName, modelProperties, foreignKeyClaims);
            // Skip FKs that cannot target the principal primary key (e.g. alternate keys); int? matches int.
            if (foreignKeyProperty is null ||
                !IsBindableForeignKey(foreignKeyProperty) ||
                !SymbolEqualityComparer.Default.Equals(GetNonNullableType(foreignKeyProperty.Type), GetNonNullableType(principalKeyProperty.Type)) ||
                string.Equals(foreignKeyProperty.Name, modelInfo.PrimaryKeyName, StringComparison.OrdinalIgnoreCase) ||
                HasBlockingRelationshipConfiguration(configuration.Calls, principalType, navigationProperty, foreignKeyProperty.Name, principalKeyName) ||
                configuration.Calls.Any(call => IsOwnedOrComplexMapping(call, navigationProperty, principalType)))
            {
                continue;
            }

            // The generated controller reads the DbSet through _context, so it must be an accessible instance property.
            string? entitySetName = (dbContextSymbol as INamedTypeSymbol)?.GetMembers().OfType<IPropertySymbol>().FirstOrDefault(p =>
                !p.IsStatic &&
                p.GetMethod?.DeclaredAccessibility is Accessibility.Public or Accessibility.Internal &&
                p.Type is INamedTypeSymbol { Name: "DbSet", TypeArguments.Length: 1 } dbSetType &&
                SymbolEqualityComparer.Default.Equals(dbSetType.TypeArguments[0], principalType))?.Name;

            navigations.Add(new ForeignKeyNavigationInfo
            {
                NavigationPropertyName = navigationProperty.Name,
                ForeignKeyPropertyName = foreignKeyProperty.Name,
                PrincipalPrimaryKeyName = principalKeyName,
                DisplayPropertyName = GetDisplayPropertyName(
                    principalProperties.Where(p => !IsIgnoredByConfiguration(p, principalType, configuration.Calls)).ToList(),
                    principalKeyName) ?? principalKeyName,
                EntitySetName = string.IsNullOrEmpty(entitySetName)
                    ? $"Set<{principalType.ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat)}>()"
                    : entitySetName,
                // Optional only when both the FK and the navigation allow null and neither is [Required].
                IsNullable = (foreignKeyProperty.Type.OriginalDefinition.SpecialType == SpecialType.System_Nullable_T ||
                    (foreignKeyProperty.Type.IsReferenceType && foreignKeyProperty.Type.NullableAnnotation != NullableAnnotation.NotAnnotated)) &&
                    !HasAttribute(foreignKeyProperty, "RequiredAttribute") &&
                    !HasAttribute(navigationProperty, "RequiredAttribute") &&
                    navigationProperty.NullableAnnotation != NullableAnnotation.NotAnnotated
            });
        }

        // A scalar matched by more than one navigation is ambiguous; drop all of them so the result never depends on declaration order.
        var sharedForeignKeys = navigations
            .GroupBy(navigation => navigation.ForeignKeyPropertyName, StringComparer.Ordinal)
            .Where(group => group.Count() > 1)
            .Select(group => group.Key)
            .ToHashSet(StringComparer.Ordinal);
        navigations.RemoveAll(navigation => sharedForeignKeys.Contains(navigation.ForeignKeyPropertyName));
        return navigations;
    }

    /// <summary>
    /// Returns the principal type of a reference navigation EF Core discovers by convention: an instance, non-indexer
    /// property with a public getter and a setter of any accessibility (private and init setters are supported), whose
    /// type is a mapped class that is not owned, complex, a string or a collection; otherwise null.
    /// </summary>
    private static INamedTypeSymbol? GetNavigationPrincipalType(IPropertySymbol property)
    {
        if (property.IsStatic ||
            property.IsIndexer ||
            property.SetMethod is null ||
            property.GetMethod?.DeclaredAccessibility != Accessibility.Public ||
            !IsReferenceNavigationType(property.Type) ||
            HasAttribute(property, "NotMappedAttribute") ||
            property.Type.GetAttributes().Any(a => a.AttributeClass?.Name is "NotMappedAttribute" or "OwnedAttribute" or "ComplexTypeAttribute"))
        {
            return null;
        }

        return property.Type as INamedTypeSymbol;
    }

    private static bool IsReferenceNavigationType(ITypeSymbol type)
    {
        return type is INamedTypeSymbol { TypeKind: TypeKind.Class, SpecialType: SpecialType.None } namedType &&
            !namedType.AllInterfaces.Any(i => i.SpecialType == SpecialType.System_Collections_IEnumerable);
    }

    /// <summary>
    /// The generated form posts the foreign key through model binding, so it needs a public getter and setter (init allowed).
    /// </summary>
    private static bool IsBindableForeignKey(IPropertySymbol property)
    {
        return IsScalarProperty(property) &&
            !HasAttribute(property, "NotMappedAttribute") &&
            !property.IsStatic &&
            !property.IsIndexer &&
            property.GetMethod?.DeclaredAccessibility == Accessibility.Public &&
            property.SetMethod?.DeclaredAccessibility == Accessibility.Public;
    }

    /// <summary>
    /// Collects explicit [ForeignKey] associations before convention matching: on a scalar the attribute names its
    /// navigation; on a reference navigation it names one or more (comma-separated) scalar properties.
    /// Maps each foreign key property name to the navigations that claim it.
    /// </summary>
    private static Dictionary<string, HashSet<string>> GetForeignKeyClaims(List<IPropertySymbol> modelProperties)
    {
        var claims = new Dictionary<string, HashSet<string>>(StringComparer.Ordinal);
        foreach (var property in modelProperties)
        {
            string? attributeName = GetForeignKeyAttributeName(property);
            if (attributeName is null)
            {
                continue;
            }

            if (IsScalarProperty(property))
            {
                AddClaim(property.Name, attributeName.Trim());
            }
            else if (IsReferenceNavigationType(property.Type))
            {
                foreach (var foreignKeyName in attributeName.Split(','))
                {
                    AddClaim(foreignKeyName.Trim(), property.Name);
                }
            }
        }

        return claims;

        void AddClaim(string foreignKeyName, string navigationName)
        {
            if (!claims.TryGetValue(foreignKeyName, out var navigationNames))
            {
                navigationNames = new HashSet<string>(StringComparer.Ordinal);
                claims[foreignKeyName] = navigationNames;
            }

            navigationNames.Add(navigationName);
        }
    }

    /// <summary>
    /// Explicit [ForeignKey] associations win and are never reinterpreted: composite, shared or missing properties produce
    /// no match. Otherwise EF Core naming conventions are applied to properties no navigation claims explicitly; the
    /// principal type name patterns are only used when this is the dependent's only reference to the principal type.
    /// </summary>
    private static IPropertySymbol? FindForeignKeyProperty(
        IPropertySymbol navigationProperty,
        INamedTypeSymbol principalType,
        string principalKeyName,
        List<IPropertySymbol> modelProperties,
        Dictionary<string, HashSet<string>> foreignKeyClaims)
    {
        var claimedNames = foreignKeyClaims.Where(claim => claim.Value.Contains(navigationProperty.Name)).Select(claim => claim.Key).ToList();
        if (claimedNames.Count > 0)
        {
            if (claimedNames.Count != 1 || foreignKeyClaims[claimedNames[0]].Count != 1)
            {
                return null;
            }

            return modelProperties.FirstOrDefault(p =>
                !SymbolEqualityComparer.Default.Equals(p, navigationProperty) &&
                string.Equals(p.Name, claimedNames[0], StringComparison.Ordinal) &&
                IsScalarProperty(p) &&
                !HasAttribute(p, "NotMappedAttribute"));
        }

        var candidateNames = new List<string>
        {
            $"{navigationProperty.Name}{principalKeyName}",
            $"{navigationProperty.Name}Id"
        };
        if (modelProperties.Count(p => SymbolEqualityComparer.Default.Equals(p.Type, principalType)) == 1)
        {
            candidateNames.Add($"{principalType.Name}{principalKeyName}");
            candidateNames.Add($"{principalType.Name}Id");
        }

        foreach (var candidateName in candidateNames)
        {
            var match = modelProperties.FirstOrDefault(p =>
                !SymbolEqualityComparer.Default.Equals(p, navigationProperty) &&
                string.Equals(p.Name, candidateName, StringComparison.OrdinalIgnoreCase) &&
                !foreignKeyClaims.ContainsKey(p.Name) &&
                IsScalarProperty(p) &&
                !HasAttribute(p, "NotMappedAttribute"));
            if (match is not null)
            {
                return match;
            }
        }

        return null;
    }

    /// <summary>
    /// True when applied Fluent configuration may change this navigation's relationship, so no dropdown is generated.
    /// Calls on entities known to be unrelated to the dependent and principal types are ignored; calls whose entity
    /// cannot be resolved block. HasForeignKey/HasPrincipalKey are matched to the navigation through their own fluent
    /// chain: HasOne on the dependent or WithOne on the principal must name this navigation (or no navigation) and target
    /// the other side's type. A matching HasPrincipalKey blocks; a matching HasForeignKey blocks unless it names exactly
    /// the chosen foreign key on the scaffolded model (HasForeignKey&lt;T&gt; for another dependent type blocks).
    /// Ignore blocks when it removes the dependent or principal entity, the foreign key, the navigation or the principal key,
    /// or when its target cannot be read.
    /// </summary>
    private static bool HasBlockingRelationshipConfiguration(
        List<ConfigurationCall> calls,
        INamedTypeSymbol principalType,
        IPropertySymbol navigationProperty,
        string foreignKeyPropertyName,
        string principalKeyName)
    {
        var dependentType = navigationProperty.ContainingType;
        foreach (var call in calls)
        {
            if (call.Name == "Ignore")
            {
                if (IsBlockingIgnore(call, dependentType, principalType, navigationProperty.Name, foreignKeyPropertyName, principalKeyName))
                {
                    return true;
                }

                continue;
            }

            if (call.Name is not ("HasForeignKey" or "HasPrincipalKey"))
            {
                continue;
            }

            if (call.Entity is null)
            {
                return true;
            }

            bool onDependent = IsRelatedType(call.Entity, dependentType);
            bool onPrincipal = IsRelatedType(call.Entity, principalType);
            if (!onDependent && !onPrincipal)
            {
                continue;
            }

            var chain = GetReceiverChain(call.Invocation).ToList();
            var hasOne = chain.FirstOrDefault(c => GetInvocationName(c)?.Identifier.ValueText == "HasOne");
            var withOne = chain.FirstOrDefault(c => GetInvocationName(c)?.Identifier.ValueText == "WithOne");
            if (hasOne is null && withOne is null)
            {
                return true;
            }

            // HasOne names a navigation on the configured entity and returns a builder whose second type argument is the
            // other end. WithOne names a navigation on the other end, which is the second type argument of its receiver.
            bool configuresNavigation =
                (hasOne is not null && onDependent &&
                    IsMatchingRelationship(hasOne, GetOtherEnd(call.SemanticModel, hasOne), principalType, navigationProperty.Name)) ||
                (withOne is not null && onPrincipal &&
                    IsMatchingRelationship(
                        withOne,
                        withOne.Expression is MemberAccessExpressionSyntax withOneAccess ? GetOtherEnd(call.SemanticModel, withOneAccess.Expression) : null,
                        dependentType,
                        navigationProperty.Name));
            if (!configuresNavigation)
            {
                continue;
            }

            if (call.Name == "HasPrincipalKey" ||
                (call.Method.IsGenericMethod && !SymbolEqualityComparer.Default.Equals(call.Method.TypeArguments[0], dependentType)) ||
                !string.Equals(GetSingleForeignKeyName(call.Invocation), foreignKeyPropertyName, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static ITypeSymbol? GetOtherEnd(SemanticModel semanticModel, ExpressionSyntax builderExpression)
    {
        return semanticModel.GetTypeInfo(builderExpression).Type is INamedTypeSymbol { TypeArguments.Length: 2 } builder
            ? builder.TypeArguments[1]
            : null;
    }

    /// <summary>
    /// An unresolved other end or an unreadable navigation is treated as matching (conservative).
    /// </summary>
    private static bool IsMatchingRelationship(InvocationExpressionSyntax relationship, ITypeSymbol? otherEnd, ITypeSymbol expectedOtherEnd, string navigationName)
    {
        string? configuredNavigation = GetSingleForeignKeyName(relationship);
        return (otherEnd is null || IsRelatedType(otherEnd, expectedOtherEnd)) &&
            (configuredNavigation is null || string.Equals(configuredNavigation, navigationName, StringComparison.Ordinal));
    }

    /// <summary>
    /// True when the property can be mapped by EF Core as a scalar: a public getter, a setter of any accessibility,
    /// not [NotMapped] and not removed by an Ignore call that applies to the entity.
    /// </summary>
    private static bool IsMappableProperty(IPropertySymbol property, INamedTypeSymbol entityType, List<ConfigurationCall> calls)
    {
        return !property.IsStatic &&
            !property.IsIndexer &&
            IsScalarProperty(property) &&
            !HasAttribute(property, "NotMappedAttribute") &&
            property.GetMethod?.DeclaredAccessibility == Accessibility.Public &&
            property.SetMethod is not null &&
            !IsIgnoredByConfiguration(property, entityType, calls);
    }

    /// <summary>
    /// True when an entity Ignore call applies to the property. Calls on entities unrelated to the type are skipped; an
    /// Ignore whose property cannot be read blocks every property of the entity.
    /// </summary>
    private static bool IsIgnoredByConfiguration(IPropertySymbol property, INamedTypeSymbol entityType, List<ConfigurationCall> calls)
    {
        foreach (var call in calls)
        {
            if (call.Name != "Ignore" || call.IsModelBuilderCall ||
                (call.Entity is not null && !InheritsFromOrEquals(entityType, call.Entity)))
            {
                continue;
            }

            string? ignoredName = GetSingleForeignKeyName(call.Invocation);
            if (ignoredName is null || string.Equals(ignoredName, property.Name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>
    /// True when a ComplexProperty, OwnsOne, OwnsMany or Owned call makes the navigation's principal type owned or complex
    /// (its mapped type), or owns the navigation itself. Such types have no entity set of their own to query. A call whose
    /// target or navigation cannot be read is treated as matching, which keeps the dropdown suppressed.
    /// </summary>
    private static bool IsOwnedOrComplexMapping(ConfigurationCall call, IPropertySymbol navigationProperty, INamedTypeSymbol principalType)
    {
        if (call.Name is not ("ComplexProperty" or "OwnsOne" or "OwnsMany" or "Owned"))
        {
            return false;
        }

        if (call.Method.IsGenericMethod && IsRelatedType(call.Method.TypeArguments[0], principalType))
        {
            return true;
        }

        if (call.IsModelBuilderCall)
        {
            return call.Entity is null || IsRelatedType(call.Entity, principalType);
        }

        if (call.Entity is not null && !IsRelatedType(call.Entity, navigationProperty.ContainingType))
        {
            return false;
        }

        string? ownedName = GetSingleForeignKeyName(call.Invocation);
        return ownedName is null || string.Equals(ownedName, navigationProperty.Name, StringComparison.Ordinal);
    }

    private static bool IsBlockingIgnore(
        ConfigurationCall call,
        INamedTypeSymbol dependentType,
        INamedTypeSymbol principalType,
        string navigationName,
        string foreignKeyPropertyName,
        string principalKeyName)
    {
        if (call.IsModelBuilderCall)
        {
            // ModelBuilder.Ignore<T>(), Ignore(typeof(T)) or Ignore("Namespace.Type") removes an entity type; an
            // unresolved target is treated as possibly removing the dependent or principal.
            return call.Entity is null ||
                IsRelatedType(call.Entity, dependentType) || IsRelatedType(call.Entity, principalType);
        }

        bool dependentSide = call.Entity is null || IsRelatedType(call.Entity, dependentType);
        bool principalSide = call.Entity is null || IsRelatedType(call.Entity, principalType);
        if (!dependentSide && !principalSide)
        {
            return false;
        }

        string? ignoredName = GetSingleForeignKeyName(call.Invocation);
        return ignoredName is null ||
            (dependentSide && (string.Equals(ignoredName, foreignKeyPropertyName, StringComparison.Ordinal) ||
                string.Equals(ignoredName, navigationName, StringComparison.Ordinal))) ||
            (principalSide && string.Equals(ignoredName, principalKeyName, StringComparison.Ordinal));
    }

    private static bool IsRelatedType(ITypeSymbol type, ITypeSymbol other)
    {
        return InheritsFromOrEquals(type, other) || InheritsFromOrEquals(other, type);
    }

    private static bool InheritsFromOrEquals(ITypeSymbol type, ITypeSymbol baseType)
    {
        for (ITypeSymbol? current = type; current is not null; current = current.BaseType)
        {
            if (SymbolEqualityComparer.Default.Equals(current, baseType))
            {
                return true;
            }
        }

        return false;
    }

    private static SimpleNameSyntax? GetInvocationName(InvocationExpressionSyntax invocation)
    {
        return invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name,
            SimpleNameSyntax name => name,
            _ => null
        };
    }

    private static IEnumerable<InvocationExpressionSyntax> GetReceiverChain(InvocationExpressionSyntax invocation)
    {
        for (InvocationExpressionSyntax? current = invocation; current is not null;
            current = (current.Expression as MemberAccessExpressionSyntax)?.Expression as InvocationExpressionSyntax)
        {
            yield return current;
        }
    }

    /// <summary>
    /// A key, relationship or Ignore call found in applied model configuration. Entity is the entity type the call
    /// configures (or, for ModelBuilder.Ignore, the ignored entity type), or null when it cannot be resolved.
    /// IsCertain is false when the call may not run or may be bypassed.
    /// </summary>
    private sealed record ConfigurationCall(
        InvocationExpressionSyntax Invocation,
        SemanticModel SemanticModel,
        string Name,
        IMethodSymbol Method,
        INamedTypeSymbol? Entity,
        bool IsModelBuilderCall,
        bool IsCertain);

    /// <summary>
    /// Collects HasKey, HasNoKey, HasForeignKey, HasPrincipalKey, Ignore, ComplexProperty, OwnsOne, OwnsMany and Owned calls from the Fluent API configuration
    /// EF Core applies to the selected DbContext, resolved through the semantic model. Configuration classes that are
    /// never applied to the context are not read. IsUnresolved is set when configuration exists that cannot be traced.
    /// </summary>
    private sealed class ModelConfiguration
    {
        private const string EntityFrameworkNamespace = "Microsoft.EntityFrameworkCore";
        private const string BuildersNamespace = "Microsoft.EntityFrameworkCore.Metadata.Builders";

        private readonly Compilation? _compilation;
        private readonly Dictionary<SyntaxTree, SemanticModel> _semanticModels = new();
        private readonly HashSet<SyntaxNode> _sources = new();

        private ModelConfiguration(Compilation? compilation)
        {
            _compilation = compilation;
        }

        public bool IsUnresolved { get; private set; }

        public List<ConfigurationCall> Calls { get; } = [];

        public static ModelConfiguration Create(INamedTypeSymbol? dbContextType, Compilation? compilation, IEnumerable<INamedTypeSymbol> entityTypes)
        {
            var configuration = new ModelConfiguration(compilation);
            var types = entityTypes.Distinct<INamedTypeSymbol>(SymbolEqualityComparer.Default).ToList();
            configuration.AddContextConfiguration(dbContextType);
            // [EntityTypeConfiguration] applies configuration that is not read here.
            if (types.Any(HasEntityTypeConfigurationAttribute))
            {
                configuration.IsUnresolved = true;
            }

            // Entity matching relies on symbol identity, so the model types must come from the same compilation.
            if (!configuration.IsUnresolved && configuration.Calls.Count > 0 &&
                (compilation is null || types.Any(type =>
                    !SymbolEqualityComparer.Default.Equals(compilation.GetTypeByMetadataName(GetFullMetadataName(type)), type))))
            {
                configuration.IsUnresolved = true;
            }

            return configuration;
        }

        /// <summary>
        /// Reads OnModelCreating up the DbContext hierarchy. A base implementation is followed only through a single
        /// unconditional base.OnModelCreating call; an override without that call hides the base configuration.
        /// </summary>
        private void AddContextConfiguration(INamedTypeSymbol? contextType)
        {
            for (var type = contextType; type is not null && type.SpecialType != SpecialType.System_Object && !IsFrameworkType(type); type = type.BaseType)
            {
                var method = type.GetMembers("OnModelCreating").OfType<IMethodSymbol>().FirstOrDefault(m => !m.IsStatic && m.Parameters.Length == 1);
                if (method is null || method.IsAbstract)
                {
                    continue;
                }

                if (TryGetBody(method) is not { } source)
                {
                    IsUnresolved = true;
                    return;
                }

                var body = source.Body;
                AddSource(body, source.SemanticModel, certain: true);
                var baseCalls = body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>().Where(IsBaseOnModelCreatingCall).ToList();
                if (baseCalls.Count == 0)
                {
                    return;
                }

                if (baseCalls.Count != 1 || !IsUnconditional(baseCalls[0], body, source.SemanticModel))
                {
                    IsUnresolved = true;
                    return;
                }
            }
        }

        private static bool HasEntityTypeConfigurationAttribute(INamedTypeSymbol entityType)
        {
            for (INamedTypeSymbol? type = entityType; type is not null && type.SpecialType != SpecialType.System_Object; type = type.BaseType)
            {
                if (type.GetAttributes().Any(attribute => attribute.AttributeClass is { Name: "EntityTypeConfigurationAttribute" } attributeClass &&
                    IsNamespace(attributeClass.ContainingNamespace, EntityFrameworkNamespace)))
                {
                    return true;
                }
            }

            return false;
        }

        /// <summary>
        /// Each body is read once; a configuration applied again keeps the certainty of its first application (conservative).
        /// </summary>
        private void AddSource(SyntaxNode body, SemanticModel semanticModel, bool certain)
        {
            if (_sources.Add(body))
            {
                Scan(body, semanticModel, certain);
            }
        }

        private void Scan(SyntaxNode body, SemanticModel semanticModel, bool certain)
        {
            foreach (var invocation in body.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                if (IsUnresolved)
                {
                    return;
                }

                if (invocation.Expression is IdentifierNameSyntax { Identifier.ValueText: "nameof" } || IsBaseOnModelCreatingCall(invocation))
                {
                    continue;
                }

                if (semanticModel.GetSymbolInfo(invocation).Symbol is not IMethodSymbol method)
                {
                    IsUnresolved = true;
                    return;
                }

                if (!IsNamespace(method.ContainingNamespace, EntityFrameworkNamespace))
                {
                    // Helper, extension or local methods that receive builders can configure the model out of sight.
                    // An unimplemented partial method (e.g. reverse-engineered OnModelCreatingPartial) is removed by the compiler.
                    if (!(method.IsPartialDefinition && method.PartialImplementationPart is null) &&
                        ReceivesBuilder(invocation, method, semanticModel))
                    {
                        IsUnresolved = true;
                    }

                    continue;
                }

                // Delegates that are not lambdas (e.g. Entity<T>(ConfigureCity)) run configuration defined elsewhere;
                // metadata APIs change keys without the Fluent methods read here.
                if (method.Name is "SetPrimaryKey" or "AddKey" or "RemoveKey" or "AddForeignKey" or "RemoveForeignKey" ||
                    invocation.ArgumentList.Arguments.Any(argument => argument.Expression is not LambdaExpressionSyntax &&
                        semanticModel.GetTypeInfo(argument.Expression).ConvertedType?.TypeKind == TypeKind.Delegate))
                {
                    IsUnresolved = true;
                    return;
                }

                switch (method.Name)
                {
                    case "ApplyConfiguration":
                        AddAppliedConfiguration(invocation, semanticModel, certain && IsUnconditional(invocation, body, semanticModel));
                        break;
                    case "ApplyConfigurationsFromAssembly":
                        // Which configurations an assembly scan applies (and in what order) is not determined here.
                        IsUnresolved = true;
                        return;
                    case "HasKey" or "HasNoKey" or "HasForeignKey" or "HasPrincipalKey" or "Ignore" or "ComplexProperty" or "OwnsOne" or "OwnsMany" or "Owned":
                        bool isModelBuilderCall = IsModelBuilder(method.ContainingType);
                        var entity = isModelBuilderCall
                            ? GetIgnoredEntity(invocation, method, semanticModel)
                            : GetChainEntity(invocation, semanticModel);
                        Calls.Add(new ConfigurationCall(invocation, semanticModel, method.Name, method, entity, isModelBuilderCall,
                            certain && IsUnconditional(invocation, body, semanticModel)));
                        break;
                }
            }
        }

        /// <summary>
        /// Only ApplyConfiguration(new T(...)) can be traced to a configuration type.
        /// </summary>
        private void AddAppliedConfiguration(InvocationExpressionSyntax invocation, SemanticModel semanticModel, bool certain)
        {
            if (invocation.ArgumentList.Arguments.Count == 1 &&
                invocation.ArgumentList.Arguments[0].Expression is BaseObjectCreationExpressionSyntax creation &&
                semanticModel.GetTypeInfo(creation).Type is INamedTypeSymbol configurationType)
            {
                AddConfigurationType(configurationType, certain);
            }
            else
            {
                IsUnresolved = true;
            }
        }

        /// <summary>
        /// Reads the configuration's Configure body. Virtual, abstract or overriding implementations (for example generic
        /// configuration base classes) may run code that is not read here, so they are unresolved.
        /// </summary>
        private void AddConfigurationType(INamedTypeSymbol configurationType, bool certain)
        {
            var interfaces = configurationType.AllInterfaces.Where(IsEntityTypeConfigurationInterface).ToList();
            if (interfaces.Count == 0)
            {
                IsUnresolved = true;
                return;
            }

            foreach (var configurationInterface in interfaces)
            {
                var configure = configurationInterface.GetMembers("Configure").OfType<IMethodSymbol>().FirstOrDefault();
                var implementation = configure is null ? null : configurationType.FindImplementationForInterfaceMember(configure) as IMethodSymbol;
                if (implementation is null || implementation.IsVirtual || implementation.IsAbstract || implementation.IsOverride ||
                    TryGetBody(implementation) is not { } source)
                {
                    IsUnresolved = true;
                    return;
                }

                AddSource(source.Body, source.SemanticModel, certain);
            }
        }

        /// <summary>
        /// Returns the method body only when its syntax belongs to this compilation and binds to the same symbol,
        /// so model types, DbContext and configuration share symbol identity.
        /// </summary>
        private (SyntaxNode Body, SemanticModel SemanticModel)? TryGetBody(IMethodSymbol method)
        {
            method = method.PartialImplementationPart ?? method;
            if (_compilation is null ||
                method.DeclaringSyntaxReferences.Length != 1 ||
                method.DeclaringSyntaxReferences[0].GetSyntax() is not MethodDeclarationSyntax syntax ||
                ((SyntaxNode?)syntax.Body ?? syntax.ExpressionBody?.Expression) is not SyntaxNode body ||
                !_compilation.ContainsSyntaxTree(syntax.SyntaxTree))
            {
                return null;
            }

            if (!_semanticModels.TryGetValue(syntax.SyntaxTree, out var semanticModel))
            {
                semanticModel = _compilation.GetSemanticModel(syntax.SyntaxTree);
                _semanticModels[syntax.SyntaxTree] = semanticModel;
            }

            return SymbolEqualityComparer.Default.Equals(semanticModel.GetDeclaredSymbol(syntax), method.OriginalDefinition)
                ? (body, semanticModel)
                : null;
        }

        private static INamedTypeSymbol? GetIgnoredEntity(InvocationExpressionSyntax invocation, IMethodSymbol method, SemanticModel semanticModel)
        {
            if (method.IsGenericMethod)
            {
                return method.TypeArguments.FirstOrDefault() as INamedTypeSymbol;
            }

            return invocation.ArgumentList.Arguments.FirstOrDefault()?.Expression switch
            {
                TypeOfExpressionSyntax typeOf => semanticModel.GetTypeInfo(typeOf.Type).Type as INamedTypeSymbol,
                // Ignore("Name") is resolved as a CLR metadata name (Namespace.Type, Outer+Nested); a name that does not
                // resolve to exactly one type stays unresolved and blocks instead of being matched by simple name.
                LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) =>
                    semanticModel.Compilation.GetTypeByMetadataName(literal.Token.ValueText),
                _ => null
            };
        }

        /// <summary>
        /// Resolves the entity a call configures from its fluent chain. The chain must start at a ModelBuilder or
        /// EntityTypeBuilder&lt;T&gt; parameter (OnModelCreating, Configure or an Entity&lt;T&gt; lambda); walking from the call's
        /// receiver back to the root, relationship builders are skipped and the first other builder must be EntityTypeBuilder&lt;T&gt;.
        /// Builders stored in locals, non-generic or owned builders resolve to null.
        /// </summary>
        private static INamedTypeSymbol? GetChainEntity(InvocationExpressionSyntax invocation, SemanticModel semanticModel)
        {
            var chain = GetReceiverChain(invocation).ToList();
            if (chain[chain.Count - 1].Expression is not MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax root } ||
                semanticModel.GetSymbolInfo(root).Symbol is not IParameterSymbol parameter ||
                !(IsModelBuilder(parameter.Type) || IsEntityTypeBuilder(parameter.Type)))
            {
                return null;
            }

            var receiverTypes = chain.Skip(1).Select(receiver => semanticModel.GetTypeInfo(receiver).Type).Append(parameter.Type);
            foreach (var receiverType in receiverTypes)
            {
                if (receiverType is INamedTypeSymbol builder && IsEntityTypeBuilder(builder))
                {
                    return builder.TypeArguments[0] as INamedTypeSymbol;
                }

                if (!IsRelationshipBuilder(receiverType))
                {
                    return null;
                }
            }

            return null;
        }

        /// <summary>
        /// Requires a supported expression or Entity&lt;T&gt; lambda path to the method body, with no preceding
        /// statement that can transfer control past the call.
        /// </summary>
        private static bool IsUnconditional(SyntaxNode node, SyntaxNode body, SemanticModel semanticModel)
        {
            for (SyntaxNode current = node; current != body; current = current.Parent!)
            {
                if (current is StatementSyntax statement && current.Parent is BlockSyntax block)
                {
                    int index = block.Statements.IndexOf(statement);
                    if (index > 0)
                    {
                        // Check the prefix of this block, not just the call's ancestors. A return or jump
                        // in the prefix can bypass a top-level statement or a statement in an Entity<T> lambda.
                        var flow = semanticModel.AnalyzeControlFlow(block.Statements[0], block.Statements[index - 1]);
                        if (flow is not { Succeeded: true, EndPointIsReachable: true } || !flow.ExitPoints.IsEmpty)
                        {
                            return false;
                        }
                    }
                }

                switch (current.Parent)
                {
                    case null:
                        return false;
                    case var parent when parent == body:
                        return true;
                    case ExpressionStatementSyntax or ArgumentSyntax or ArgumentListSyntax or InvocationExpressionSyntax or
                        MemberAccessExpressionSyntax or ParenthesizedExpressionSyntax:
                        break;
                    case BlockSyntax { Parent: LambdaExpressionSyntax }:
                        break;
                    case LambdaExpressionSyntax { Parent: ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax owner } }
                        when GetInvocationName(owner)?.Identifier.ValueText == "Entity":
                        break;
                    default:
                        return false;
                }
            }

            return true;
        }

        private static bool IsBaseOnModelCreatingCall(InvocationExpressionSyntax invocation)
        {
            return invocation.Expression is MemberAccessExpressionSyntax { Expression: BaseExpressionSyntax, Name.Identifier.ValueText: "OnModelCreating" };
        }

        private static bool ReceivesBuilder(InvocationExpressionSyntax invocation, IMethodSymbol method, SemanticModel semanticModel)
        {
            return (invocation.Expression is MemberAccessExpressionSyntax memberAccess &&
                    ContainsBuilderType(semanticModel.GetTypeInfo(memberAccess.Expression).Type)) ||
                (method.ReducedFrom ?? method).Parameters.Any(parameter => ContainsBuilderType(parameter.Type)) ||
                invocation.ArgumentList.Arguments.Any(argument => ContainsBuilderType(semanticModel.GetTypeInfo(argument.Expression).Type));
        }

        private static bool ContainsBuilderType(ITypeSymbol? type)
        {
            return type switch
            {
                INamedTypeSymbol namedType => IsModelBuilder(namedType) ||
                    IsNamespace(namedType.ContainingNamespace, BuildersNamespace) ||
                    namedType.TypeArguments.Any(ContainsBuilderType),
                IArrayTypeSymbol arrayType => ContainsBuilderType(arrayType.ElementType),
                _ => false
            };
        }

        private static bool IsFrameworkType(INamedTypeSymbol type)
        {
            return IsNamespace(type.ContainingNamespace, EntityFrameworkNamespace) ||
                IsNamespace(type.ContainingNamespace, "Microsoft.AspNetCore.Identity.EntityFrameworkCore");
        }

        private static bool IsModelBuilder(ITypeSymbol? type)
        {
            return type is INamedTypeSymbol { Name: "ModelBuilder" } namedType &&
                namedType.ContainingNamespace?.ToDisplayString() == EntityFrameworkNamespace;
        }

        private static bool IsEntityTypeBuilder(ITypeSymbol? type)
        {
            return type is INamedTypeSymbol { Name: "EntityTypeBuilder", TypeArguments.Length: 1 } namedType &&
                namedType.ContainingNamespace?.ToDisplayString() == BuildersNamespace;
        }

        private static bool IsRelationshipBuilder(ITypeSymbol? type)
        {
            return type is INamedTypeSymbol
                {
                    Name: "ReferenceNavigationBuilder" or "CollectionNavigationBuilder" or "ReferenceCollectionBuilder" or "ReferenceReferenceBuilder"
                } namedType &&
                namedType.ContainingNamespace?.ToDisplayString() == BuildersNamespace;
        }

        private static bool IsEntityTypeConfigurationInterface(INamedTypeSymbol type)
        {
            return type is { Name: "IEntityTypeConfiguration", TypeArguments.Length: 1 } &&
                type.ContainingNamespace?.ToDisplayString() == EntityFrameworkNamespace;
        }

        private static bool IsNamespace(INamespaceSymbol? namespaceSymbol, string name)
        {
            string? displayName = namespaceSymbol?.ToDisplayString();
            return displayName is not null &&
                (displayName == name || displayName.StartsWith(name + ".", StringComparison.Ordinal));
        }

        private static string GetFullMetadataName(INamedTypeSymbol type)
        {
            string name = type.MetadataName;
            for (var containingType = type.ContainingType; containingType is not null; containingType = containingType.ContainingType)
            {
                name = $"{containingType.MetadataName}+{name}";
            }

            return type.ContainingNamespace is null || type.ContainingNamespace.IsGlobalNamespace
                ? name
                : $"{type.ContainingNamespace.ToDisplayString()}.{name}";
        }
    }

    /// <summary>
    /// Reads a single x => x.Prop or "Prop" argument for key, navigation and Ignore calls; null for anything else.
    /// </summary>
    private static string? GetSingleForeignKeyName(InvocationExpressionSyntax invocation)
    {
        if (invocation.ArgumentList.Arguments.Count != 1)
        {
            return null;
        }

        return invocation.ArgumentList.Arguments[0].Expression switch
        {
            LambdaExpressionSyntax { ExpressionBody: MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax } member } => member.Name.Identifier.ValueText,
            LiteralExpressionSyntax literal when literal.IsKind(SyntaxKind.StringLiteralExpression) => literal.Token.ValueText,
            _ => null
        };
    }

    private static ITypeSymbol GetNonNullableType(ITypeSymbol type)
    {
        return type is INamedTypeSymbol { OriginalDefinition.SpecialType: SpecialType.System_Nullable_T } nullableType
            ? nullableType.TypeArguments[0]
            : type.WithNullableAnnotation(NullableAnnotation.NotAnnotated);
    }

    private static bool IsScalarProperty(IPropertySymbol propertySymbol)
    {
        return propertySymbol.Type.IsValueType || propertySymbol.Type.SpecialType == SpecialType.System_String;
    }

    private static string? GetForeignKeyAttributeName(IPropertySymbol propertySymbol)
    {
        var attribute = propertySymbol.GetAttributes().FirstOrDefault(a =>
            a.AttributeClass is not null && a.AttributeClass.Name.Equals("ForeignKeyAttribute", StringComparison.Ordinal));
        return attribute?.ConstructorArguments.FirstOrDefault().Value as string;
    }

    /// <summary>
    /// Mirrors the legacy scaffolder: the first non-nullable string property of the principal entity in EF Core
    /// property order (primary key first, then ordinal by name), limited to convention-mapped properties;
    /// null when there is none.
    /// </summary>
    private static string? GetDisplayPropertyName(List<IPropertySymbol> principalProperties, string principalKeyName)
    {
        return principalProperties
            .Where(p => !p.IsStatic &&
                !p.IsIndexer &&
                p.GetMethod?.DeclaredAccessibility == Accessibility.Public &&
                p.SetMethod is not null &&
                !HasAttribute(p, "NotMappedAttribute") &&
                p.Type.SpecialType == SpecialType.System_String &&
                (p.NullableAnnotation == NullableAnnotation.NotAnnotated ||
                 string.Equals(p.Name, principalKeyName, StringComparison.Ordinal) ||
                 HasAttribute(p, "RequiredAttribute")))
            .Select(p => p.Name)
            .OrderBy(name => string.Equals(name, principalKeyName, StringComparison.Ordinal) ? 0 : 1)
            .ThenBy(name => name, StringComparer.Ordinal)
            .FirstOrDefault();
    }

    private static bool HasAttribute(IPropertySymbol propertySymbol, string attributeName)
    {
        return propertySymbol.GetAttributes().Any(a =>
            a.AttributeClass is not null && a.AttributeClass.Name.Equals(attributeName, StringComparison.Ordinal));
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
