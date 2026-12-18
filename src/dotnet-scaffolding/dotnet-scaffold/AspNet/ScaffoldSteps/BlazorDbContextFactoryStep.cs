// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Core.Steps;
using Microsoft.DotNet.Scaffolding.Roslyn.Services;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Models;
using Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps.Settings;
using Microsoft.Extensions.Logging;
using System.Text.RegularExpressions;
using Microsoft.Extensions.Logging.Abstractions;
using Constants = Microsoft.DotNet.Scaffolding.Internal.Constants;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;

internal sealed class BlazorDbContextFactoryStep(ILogger<BlazorDbContextFactoryStep> logger) : ScaffoldStep
{
    public override async Task<bool> ExecuteAsync(ScaffolderContext context, CancellationToken cancellationToken = default)
    {
        if (!context.Properties.TryGetValue(nameof(CrudSettings), out var settingsObject) ||
            settingsObject is not CrudSettings settings ||
            !context.Properties.TryGetValue(nameof(BlazorCrudModel), out var modelObject) ||
            modelObject is not BlazorCrudModel model)
        {
            logger.LogError("Cannot register the Blazor DbContext factory: scaffolding settings or model are missing.");
            return false;
        }

        try
        {
            using var codeService = new CodeService(logger, settings.Project);
            var document = await codeService.GetDocumentAsync("Program.cs")
                ?? throw new InvalidOperationException("Program.cs was not found in the target project.");
            var contextInfo = model.DbContextInfo;
            var contextName = string.IsNullOrEmpty(contextInfo.DbContextNamespace)
                ? contextInfo.DbContextClassName!
                : $"{contextInfo.DbContextNamespace}.{contextInfo.DbContextClassName}";
            var connection = $"builder.Configuration.GetConnectionString(\"{contextInfo.DbContextClassName}\") ?? throw new InvalidOperationException(\"Connection string '{contextInfo.DbContextClassName}' not found.\")";
            var properties = AspNetDbContextHelper.GetDbContextCodeModifierProperties(contextInfo, connection);
            properties.TryGetValue(Constants.CodeModifierPropertyConstants.UseDbMethod, out var useDbMethod);
            var updated = await TryRegisterFactoryAsync(document, contextName, useDbMethod, logger, cancellationToken);
            if (updated is null)
            {
                // Later Blazor recipes must also leave unsupported startup code untouched.
                model.ProjectInfo.CodeChangeOptions?.Remove("EfScenario");
                context.Properties.Remove(Constants.StepConstants.AdditionalCodeModifier);
                return true;
            }

            if (!codeService.TryApplyChanges(updated.Project.Solution))
            {
                logger.LogError("Failed to save the DbContext factory registration in Program.cs.");
                return false;
            }

            logger.LogInformation("Verified DbContext factory registration for '{ContextName}'.", contextName);
            return true;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or ArgumentException)
        {
            logger.LogError(ex, "Failed to register the Blazor DbContext factory: {Message}", ex.Message);
            return false;
        }
    }

    internal static async Task<Document> RegisterFactoryAsync(
        Document document, string contextName, string? useDbMethod, CancellationToken cancellationToken = default, ILogger? logger = null)
        => await TryRegisterFactoryAsync(document, contextName, useDbMethod, logger ?? NullLogger.Instance, cancellationToken) ?? document;

