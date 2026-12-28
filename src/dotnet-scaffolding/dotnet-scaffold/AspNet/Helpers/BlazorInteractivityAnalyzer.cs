// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.DotNet.Scaffolding.Roslyn;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;

/// <summary>
/// Analyzes the Blazor registrations in a project's Program.cs with the semantic model, so that only registrations
/// that bind to the ASP.NET Core APIs count.
/// </summary>
internal static class BlazorInteractivityAnalyzer
{
    /// <summary>
    /// The Blazor hosting configuration registered in Program.cs.
    /// </summary>
    /// <param name="UsesRazorComponents">'builder.Services.AddRazorComponents()' is registered (a Blazor Web App).</param>
    /// <param name="UsesInteractiveServer">'.AddInteractiveServerComponents()' is registered.</param>
    /// <param name="UsesInteractiveWebAssembly">'.AddInteractiveWebAssemblyComponents()' is registered.</param>
    /// <param name="MapsRazorComponents">'app.MapRazorComponents&lt;...&gt;()' is called.</param>
    /// <param name="MapsInteractiveServerRenderMode">'.AddInteractiveServerRenderMode()' is chained on the mapped components.</param>
    /// <param name="MapsInteractiveWebAssemblyRenderMode">'.AddInteractiveWebAssemblyRenderMode()' is chained on the mapped components.</param>
    internal sealed record BlazorInteractivity(
        bool UsesRazorComponents,
        bool UsesInteractiveServer,
        bool UsesInteractiveWebAssembly,
        bool MapsRazorComponents,
        bool MapsInteractiveServerRenderMode,
        bool MapsInteractiveWebAssemblyRenderMode)
    {
        /// <summary>
        /// True when the app registers both Server and WebAssembly interactivity, which is what the Auto render mode needs.
        /// </summary>
        public bool UsesInteractiveAuto => UsesInteractiveServer && UsesInteractiveWebAssembly;

        /// <summary>
        /// True when Interactive Server can run: both the service registration and the endpoint render mode are configured.
        /// </summary>
        public bool HasCompleteInteractiveServer => UsesInteractiveServer && MapsInteractiveServerRenderMode;

        /// <summary>
        /// True when only one of the Interactive Server service registration and endpoint render mode is configured.
        /// </summary>
        public bool HasPartialInteractiveServer => UsesInteractiveServer != MapsInteractiveServerRenderMode;

        /// <summary>
        /// True when Interactive WebAssembly can run: both the service registration and the endpoint render mode are configured.
        /// </summary>
        public bool HasCompleteInteractiveWebAssembly => UsesInteractiveWebAssembly && MapsInteractiveWebAssemblyRenderMode;

        /// <summary>
        /// True when only one of the Interactive WebAssembly service registration and endpoint render mode is configured.
        /// </summary>
        public bool HasPartialInteractiveWebAssembly => UsesInteractiveWebAssembly != MapsInteractiveWebAssemblyRenderMode;
    }

