// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using AspNetConstants = Microsoft.DotNet.Tools.Scaffold.AspNet.Common.Constants;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;

/// <summary>
/// The Identity user type used by a project. <see cref="Namespace"/> is empty for types in the global namespace
/// or external types whose namespace cannot be determined.
/// </summary>
internal sealed record IdentityUserType(string Name, string Namespace)
{
    public string FullName => string.IsNullOrEmpty(Namespace) ? Name : $"{Namespace}.{Name}";
}

/// <summary>
/// Determines the Identity user type from the project's existing Identity configuration.
/// </summary>
internal static class IdentityUserTypeResolver
{
    // Identity registration method names and their type-argument counts; TUser is always the first type argument.
    private static readonly Dictionary<string, int> s_registrationMethods = new(StringComparer.Ordinal)
    {
        ["AddDefaultIdentity"] = 1,
        ["AddIdentity"] = 2,
        ["AddIdentityCore"] = 1,
        ["AddIdentityApiEndpoints"] = 1,
    };

    private const string RegistrationNamespace = "Microsoft.Extensions.DependencyInjection";

    private static readonly HashSet<string> s_registrationTypes = new(StringComparer.Ordinal)
    {
        "IdentityServiceCollectionExtensions",
        "IdentityServiceCollectionUIExtensions",
    };

    private enum RegistrationMatch
    {
        Identity,
        NotIdentity,
        Unresolved,
    }

    private static readonly HashSet<string> s_identityDbContextNames = new(StringComparer.Ordinal)
    {
        "IdentityDbContext",
        "IdentityUserContext",
    };

    /// <summary>
    /// Finds the user type passed to the project's ASP.NET Core Identity service registration
    /// (for example <c>AddDefaultIdentity&lt;TUser&gt;</c>).
    /// </summary>
    /// <remarks>
    /// Calls that bind to the Identity extension methods win. Calls that cannot be bound (e.g. when the compilation is missing
    /// ASP.NET Core references) are used only as a fallback, and only when the project does not declare a method with the same name.
    /// Calls that bind to any other method are ignored.
    /// </remarks>
    internal static IdentityUserType? FindRegisteredUserType(IEnumerable<(SyntaxNode Root, SemanticModel? Model)> documents, IEnumerable<ISymbol> sourceClasses)
    {
        var projectMethodNames = GetProjectRegistrationMethodNames(sourceClasses);
        TypeSyntax? unresolvedUserTypeSyntax = null;
        foreach (var (root, model) in documents)
        {
            foreach (var (invocation, methodName, userTypeSyntax) in FindRegistrationCandidates(root))
            {
                switch (ClassifyRegistration(invocation, model))
                {
                    case RegistrationMatch.Identity:
                        return model!.GetTypeInfo(userTypeSyntax).Type is INamedTypeSymbol userType && userType.TypeKind != TypeKind.Error
                            ? FromSymbol(userType)
                            : FromTypeName(userTypeSyntax.ToString(), sourceClasses);
                    case RegistrationMatch.Unresolved when !projectMethodNames.Contains(methodName):
                        unresolvedUserTypeSyntax ??= userTypeSyntax;
                        break;
                }
            }
        }

        return unresolvedUserTypeSyntax is null ? null : FromTypeName(unresolvedUserTypeSyntax.ToString(), sourceClasses);
    }

    /// <summary>
    /// Returns true when the syntax tree contains a call shaped like an Identity service registration.
    /// Use <see cref="FindRegisteredUserType"/> to confirm the call is the ASP.NET Core Identity API.
    /// </summary>
    internal static bool ContainsIdentityRegistrationCandidate(SyntaxNode root) => FindRegistrationCandidates(root).Any();