    private static async Task<Document?> TryRegisterFactoryAsync(
        Document document, string contextName, string? useDbMethod, ILogger logger, CancellationToken cancellationToken)
    {
        var builderName = "builder";
        Document? Warn(string reason, bool? reuseExistingOptions = false)
        {
            var provider = reuseExistingOptions == true || string.IsNullOrWhiteSpace(useDbMethod) ? null : SyntaxFactory.ParseExpression(useDbMethod);
            var arguments = "";
            if (provider is InvocationExpressionSyntax invocation && !invocation.ContainsDiagnostics)
            {
                provider = provider.ReplaceNodes(provider.DescendantNodes().OfType<IdentifierNameSyntax>()
                    .Where(identifier => identifier.Identifier.ValueText == "builder"),
                    (identifier, _) => SyntaxFactory.IdentifierName(builderName).WithTriviaFrom(identifier));
                arguments = $"options => options.{provider}";
            }
            else if (reuseExistingOptions == false)
            {
                reason += " Configure the database provider options for this registration.";
            }

            var factory = $"{builderName}.Services.AddDbContextFactory<{contextName}>";
            var scopedRegistration = $"{factory}(lifetime: ServiceLifetime.Scoped);";
            var providerRegistration = $"{factory}({arguments});";
            var adapter = $"{builderName}.Services.AddQuickGridEntityFrameworkAdapter();";
            var registration = reuseExistingOptions switch
            {
                true => $"{scopedRegistration} {adapter}",
                false => $"{providerRegistration} {adapter}",
                null => $"Keep an existing factory for '{contextName}'. If no factory is registered, add only one: " +
                    $"if options for '{contextName}' are already configured, use {scopedRegistration} Otherwise, use {providerRegistration}" +
                    (arguments.Length == 0 ? " Configure the database provider options on this registration." : "") +
                    $" If the QuickGrid adapter is missing, add {adapter}"
            };
            logger.LogWarning("Could not safely update Program.cs. Add before {BuilderName}.Build(): {Registration} {Reason}",
                builderName, registration, reason);
            return null;
        }

        if (await document.GetSyntaxRootAsync(cancellationToken) is not CompilationUnitSyntax root)
        {
            return Warn("Program.cs is not a C# compilation unit.");
        }

        var semanticModel = await document.GetSemanticModelAsync(cancellationToken);
        if (semanticModel is null)
        {
            return Warn("Cannot analyze Program.cs.");
        }

        var builders = root.DescendantNodes().OfType<VariableDeclaratorSyntax>().Where(variable =>
            variable.Initializer?.Value is InvocationExpressionSyntax invocation &&
            semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method &&
            method.Name is "CreateBuilder" or "CreateSlimBuilder" or "CreateEmptyBuilder" &&
            method.ContainingType.ToDisplayString() == "Microsoft.AspNetCore.Builder.WebApplication")
            .ToArray();
        if (builders.Length != 1)
        {
            return Warn("Expected exactly one WebApplication builder declaration.");
        }

        var builder = builders[0];
        builderName = builder.Identifier.Text;
        var contextType = semanticModel.Compilation.GetTypeByMetadataName(contextName);
        if (contextType is null)
        {
            return Warn($"Cannot resolve the selected DbContext '{contextName}'.");
        }

        var builds = root.DescendantNodes().OfType<InvocationExpressionSyntax>().Where(invocation =>
            invocation.Expression is MemberAccessExpressionSyntax
            {
                Expression: IdentifierNameSyntax receiver,
                Name.Identifier.ValueText: "Build"
            } && SymbolEqualityComparer.Default.Equals(
                semanticModel.GetSymbolInfo(receiver, cancellationToken).Symbol,
                semanticModel.GetDeclaredSymbol(builder, cancellationToken)))
            .ToArray();
        if (builds.Length != 1)
        {
            return Warn("Cannot locate exactly one Build call for the selected WebApplication builder.");
        }

        var build = builds[0];
        var buildStatement = build.Ancestors().OfType<StatementSyntax>().FirstOrDefault();
        if (buildStatement is null)
        {
            return Warn("The Build call is not a startup statement.");
        }

        var container = buildStatement.Parent is GlobalStatementSyntax global ? global.Parent : buildStatement.Parent;
        if (buildStatement.Ancestors().Any(node => node is not
            (BlockSyntax or GlobalStatementSyntax or CompilationUnitSyntax or BaseNamespaceDeclarationSyntax or TypeDeclarationSyntax or
                MethodDeclarationSyntax { Identifier.ValueText: "Main" })))
        {
            return Warn("The Build call is not in unconditional application startup code.");
        }

        var conditionalDirectives = GetConditionalDirectives(root);
        bool IsInsideConditionalDirective(SyntaxNode statement) => IsInConditionalRegion(conditionalDirectives, statement);
        if (IsInsideConditionalDirective(buildStatement))
        {
            return Warn($"The {builderName}.Build() call is inside a conditional compilation region.");
        }

        // Registrations in inactive #if branches aren't parsed, so detect them by text only.
        string[] registrationNames = ["AddDbContext", "AddDbContextPool", "ConfigureDbContext", "AddDbContextFactory",
            "AddPooledDbContextFactory", "AddQuickGridEntityFrameworkAdapter"];
        if (root.DescendantTrivia().Any(trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia) &&
            registrationNames.Any(registrationName => trivia.ToString().Contains(registrationName, StringComparison.Ordinal))))
        {
            return Warn("A DbContext or QuickGrid registration may exist in an inactive preprocessor branch.", reuseExistingOptions: null);
        }