    /// <summary>
    /// Analyzes <paramref name="programDocument"/>. Returns an actionable error instead of guessing when the Blazor APIs
    /// cannot be resolved: an unresolved registration is not an absent registration.
    /// </summary>
    /// <param name="programDocument">The Program.cs document from the project's Roslyn workspace.</param>
    /// <param name="programPath">The Program.cs path, for diagnostics.</param>
    /// <param name="projectPath">The project path, for diagnostics.</param>
    /// <param name="allowSyntaxFallback">
    /// When the semantic model cannot resolve a Blazor registration, match its name on a plausible Blazor receiver
    /// instead of failing, preserving semantic results for calls that bind. This covers unrestored projects: the framework reference pack may
    /// be missing, and registrations from packages (such as 'AddInteractiveWebAssemblyComponents()' from
    /// Microsoft.AspNetCore.Components.WebAssembly.Server) do not resolve until the packages are restored.
    /// </param>
    internal static async Task<(BlazorInteractivity? Interactivity, string? Error)> AnalyzeAsync(Document? programDocument, string programPath, string? projectPath, bool allowSyntaxFallback = false)
    {
        var semanticModel = programDocument is null ? null : await programDocument.GetSemanticModelAsync();
        var programRoot = programDocument is null ? null : await programDocument.GetSyntaxRootAsync();
        var blazorApisAvailable = semanticModel?.Compilation.GetTypeByMetadataName(BlazorCrudHelper.IRazorComponentsBuilderType) is not null;

        SimpleNameSyntax? unresolvedRegistration = null;
        var mapsRazorComponents = false;
        if (blazorApisAvailable && semanticModel is not null && programRoot is not null)
        {
            foreach (var name in programRoot.DescendantNodes().OfType<SimpleNameSyntax>())
            {
                var methodName = name.Identifier.ValueText;
                if (methodName is not (BlazorCrudHelper.AddRazorComponentsMethod or BlazorCrudHelper.MapRazorComponentsMethod
                    or BlazorCrudHelper.AddInteractiveServerComponentsMethod or BlazorCrudHelper.AddInteractiveWebAssemblyComponentsMethod
                    or BlazorCrudHelper.AddInteractiveServerRenderModeMethod or BlazorCrudHelper.AddInteractiveWebAssemblyRenderModeMethod) ||
                    !IsInvokedName(name))
                {
                    continue;
                }

                var symbolInfo = semanticModel.GetSymbolInfo(name);
                if (methodName == BlazorCrudHelper.MapRazorComponentsMethod && IsRazorComponentMapping(name, symbolInfo, semanticModel))
                {
                    mapsRazorComponents = true;
                }
                else if (symbolInfo.Symbol is null)
                {
                    unresolvedRegistration = name;
                    break;
                }
            }
        }

        if (allowSyntaxFallback && programRoot is not null && semanticModel is not null && (!blazorApisAvailable || unresolvedRegistration is not null))
        {
            async Task<bool> HasRegistration(string methodName, string receiverType)
            {
                if (methodName != BlazorCrudHelper.MapRazorComponentsMethod &&
                    await RoslynUtilities.CheckDocumentForMethodInvocationAsync(programDocument!, methodName, receiverType))
                {
                    return true;
                }

                return programRoot.DescendantNodes().OfType<SimpleNameSyntax>().Any(name =>
                    name.Identifier.ValueText == methodName && IsInvokedName(name) &&
                    (methodName == BlazorCrudHelper.MapRazorComponentsMethod && IsRazorComponentMapping(name, semanticModel.GetSymbolInfo(name), semanticModel) ||
                     semanticModel.GetSymbolInfo(name).Symbol is null && HasPlausibleReceiver(name, receiverType, semanticModel)));
            }

            return (new BlazorInteractivity(
                await HasRegistration(BlazorCrudHelper.AddRazorComponentsMethod, BlazorCrudHelper.IServiceCollectionType),
                await HasRegistration(BlazorCrudHelper.AddInteractiveServerComponentsMethod, BlazorCrudHelper.IRazorComponentsBuilderType),
                await HasRegistration(BlazorCrudHelper.AddInteractiveWebAssemblyComponentsMethod, BlazorCrudHelper.IRazorComponentsBuilderType),
                await HasRegistration(BlazorCrudHelper.MapRazorComponentsMethod, BlazorCrudHelper.IEndpointRouteBuilderContainingType),
                await HasRegistration(BlazorCrudHelper.AddInteractiveServerRenderModeMethod, BlazorCrudHelper.RazorComponentsEndpointsConventionBuilderType),
                await HasRegistration(BlazorCrudHelper.AddInteractiveWebAssemblyRenderModeMethod, BlazorCrudHelper.RazorComponentsEndpointsConventionBuilderType)), null);
        }

        static bool HasPlausibleReceiver(SimpleNameSyntax name, string expectedType, SemanticModel semanticModel)
        {
            if (name.Parent is not MemberAccessExpressionSyntax access)
            {
                return false;
            }

            var type = semanticModel.GetTypeInfo(access.Expression).Type;
            if (type?.ToDisplayString() == expectedType ||
                type?.AllInterfaces.Any(@interface => @interface.ToDisplayString() == expectedType) == true)
            {
                return true;
            }

            if (type is not null && type.TypeKind is not (TypeKind.Error or TypeKind.Dynamic))
            {
                return false;
            }

            return access.Expression switch
            {
                IdentifierNameSyntax identifier => identifier.Identifier.ValueText is "services" or "app" ||
                    expectedType == BlazorCrudHelper.IEndpointRouteBuilderContainingType &&
                    IsWebApplicationLocal(identifier, semanticModel),
                MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText == "Services",
                InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax parent } =>
                    parent.Name.Identifier.ValueText switch
                    {
                        BlazorCrudHelper.AddRazorComponentsMethod => HasPlausibleReceiver(parent.Name, BlazorCrudHelper.IServiceCollectionType, semanticModel),
                        BlazorCrudHelper.MapRazorComponentsMethod => HasPlausibleReceiver(parent.Name, BlazorCrudHelper.IEndpointRouteBuilderContainingType, semanticModel),
                        BlazorCrudHelper.AddInteractiveServerComponentsMethod or BlazorCrudHelper.AddInteractiveWebAssemblyComponentsMethod =>
                            HasPlausibleReceiver(parent.Name, BlazorCrudHelper.IRazorComponentsBuilderType, semanticModel),
                        BlazorCrudHelper.AddInteractiveServerRenderModeMethod or BlazorCrudHelper.AddInteractiveWebAssemblyRenderModeMethod =>
                            HasPlausibleReceiver(parent.Name, BlazorCrudHelper.RazorComponentsEndpointsConventionBuilderType, semanticModel),
                        _ => false
                    },
                _ => false
            };
        }