    private static IEnumerable<(InvocationExpressionSyntax Invocation, string MethodName, TypeSyntax UserType)> FindRegistrationCandidates(SyntaxNode root)
    {
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var methodName = invocation.Expression switch
            {
                MemberAccessExpressionSyntax { Name: GenericNameSyntax name } => name,
                MemberBindingExpressionSyntax { Name: GenericNameSyntax name } => name,
                GenericNameSyntax name => name,
                _ => null
            };

            if (methodName is not null &&
                s_registrationMethods.TryGetValue(methodName.Identifier.ValueText, out var typeArgumentCount) &&
                methodName.TypeArgumentList.Arguments.Count == typeArgumentCount)
            {
                yield return (invocation, methodName.Identifier.ValueText, methodName.TypeArgumentList.Arguments[0]);
            }
        }
    }

    private static RegistrationMatch ClassifyRegistration(InvocationExpressionSyntax invocation, SemanticModel? model)
    {
        if (model is null)
        {
            return RegistrationMatch.Unresolved;
        }

        var symbolInfo = model.GetSymbolInfo(invocation);
        List<IMethodSymbol> methods = symbolInfo.Symbol is IMethodSymbol method
            ? [method]
            : symbolInfo.CandidateSymbols.OfType<IMethodSymbol>().ToList();
        if (methods.Count == 0)
        {
            return RegistrationMatch.Unresolved;
        }

        return methods.Any(IsIdentityRegistrationMethod) ? RegistrationMatch.Identity : RegistrationMatch.NotIdentity;
    }

    private static bool IsIdentityRegistrationMethod(IMethodSymbol method)
    {
        var containingType = (method.ReducedFrom ?? method).OriginalDefinition.ContainingType;
        return containingType is not null &&
            s_registrationTypes.Contains(containingType.Name) &&
            containingType.ContainingNamespace?.ToDisplayString() == RegistrationNamespace;
    }

    private static HashSet<string> GetProjectRegistrationMethodNames(IEnumerable<ISymbol> sourceClasses) =>
        sourceClasses.OfType<INamedTypeSymbol>()
            .SelectMany(x => x.GetMembers())
            .OfType<IMethodSymbol>()
            .Where(x => s_registrationMethods.ContainsKey(x.Name) && !IsIdentityRegistrationMethod(x))
            .Select(x => x.Name)
            .ToHashSet(StringComparer.Ordinal);

    /// <summary>
    /// Finds the user type from an existing DbContext deriving from <c>IdentityDbContext</c> or <c>IdentityUserContext</c>.
    /// </summary>
    internal static IdentityUserType? FindDbContextUserType(ISymbol? dbContextSymbol, IEnumerable<ISymbol> sourceClasses)
    {
        for (var baseType = (dbContextSymbol as INamedTypeSymbol)?.BaseType; baseType is not null; baseType = baseType.BaseType)
        {
            if (!s_identityDbContextNames.Contains(baseType.Name))
            {
                continue;
            }

            if (baseType.TypeArguments.Length == 0)
            {
                return CreateDefaultIdentityUser();
            }

            var userType = baseType.TypeArguments[0];
            return userType is INamedTypeSymbol namedUserType && userType.TypeKind != TypeKind.Error
                ? FromSymbol(namedUserType)
                : FromTypeName(userType.Name, sourceClasses);
        }

        return null;
    }

    internal static IdentityUserType CreateDefaultIdentityUser() =>
        new(AspNetConstants.Identity.IdentityUserClassName, AspNetConstants.Identity.IdentityUserNamespace);

    /// <summary>
    /// Finds an existing project class with the default generated user class name, preferring <paramref name="preferredNamespace"/>.
    /// </summary>
    internal static IdentityUserType? FindExistingDefaultUserClass(IEnumerable<ISymbol> sourceClasses, string preferredNamespace)
    {
        var candidates = sourceClasses.OfType<INamedTypeSymbol>()
            .Where(x => x.Name.Equals(AspNetConstants.Identity.UserClassName, StringComparison.Ordinal))
            .ToList();
        var match = candidates.FirstOrDefault(x => GetNamespace(x).Equals(preferredNamespace, StringComparison.Ordinal)) ??
            candidates.FirstOrDefault();
        return match is null ? null : FromSymbol(match);
    }

    private static IdentityUserType FromSymbol(INamedTypeSymbol symbol) =>
        new(symbol.Name, GetNamespace(symbol));

    // Used when the semantic model cannot bind the type, e.g. when the compilation is missing ASP.NET Core references.
    private static IdentityUserType FromTypeName(string typeName, IEnumerable<ISymbol> sourceClasses)
    {
        typeName = typeName.Replace("global::", string.Empty, StringComparison.Ordinal);
        var lastDot = typeName.LastIndexOf('.');
        var name = lastDot >= 0 ? typeName[(lastDot + 1)..] : typeName;
        var typeNamespace = lastDot >= 0 ? typeName[..lastDot] : null;

        var sourceClass = sourceClasses.OfType<INamedTypeSymbol>().FirstOrDefault(x =>
            x.Name.Equals(name, StringComparison.Ordinal) &&
            (typeNamespace is null || GetNamespace(x).Equals(typeNamespace, StringComparison.Ordinal)));
        if (sourceClass is not null)
        {
            return FromSymbol(sourceClass);
        }

        if (typeNamespace is null && name.Equals(AspNetConstants.Identity.IdentityUserClassName, StringComparison.Ordinal))
        {
            return CreateDefaultIdentityUser();
        }

        return new(name, typeNamespace ?? string.Empty);
    }

    private static string GetNamespace(INamedTypeSymbol symbol) =>
        symbol.ContainingNamespace is null || symbol.ContainingNamespace.IsGlobalNamespace
            ? string.Empty
            : symbol.ContainingNamespace.ToDisplayString();
}