        bool IsUnconditionalStartupStatement(InvocationExpressionSyntax invocation)
        {
            var statement = invocation.Ancestors().OfType<StatementSyntax>().FirstOrDefault();
            var parent = statement?.Parent is GlobalStatementSyntax wrapper ? wrapper.Parent : statement?.Parent;
            return parent == container && statement is ExpressionStatementSyntax expressionStatement &&
                !IsInsideConditionalDirective(expressionStatement) &&
                !invocation.Ancestors().TakeWhile(node => node != statement).Any(node =>
                    node is AnonymousFunctionExpressionSyntax or LocalFunctionStatementSyntax or ConditionalExpressionSyntax or
                        ConditionalAccessExpressionSyntax or SwitchExpressionSyntax ||
                    node.IsKind(SyntaxKind.LogicalAndExpression) || node.IsKind(SyntaxKind.LogicalOrExpression) ||
                    node.IsKind(SyntaxKind.CoalesceExpression) || node.IsKind(SyntaxKind.CoalesceAssignmentExpression)) &&
                invocation.SpanStart < build.SpanStart;
        }

        bool IsCalledOnBuilderServices(InvocationExpressionSyntax invocation) =>
            IsBuilderServices(GetServicesExpression(invocation, semanticModel, cancellationToken));

        bool IsBuilderReference(ExpressionSyntax? expression) =>
            expression is IdentifierNameSyntax receiver && SymbolEqualityComparer.Default.Equals(
                semanticModel.GetSymbolInfo(receiver, cancellationToken).Symbol,
                semanticModel.GetDeclaredSymbol(builder, cancellationToken));

        bool IsBuilderServices(ExpressionSyntax? expression) =>
            expression is MemberAccessExpressionSyntax
                {
                    Expression: var receiver,
                    Name.Identifier.ValueText: "Services"
                } && IsBuilderReference(UnwrapParentheses(receiver));