        if (programDocument is null || semanticModel is null || programRoot is null || !blazorApisAvailable)
        {
            return (null, $"Unable to analyze Blazor registrations in '{programPath}'. Ensure the project's SDK and references are available and 'dotnet restore' succeeds.");
        }

        if (unresolvedRegistration is not null)
        {
            return (null, $"Unable to resolve Blazor registration '{unresolvedRegistration}' in '{programPath}'. Check the registration's imports and package references, then run 'dotnet build \"{projectPath}\"' for diagnostics.");
        }

        var interactivity = new BlazorInteractivity(
            await RoslynUtilities.CheckDocumentForMethodInvocationAsync(programDocument, BlazorCrudHelper.AddRazorComponentsMethod, BlazorCrudHelper.IServiceCollectionType),
            await RoslynUtilities.CheckDocumentForMethodInvocationAsync(programDocument, BlazorCrudHelper.AddInteractiveServerComponentsMethod, BlazorCrudHelper.IRazorComponentsBuilderType),
            await RoslynUtilities.CheckDocumentForMethodInvocationAsync(programDocument, BlazorCrudHelper.AddInteractiveWebAssemblyComponentsMethod, BlazorCrudHelper.IRazorComponentsBuilderType),
            mapsRazorComponents,
            await RoslynUtilities.CheckDocumentForMethodInvocationAsync(programDocument, BlazorCrudHelper.AddInteractiveServerRenderModeMethod, BlazorCrudHelper.RazorComponentsEndpointsConventionBuilderType),
            await RoslynUtilities.CheckDocumentForMethodInvocationAsync(programDocument, BlazorCrudHelper.AddInteractiveWebAssemblyRenderModeMethod, BlazorCrudHelper.RazorComponentsEndpointsConventionBuilderType));
        return (interactivity, null);
    }

    private static bool IsWebApplicationLocal(IdentifierNameSyntax identifier, SemanticModel semanticModel)
    {
        return semanticModel.GetSymbolInfo(identifier).Symbol is ILocalSymbol local &&
            local.DeclaringSyntaxReferences is [var declaration] &&
            UnwrapInitializer(declaration) is InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Build", Expression: IdentifierNameSyntax builder }
            } &&
            semanticModel.GetSymbolInfo(builder).Symbol is ILocalSymbol builderLocal &&
            builderLocal.DeclaringSyntaxReferences is [var builderDeclaration] &&
            UnwrapInitializer(builderDeclaration) is InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                {
                    Name.Identifier.ValueText: "CreateBuilder",
                    Expression: IdentifierNameSyntax { Identifier.ValueText: "WebApplication" }
                }
            };

        static ExpressionSyntax? UnwrapInitializer(SyntaxReference declaration)
        {
            var expression = (declaration.GetSyntax() as VariableDeclaratorSyntax)?.Initializer?.Value;
            while (expression is ParenthesizedExpressionSyntax parenthesized)
            {
                expression = parenthesized.Expression;
            }

            return expression;
        }
    }

    private static bool IsRazorComponentMapping(SimpleNameSyntax name, SymbolInfo symbolInfo, SemanticModel semanticModel)
    {
        if (symbolInfo.Symbol is { } symbol)
        {
            return IsFrameworkEndpointMapping(symbol);
        }

        // The Razor-generated App type may be missing, even when the framework method is available.
        return symbolInfo.CandidateSymbols is [var candidate] &&
            IsFrameworkEndpointMapping(candidate) &&
            name is GenericNameSyntax { TypeArgumentList.Arguments: [var componentType] } &&
            semanticModel.GetTypeInfo(componentType).Type is IErrorTypeSymbol;
    }

    private static bool IsFrameworkEndpointMapping(ISymbol symbol)
        => symbol is IMethodSymbol method &&
           method.ContainingType.ToDisplayString() == "Microsoft.AspNetCore.Builder.RazorComponentsEndpointRouteBuilderExtensions";

    /// <summary>
    /// Returns true when a method named <paramref name="methodName"/> is invoked in <paramref name="root"/>. Comments,
    /// string literals and disabled preprocessor blocks are not syntax nodes, so calls in them do not count.
    /// </summary>
    internal static bool IsInvoked(SyntaxNode root, string methodName)
        => root.DescendantNodes().OfType<SimpleNameSyntax>().Any(name => name.Identifier.ValueText == methodName && IsInvokedName(name));

    private static bool IsInvokedName(SimpleNameSyntax name)
        => name.Parent is InvocationExpressionSyntax ||
           name.Parent is MemberAccessExpressionSyntax { Parent: InvocationExpressionSyntax } ||
           name.Parent is MemberBindingExpressionSyntax { Parent: InvocationExpressionSyntax };
}
