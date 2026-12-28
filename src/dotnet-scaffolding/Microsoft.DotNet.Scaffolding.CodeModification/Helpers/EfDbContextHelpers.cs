// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.CodeAnalysis;

namespace Microsoft.DotNet.Scaffolding.CodeModification.Helpers;

public static class EfDbContextHelpers
{
    /// <summary>
    /// Given a model class' ISymbol, initialize an EfModelProperties object.
    /// </summary>
    public static EfModelProperties? GetModelProperties(ISymbol modelSymbol) =>
        GetModelProperties(modelSymbol, null);

    public static EfModelProperties? GetModelProperties(ISymbol modelSymbol, SymbolDisplayFormat? primaryKeyTypeFormat)
    {
        if (modelSymbol is INamedTypeSymbol namedTypeSymbol)
        {
            List<IPropertySymbol> propertySymbols = new List<IPropertySymbol>();
            var currentType = namedTypeSymbol;
            while (currentType is not null && currentType.SpecialType is not SpecialType.System_Object)
            {
                foreach (var propertySymbol in currentType.GetMembers().OfType<IPropertySymbol>())
                {
                    propertySymbols.Add(propertySymbol);
                }

                currentType = currentType.BaseType; // Traverse to the base type
            }

            var primaryKey = propertySymbols.FirstOrDefault(IsPrimaryKey);
            if (primaryKey != null)
            {
                EfModelProperties efModelProperties = new()
                {
                    PrimaryKeyName = primaryKey.Name,
                    PrimaryKeyShortTypeName = primaryKey.Type.ToDisplayString(),
                    PrimaryKeyTypeName = primaryKey.Type.ToDisplayString(primaryKeyTypeFormat),
                    AllModelProperties = propertySymbols
                };

                return efModelProperties;
            }
        }

        return null;
    }

    /// <summary>
    /// Following the official EF Core (https://learn.microsoft.com/en-us/ef/core/modeling/keys?tabs=data-annotations) guide on assigning primary keys to extract primary key info
    /// TODO : account for [PrimaryLKey] attribute and composite keys.
    /// </summary>
    private static bool IsPrimaryKey(IPropertySymbol propertySymbol)
    {
        return HasPrimaryKeyAttribute(propertySymbol) ||
            IsPrimaryKeyByConvention(propertySymbol);
    }

    public static bool IsPrimaryKeyByConvention(IPropertySymbol propertySymbol)
    {
        var propertyName = propertySymbol.Name;
        var containingTypeName = propertySymbol.ContainingType.Name;

        return propertyName.Equals("Id", StringComparison.OrdinalIgnoreCase) || propertyName.Equals($"{containingTypeName}Id", StringComparison.OrdinalIgnoreCase);
    }

    private static bool HasPrimaryKeyAttribute(IPropertySymbol propertySymbol)
    {
        return propertySymbol.GetAttributes().Any(a => a.AttributeClass is not null && a.AttributeClass.Name.Equals("KeyAttribute"));
    }

    /// <summary>
    /// check for the specific DbSet variable in a given DbContext's ISymbol.
    /// return the DbSet property's name.
    /// </summary>
    public static string? GetEntitySetVariableName(ISymbol dbContextSymbol, string modelTypeName, string? modelTypeFullName)
    {
        if (dbContextSymbol is INamedTypeSymbol dbContextTypeSymbol)
        {
            // Match the constructed DbSet and its entity type separately; the display
            // format of the constructed type can omit the entity's namespace.
            var dbSetProperty = dbContextTypeSymbol.GetMembers().OfType<IPropertySymbol>().FirstOrDefault(p =>
                p.Type is INamedTypeSymbol { Name: "DbSet", Arity: 1 } dbSetType &&
                dbSetType.ContainingNamespace.ToDisplayString() == "Microsoft.EntityFrameworkCore" &&
                (string.IsNullOrEmpty(modelTypeFullName)
                    ? dbSetType.TypeArguments[0].Name == modelTypeName
                    : dbSetType.TypeArguments[0].ToDisplayString(SymbolDisplayFormat.FullyQualifiedFormat) == $"global::{modelTypeFullName}"));

            if (dbSetProperty != null)
            {
                return dbSetProperty.Name;
            }
        }

        return null;
    }
}