        List<InvocationExpressionSyntax> registrations = [];
        foreach (var invocation in root.DescendantNodes().OfType<InvocationExpressionSyntax>())
        {
            var name = invocation.Expression switch
            {
                MemberAccessExpressionSyntax { Name: GenericNameSyntax generic } => generic,
                MemberBindingExpressionSyntax { Name: GenericNameSyntax generic } => generic,
                GenericNameSyntax generic => generic,
                _ => null
            };
            if (name is null || name.Identifier.ValueText is not
                ("AddDbContext" or "AddDbContextPool" or "ConfigureDbContext" or "AddDbContextFactory" or "AddPooledDbContextFactory"))
            {
                continue;
            }

            var typeArgument = name.Identifier.ValueText is "AddDbContext" or "AddDbContextPool"
                ? name.TypeArgumentList.Arguments.Last()
                : name.TypeArgumentList.Arguments.First();
            if (!SymbolEqualityComparer.Default.Equals(semanticModel.GetTypeInfo(typeArgument, cancellationToken).Type, contextType))
            {
                continue;
            }

            if (semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is not IMethodSymbol method)
            {
                return Warn($"Cannot resolve registration '{invocation}' for '{contextName}'.");
            }

            if (method.ContainingType.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions")
            {
                registrations.Add(invocation);
            }
        }
        var factories = registrations.Where(invocation =>
            semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol
            { Name: "AddDbContextFactory" or "AddPooledDbContextFactory" }).ToArray();
        var hasOptionsRegistration = registrations.Any(invocation =>
            semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol
            { Name: "AddDbContext" or "AddDbContextPool" or "ConfigureDbContext" });
        foreach (var registration in registrations)
        {
            if (!IsUnconditionalStartupStatement(registration))
            {
                return Warn($"Registration for '{contextName}' is not an unconditional startup statement before {builderName}.Build().",
                    hasOptionsRegistration);
            }

            if (!IsCalledOnBuilderServices(registration))
            {
                return Warn($"Cannot verify that registration '{registration}' uses {builderName}.Services.", hasOptionsRegistration);
            }
        }

        ExpressionSyntax? GetReceiver(InvocationExpressionSyntax call) =>
            UnwrapParentheses(call.Expression switch
            {
                MemberAccessExpressionSyntax member => member.Expression,
                MemberBindingExpressionSyntax => call.Ancestors().OfType<ConditionalAccessExpressionSyntax>()
                    .FirstOrDefault(access => access.WhenNotNull.Span.Contains(call.Span))?.Expression,
                _ => null
            });

        bool IsCalledOnBuilderOrChainedServices(InvocationExpressionSyntax invocation)
        {
            var receiver = GetReceiver(invocation);
            if (IsBuilderReference(receiver))
            {
                return true;
            }

            while (receiver is InvocationExpressionSyntax call)
            {
                receiver = GetReceiver(call);
            }

            return IsBuilderServices(receiver);
        }

        // Check the call site only; do not try to infer registration effects from helper bodies.
        if (registrations.Count == 0 && root.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(invocation =>
            semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method &&
            (method.ReducedFrom ?? method).Locations.Any(location => location.IsInSource) &&
            ((method.ReducedFrom is not null && IsCalledOnBuilderOrChainedServices(invocation)) ||
                invocation.ArgumentList.Arguments.Any(argument =>
                    IsBuilderReference(UnwrapParentheses(argument.Expression)) ||
                    IsBuilderServices(UnwrapParentheses(argument.Expression))))))
        {
            return Warn($"A project-defined service registration method may register '{contextName}'.", reuseExistingOptions: null);
        }

        var hasQuickGridAdapter = root.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(invocation =>
            semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol
                { Name: "AddQuickGridEntityFrameworkAdapter", IsExtensionMethod: true } &&
            IsUnconditionalStartupStatement(invocation) &&
            IsCalledOnBuilderServices(invocation));

        if (factories.Length != 0 && hasQuickGridAdapter)
        {
            return document;
        }

        List<StatementSyntax> additions = [];
        var generatesProviderOptions = false;
        if (factories.Length == 0)
        {
            // Existing AddDbContext options can depend on scoped services. Reuse those options
            // with a scoped factory instead of changing the application's context registration.
            var arguments = "lifetime: global::Microsoft.Extensions.DependencyInjection.ServiceLifetime.Scoped";
            if (registrations.Count == 0)
            {
                if (string.IsNullOrWhiteSpace(useDbMethod) ||
                    SyntaxFactory.ParseExpression(useDbMethod) is not InvocationExpressionSyntax providerCall ||
                    providerCall.ContainsDiagnostics || providerCall.ArgumentList.Arguments.Count == 0)
                {
                    return Warn("The selected database provider did not produce an options invocation.");
                }

                providerCall = providerCall.ReplaceNodes(providerCall.DescendantNodes().OfType<IdentifierNameSyntax>()
                    .Where(identifier => identifier.Identifier.ValueText == "builder"),
                    (identifier, _) => SyntaxFactory.IdentifierName(builderName).WithTriviaFrom(identifier));
                var baseName = $"{char.ToLowerInvariant(contextType.Name[0])}{contextType.Name[1..]}ConnectionString";
                var connectionName = baseName;
                var suffix = 1;
                var identifiers = root.DescendantTokens().Where(token => token.IsKind(SyntaxKind.IdentifierToken))
                    .Select(token => token.ValueText).ToHashSet(StringComparer.Ordinal);
                while (identifiers.Contains(connectionName))
                {
                    connectionName = baseName + suffix++;
                }

                var connectionArgument = providerCall.ArgumentList.Arguments.First();
                additions.Add(SyntaxFactory.ParseStatement($"var {connectionName} = {connectionArgument.Expression};"));
                providerCall = providerCall.ReplaceNode(connectionArgument.Expression, SyntaxFactory.IdentifierName(connectionName));
                arguments = $"options => options.{providerCall}";
                generatesProviderOptions = true;
            }

            var factory = SyntaxFactory.ParseStatement(
                $"{builderName}.Services.AddDbContextFactory<global::{contextName}>({arguments});");
            additions.Add(factory);
        }

        if (!hasQuickGridAdapter)
        {
            additions.Add(SyntaxFactory.ParseStatement($"{builderName}.Services.AddQuickGridEntityFrameworkAdapter();"));
        }

        var generated = new SyntaxAnnotation();

        // Keep the Build statement's directives/comments exactly once by moving them to the first
        // added statement, so the additions are placed after any #endif/#endregion. The other statements
        // keep only the whitespace/blank lines so the spacing matches the original layout.
        var buildTrivia = buildStatement.GetLeadingTrivia();
        static bool IsSpacing(SyntaxTrivia trivia) =>
            trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia);
        // Whitespace next to a removed comment/directive would leave a whitespace-only line, so drop it too.
        var spacing = SyntaxFactory.TriviaList(buildTrivia.Where((trivia, index) =>
            trivia.IsKind(SyntaxKind.EndOfLineTrivia) ||
            trivia.IsKind(SyntaxKind.WhitespaceTrivia) &&
            (index + 1 >= buildTrivia.Count || IsSpacing(buildTrivia[index + 1])) &&
            (index == 0 || IsSpacing(buildTrivia[index - 1]))));
        additions = additions.Select((statement, index) => statement.NormalizeWhitespace()
            .WithLeadingTrivia(index == 0 ? buildTrivia : spacing)
            .WithTrailingTrivia(SyntaxFactory.EndOfLine(Environment.NewLine))
            .WithAdditionalAnnotations(generated)).ToList();
        root = buildStatement.Parent is GlobalStatementSyntax globalStatement
            ? root.ReplaceNode(globalStatement,
                additions.Select(SyntaxFactory.GlobalStatement).Append(globalStatement.WithLeadingTrivia(spacing)))
            : root.ReplaceNode(buildStatement, additions.Append(buildStatement.WithLeadingTrivia(spacing)));
        var updated = document.WithSyntaxRoot(root);

        // Generated calls are extension methods, so each needs an unconditional import (or a global one) to compile in every configuration.
        IEnumerable<ExpressionSyntax> GeneratedExpressions(SyntaxNode currentRoot) =>
            currentRoot.GetAnnotatedNodes(generated).OfType<ExpressionStatementSyntax>().Select(statement => statement.Expression);
        var requiredImports = new List<(string Namespace, Func<SyntaxNode, SemanticModel, bool> IsUnresolved)>
        {
            ("Microsoft.Extensions.DependencyInjection", (currentRoot, model) => GeneratedExpressions(currentRoot)
                .OfType<InvocationExpressionSyntax>().Any(call => model.GetSymbolInfo(call, cancellationToken).Symbol is not IMethodSymbol))
        };
        if (generatesProviderOptions)
        {
            requiredImports.Add(("Microsoft.EntityFrameworkCore", (currentRoot, model) => GeneratedExpressions(currentRoot)
                .SelectMany(expression => expression.DescendantNodes().OfType<InvocationExpressionSyntax>())
                .Any(call => call.Expression is MemberAccessExpressionSyntax { Expression: IdentifierNameSyntax { Identifier.ValueText: "options" } } &&
                    model.GetSymbolInfo(call, cancellationToken).Symbol is null)));
        }

        foreach (var (importName, isUnresolved) in requiredImports)
        {
            var currentRoot = (CompilationUnitSyntax)(await updated.GetSyntaxRootAsync(cancellationToken))!;
            var imports = currentRoot.Usings.Where(usingDirective => usingDirective.Alias is null &&
                !usingDirective.StaticKeyword.IsKind(SyntaxKind.StaticKeyword) &&
                usingDirective.Name?.WithoutTrivia().ToString() == importName).ToArray();
            var currentDirectives = GetConditionalDirectives(currentRoot);
            if (imports.Any(usingDirective => !IsInConditionalRegion(currentDirectives, usingDirective)))
            {
                continue;
            }

            // An unconditional import would duplicate a conditional one in another configuration (CS0105),
            // including one in an inactive #if branch, which isn't parsed, so detect that by text.
            const string ManualImportGuidance = " Move or replace the conditional 'using {0};' with an unconditional import outside any #if region (do not add a second copy, which causes CS0105), and keep the registrations before Build().";
            var inactiveImport = new Regex(@"^\s*(global\s+)?using\s+" + string.Join(@"\s*\.\s*", importName.Split('.').Select(Regex.Escape)) + @"\s*;",
                RegexOptions.Multiline | RegexOptions.CultureInvariant);
            if (imports.Length != 0 || currentRoot.DescendantTrivia().Any(trivia => trivia.IsKind(SyntaxKind.DisabledTextTrivia) &&
                inactiveImport.IsMatch(trivia.ToString())))
            {
                return Warn($"Cannot safely add 'using {importName};' because it is imported conditionally." +
                    string.Format(ManualImportGuidance, importName), reuseExistingOptions: null);
            }

            // A conditional static import only resolves the calls in some configurations, so it can't prove availability.
            var currentModel = await updated.GetSemanticModelAsync(cancellationToken);
            var staticImports = currentRoot.Usings.Where(usingDirective => usingDirective.StaticKeyword.IsKind(SyntaxKind.StaticKeyword)).ToArray();
            var anyConditionalStatic = staticImports.Any(usingDirective => IsInConditionalRegion(currentDirectives, usingDirective));
            if (!anyConditionalStatic && currentModel is not null && !isUnresolved(currentRoot, currentModel))
            {
                continue;
            }

            var withImport = TryAddUsing(currentRoot, importName);
            if (withImport is null)
            {
                return Warn($"Cannot safely add 'using {importName};' to Program.cs." +
                    string.Format(ManualImportGuidance, importName), reuseExistingOptions: null);
            }

            updated = updated.WithSyntaxRoot(withImport);
        }

        var finalRoot = await updated.GetSyntaxRootAsync(cancellationToken);
        var finalModel = await updated.GetSemanticModelAsync(cancellationToken);
        if (finalRoot is null || finalModel is null || GeneratedExpressions(finalRoot).OfType<InvocationExpressionSyntax>()
            .Any(call => finalModel.GetSymbolInfo(call, cancellationToken).Symbol is not IMethodSymbol))
        {
            return Warn("The generated registration could not be resolved.", factories.Length != 0 ? null : registrations.Count != 0);
        }

        if (factories.Length == 0)
        {
            var updatedRoot = await updated.GetSyntaxRootAsync(cancellationToken);
            var updatedModel = await updated.GetSemanticModelAsync(cancellationToken);
            if (updatedRoot is null || updatedModel is null ||
                !updatedRoot.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(invocation =>
                    updatedModel.GetSymbolInfo(invocation, cancellationToken).Symbol is IMethodSymbol method &&
                    method.Name == "AddDbContextFactory" &&
                    method.ContainingType.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions" &&
                    method.TypeArguments[0].ToDisplayString() == contextType.ToDisplayString()))
            {
                return Warn($"The generated IDbContextFactory<{contextName}> registration could not be resolved.", registrations.Count != 0);
            }
        }

        return updated;
    }

    private static DirectiveTriviaSyntax[] GetConditionalDirectives(CompilationUnitSyntax root) =>
        root.DescendantTrivia().Select(trivia => trivia.GetStructure())
            .Where(directive => directive is IfDirectiveTriviaSyntax or ElifDirectiveTriviaSyntax or ElseDirectiveTriviaSyntax)
            .Cast<DirectiveTriviaSyntax>().ToArray();

    private static bool IsInConditionalRegion(DirectiveTriviaSyntax[] conditionalDirectives, SyntaxNode node) =>
        conditionalDirectives.Any(directive =>
            directive.SpanStart < node.SpanStart &&
            directive.GetRelatedDirectives().OfType<EndIfDirectiveTriviaSyntax>().All(endIf => endIf.SpanStart > node.SpanStart));

    // Adds 'using <name>;' outside any conditional region, keeping leading #define/#undef directives first.
    // Returns null when no such position can be established.
    private static CompilationUnitSyntax? TryAddUsing(CompilationUnitSyntax root, string name)
    {
        var directives = GetConditionalDirectives(root);
        var newUsing = SyntaxFactory.UsingDirective(SyntaxFactory.ParseName(name)).NormalizeWhitespace();
        var unconditional = root.Usings.Where(usingDirective => !IsInConditionalRegion(directives, usingDirective)).ToArray();
        var anchor = unconditional.LastOrDefault(usingDirective => !usingDirective.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)) ??
            (unconditional.Length != 0 && unconditional[^1] == root.Usings[^1] ? unconditional[^1] : null);
        if (anchor is not null)
        {
            return root.WithUsings(root.Usings.Insert(root.Usings.IndexOf(anchor) + 1,
                newUsing.WithTrailingTrivia(SyntaxFactory.EndOfLine(Environment.NewLine))));
        }

        if (root.Externs.Count != 0 || root.Usings.Any(usingDirective => usingDirective.GlobalKeyword.IsKind(SyntaxKind.GlobalKeyword)))
        {
            return null;
        }

        var first = root.GetFirstToken();
        var leading = first.LeadingTrivia;
        var lastDefine = leading.ToList().FindLastIndex(trivia =>
            trivia.IsKind(SyntaxKind.DefineDirectiveTrivia) || trivia.IsKind(SyntaxKind.UndefDirectiveTrivia));
        // Without #define/#undef, still keep a leading license/comment block above the new using.
        var headLength = lastDefine >= 0 ? lastDefine + 1 : leading.TakeWhile(trivia =>
            trivia.IsKind(SyntaxKind.SingleLineCommentTrivia) || trivia.IsKind(SyntaxKind.MultiLineCommentTrivia) ||
            trivia.IsKind(SyntaxKind.WhitespaceTrivia) || trivia.IsKind(SyntaxKind.EndOfLineTrivia)).Count();
        var head = leading.Take(headLength).ToList();
        if (head.Any(trivia => trivia.GetStructure() is IfDirectiveTriviaSyntax or ElifDirectiveTriviaSyntax or ElseDirectiveTriviaSyntax or EndIfDirectiveTriviaSyntax))
        {
            return null;
        }

        root = root.ReplaceToken(first, first.WithLeadingTrivia(leading.Skip(headLength)));
        return root.WithUsings(root.Usings.Insert(0,
            newUsing.WithLeadingTrivia(head).WithTrailingTrivia(SyntaxFactory.EndOfLine(Environment.NewLine))));
    }

    private static ExpressionSyntax? GetServicesExpression(
        InvocationExpressionSyntax invocation, SemanticModel semanticModel, CancellationToken cancellationToken)
    {
        var method = (IMethodSymbol)semanticModel.GetSymbolInfo(invocation, cancellationToken).Symbol!;
        var services = method.ReducedFrom is not null && invocation.Expression is MemberAccessExpressionSyntax member
            ? member.Expression
            : (invocation.ArgumentList.Arguments.FirstOrDefault(argument =>
                argument.NameColon?.Name.Identifier.ValueText == method.Parameters[0].Name) ??
                invocation.ArgumentList.Arguments.FirstOrDefault(argument => argument.NameColon is null))?.Expression;
        services = UnwrapParentheses(services);
        return services is InvocationExpressionSyntax chained &&
            semanticModel.GetSymbolInfo(chained, cancellationToken).Symbol is IMethodSymbol chainedMethod &&
            chainedMethod.ContainingType.ToDisplayString() == "Microsoft.Extensions.DependencyInjection.EntityFrameworkServiceCollectionExtensions"
                ? GetServicesExpression(chained, semanticModel, cancellationToken)
                : services;
    }

    private static ExpressionSyntax? UnwrapParentheses(ExpressionSyntax? expression)
    {
        while (expression is ParenthesizedExpressionSyntax parentheses)
        {
            expression = parentheses.Expression;
        }

        return expression;
    }
}
