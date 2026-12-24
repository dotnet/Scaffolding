// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.Data;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.Formatting;
using Microsoft.CodeAnalysis.Operations;
using Microsoft.DotNet.Scaffolding.CodeModification.CodeChange;
using Microsoft.DotNet.Scaffolding.CodeModification.Helpers;
using Microsoft.Extensions.Logging;

namespace Microsoft.DotNet.Scaffolding.CodeModification;

internal class DocumentBuilder
{
    private readonly CodeFile _codeFile;
    private readonly ILogger _consoleLogger;
    private readonly Document _document;
    private readonly IList<string> _options;
    private readonly string? _dbContextNamespace;

    public DocumentBuilder(
        Document document,
        CodeFile codeFile,
        IList<string> options,
        ILogger consoleLogger,
        string? dbContextNamespace = null)
    {
        _document = document ?? throw new ArgumentNullException(nameof(document));
        _codeFile = codeFile ?? throw new ArgumentNullException(nameof(codeFile));
        _options = options ?? [];
        _consoleLogger = consoleLogger ?? throw new ArgumentNullException(nameof(consoleLogger));
        _dbContextNamespace = dbContextNamespace;
    }

    public async Task<Document> RunAsync()
    {
        var document = _document;
        var syntaxRoot = await document.GetSyntaxRootAsync() as CompilationUnitSyntax;
        if (syntaxRoot is not null && _codeFile.Methods is not null &&
            _codeFile.Methods.Values.Any(method => method.CodeChanges?.Any(change => change.InvocationArguments is not null) is true))
        {
            var invocationSemanticModel = await document.GetSemanticModelAsync();
            var scopedChanges = new Dictionary<SyntaxNode, List<CodeSnippet>>();
            foreach (var method in _codeFile.Methods.Values)
            {
                method.CodeChanges = ExpandInvocationArguments(ProjectModifierHelper.FilterCodeSnippets(method.CodeChanges, _options) ?? [], syntaxRoot, invocationSemanticModel, scopedChanges);
            }

            syntaxRoot = syntaxRoot.TrackNodes(scopedChanges.Keys);
            foreach (var (originalAnchor, changes) in scopedChanges)
            {
                var anchor = syntaxRoot.GetCurrentNode(originalAnchor)!;
                var filteredChanges = ProjectModifierHelper.FilterCodeSnippets(changes.ToArray(), _options) ?? [];
                var statements = filteredChanges.Select(change =>
                    SyntaxFactory.ParseStatement(change.Block.TrimEnd(' ', '\r', '\n', ';') + ";")).ToArray();
                // Only the contiguous configuration immediately after this registration belongs
                // to it. An earlier registration may have used a different value of the same local.
                var existingStatements = anchor.Parent!.ChildNodes().SkipWhile(node => node != anchor).Skip(1)
                    .Select(node => node is GlobalStatementSyntax global ? global.Statement : node)
                    .TakeWhile(node => statements.Any(statement => SyntaxFactory.AreEquivalent(node, statement))).ToArray();
                foreach (var change in Enumerable.Reverse(filteredChanges))
                {
                    var statement = SyntaxFactory.ParseStatement(change.Block.TrimEnd(' ', '\r', '\n', ';') + ";");
                    if (!existingStatements.Any(node => SyntaxFactory.AreEquivalent(node, statement)))
                    {
                        var nodes = GetNodeInsertionList(change, anchor.Parent!.Kind())!;
                        syntaxRoot = syntaxRoot.InsertNodesAfter(anchor, nodes);
                        anchor = syntaxRoot.GetCurrentNode(originalAnchor)!;
                    }
                }
            }
            document = document.WithSyntaxRoot(syntaxRoot);
            syntaxRoot = await document.GetSyntaxRootAsync() as CompilationUnitSyntax;
        }
        var output = new StringBuilder();
        var semanticModel = _codeFile.FileName == "Program.cs" ? await document.GetSemanticModelAsync() : null;
        var modifiedRoot = ModifyRoot(syntaxRoot, _options, output, semanticModel);
        if (output.Length > 0)
        {
            _consoleLogger.LogInformation(output.ToString());
        }
        if (modifiedRoot != null)
        {
            return document.WithSyntaxRoot(modifiedRoot);
        }

        //return the same document if syntax root came back null.
        return document;
    }

    internal static CodeSnippet[] ExpandInvocationArguments(CodeSnippet[] snippets, SyntaxNode root, SemanticModel? semanticModel,
        Dictionary<SyntaxNode, List<CodeSnippet>>? scopedChanges = null)
    {
        var result = new List<CodeSnippet>();
        foreach (var snippet in snippets)
        {
            if (snippet.InvocationArguments is null)
            {
                result.Add(snippet);
                continue;
            }

            var invocations = root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                .Where(invocation => IsInvocation(invocation, snippet.Parent)).ToArray();
            foreach (var invocation in invocations)
            {
                var block = snippet.Block;
                foreach (var (parameter, defaultValue) in snippet.InvocationArguments)
                {
                    var argument = invocation.ArgumentList.Arguments
                        .FirstOrDefault(argument => argument.NameColon?.Name.Identifier.ValueText == parameter)?.Expression;
                    if (argument is null && semanticModel?.GetOperation(invocation) is IInvocationOperation operation)
                    {
                        argument = operation.Arguments.FirstOrDefault(argument =>
                            argument.Parameter?.Name == parameter && !argument.IsImplicit)?.Value.Syntax as ExpressionSyntax;
                    }

                    // A single required argument leaves the optional named options argument at its default.
                    // Multiple positional arguments require binding to the actual overload.
                    if (argument is null && invocation.ArgumentList.Arguments.Count(argument => argument.NameColon is null) > 1 &&
                        semanticModel?.GetOperation(invocation) is not IInvocationOperation)
                    {
                        throw new InvalidOperationException($"Unable to resolve '{parameter}' in '{invocation}'. Restore the project's packages and ensure it compiles before scaffolding.");
                    }

                    var value = defaultValue;
                    if (argument is not null)
                    {
                        var constant = semanticModel?.GetConstantValue(argument) ?? default;
                        if (constant.HasValue && constant.Value is string text)
                        {
                            value = SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(text)).ToString();
                        }
                        else if (argument is LiteralExpressionSyntax { Token.Value: string literal })
                        {
                            value = SyntaxFactory.LiteralExpression(SyntaxKind.StringLiteralExpression, SyntaxFactory.Literal(literal)).ToString();
                        }
                        else
                        {
                            if (!CanReuseVariable(argument, invocation, semanticModel, requireString: true))
                            {
                                throw new InvalidOperationException($"Unable to safely reuse '{parameter}' expression '{argument}' in '{invocation}'. Evaluate it into a constant or an uncaptured, non-ref string local variable before the registration, and do not assign that variable within the registration statement.");
                            }
                            value = argument.WithoutTrivia().ToString();
                        }
                    }

                    block = block.Replace($"${parameter}$", value, StringComparison.Ordinal);
                }

                var statement = invocation.Ancestors().OfType<StatementSyntax>().FirstOrDefault();
                SyntaxNode? anchor = statement?.Parent is GlobalStatementSyntax global ? global : statement;
                SyntaxNode expression = invocation;
                while (expression.Parent is MemberAccessExpressionSyntax member && member.Expression == expression ||
                    expression.Parent is InvocationExpressionSyntax call && call.Expression == expression ||
                    expression.Parent is ParenthesizedExpressionSyntax)
                {
                    expression = expression.Parent;
                }
                // Only a standalone receiver chain executes unconditionally with its statement.
                // Arguments, expression-bodied lambdas and conditional expressions need a rewrite
                // rather than an insertion after their enclosing statement.
                var standalone = statement is ExpressionStatementSyntax expressionStatement && expressionStatement.Expression == expression ||
                    statement is LocalDeclarationStatementSyntax local && local.Declaration.Variables.Count == 1 &&
                        local.Declaration.Variables[0].Initializer?.Value == expression;
                if (scopedChanges is null || anchor?.Parent is not (BlockSyntax or CompilationUnitSyntax) || !standalone)
                {
                    throw new InvalidOperationException($"Unable to preserve the scope of '{invocation}'. Use a standalone registration statement inside a block.");
                }

                var scopedSnippet = snippet.WithBlock(BindServiceReceiver(block, invocation, semanticModel));
                if (!scopedChanges.TryGetValue(anchor, out var changes))
                {
                    scopedChanges.Add(anchor, changes = []);
                }
                if (!changes.Any(change => change.Block == scopedSnippet.Block))
                {
                    changes.Add(scopedSnippet);
                }
            }

            if (invocations.Length == 0)
            {
                var block = snippet.Block;
                foreach (var (parameter, defaultValue) in snippet.InvocationArguments)
                {
                    block = block.Replace($"${parameter}$", defaultValue, StringComparison.Ordinal);
                }
                result.Add(snippet.WithBlock(block));
            }
        }
        return result.ToArray();
    }

    private static bool CanReuseVariable(ExpressionSyntax expression, InvocationExpressionSyntax invocation, SemanticModel? semanticModel,
        bool requireString = false)
    {
        if (expression is not IdentifierNameSyntax || semanticModel is null)
        {
            return false;
        }

        var symbol = semanticModel.GetSymbolInfo(expression).Symbol;
        var type = symbol switch
        {
            ILocalSymbol { RefKind: RefKind.None } local => local.Type,
            IParameterSymbol { RefKind: RefKind.None } parameter => parameter.Type,
            _ => null
        };
        var declaration = symbol?.DeclaringSyntaxReferences.FirstOrDefault()?.GetSyntax();
        var statement = invocation.Ancestors().OfType<StatementSyntax>().FirstOrDefault();
        if (type is null || requireString && type.SpecialType != SpecialType.System_String || declaration is null || statement is null)
        {
            return false;
        }

        static SyntaxNode? GetFunction(SyntaxNode node) => node.Ancestors().FirstOrDefault(ancestor =>
            ancestor is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or AnonymousFunctionExpressionSyntax);

        var function = GetFunction(declaration);
        var references = (function ?? declaration.SyntaxTree.GetRoot()).DescendantNodes().OfType<IdentifierNameSyntax>()
            .Where(node => SymbolEqualityComparer.Default.Equals(semanticModel.GetSymbolInfo(node).Symbol, symbol)).ToArray();
        var captured = references.Any(reference => GetFunction(reference)?.Span != function?.Span);
        // Even a simple local read is unsafe if a later argument or chained call can change
        // its storage through a mutable closure/ref alias, or if this statement assigns it.
        foreach (var reference in references)
        {
            var operation = semanticModel.GetOperation(reference);
            // Follow tuple targets, but not member/indexer receivers that only mutate the object.
            while (operation?.Parent is IConversionOperation or IParenthesizedOperation or ITupleOperation)
            {
                operation = operation.Parent;
            }
            if (operation?.Parent is IArgumentOperation { Parameter.RefKind: not RefKind.None } ||
                reference.Ancestors().Any(node => node is RefExpressionSyntax or MakeRefExpressionSyntax ||
                    node is ArgumentSyntax argument && !argument.RefKindKeyword.IsKind(SyntaxKind.None)) ||
                (captured || statement.Span.Contains(reference.Span)) &&
                    (operation?.Parent is IAssignmentOperation assignment && assignment.Target == operation ||
                    operation?.Parent is IIncrementOrDecrementOperation increment && increment.Target == operation))
            {
                return false;
            }
        }
        return true;
    }

    private static bool CanReuseServiceCollection(ExpressionSyntax expression, InvocationExpressionSyntax invocation, SemanticModel? semanticModel)
    {
        if (CanReuseVariable(expression, invocation, semanticModel))
        {
            return true;
        }

        // WebApplicationBuilder owns a stable service collection. Arbitrary getters and
        // factory receivers must not be evaluated again after the registration.
        return expression is MemberAccessExpressionSyntax member &&
            semanticModel?.GetSymbolInfo(member).Symbol is IPropertySymbol { Name: "Services", IsStatic: false, GetMethod: not null, SetMethod: null } property &&
            property.ContainingType.ToDisplayString() == "Microsoft.AspNetCore.Builder.WebApplicationBuilder" &&
            property.ContainingAssembly.Identity.Name == "Microsoft.AspNetCore" &&
            CanReuseVariable(member.Expression, invocation, semanticModel);
    }

    private static string BindServiceReceiver(string block, InvocationExpressionSyntax invocation, SemanticModel? semanticModel)
    {
        // Follow only the receiver chain, not invocations in options lambdas or arguments.
        ExpressionSyntax? receiver = (invocation.Expression as MemberAccessExpressionSyntax)?.Expression;
        bool hasAuthenticationCall = false;
        while (receiver is InvocationExpressionSyntax call && call.Expression is MemberAccessExpressionSyntax member)
        {
            if (member.Name.Identifier.ValueText == "AddAuthentication")
            {
                receiver = member.Expression;
                hasAuthenticationCall = true;
                break;
            }
            // Without AddAuthentication, use an existing AuthenticationBuilder only when it
            // is a stable receiver, rather than evaluating an arbitrary factory call twice.
            if (member.Expression is not InvocationExpressionSyntax)
            {
                break;
            }
            receiver = member.Expression;
        }

        var configuration = SyntaxFactory.ParseStatement(block);
        if (receiver is null || !(hasAuthenticationCall
                ? CanReuseServiceCollection(receiver, invocation, semanticModel)
                : CanReuseVariable(receiver, invocation, semanticModel)) ||
            (!hasAuthenticationCall && semanticModel?.GetTypeInfo(receiver).Type?.GetMembers("Services").Any() is not true) ||
            configuration is not ExpressionStatementSyntax { Expression: InvocationExpressionSyntax { Expression: MemberAccessExpressionSyntax configurationCall } })
        {
            throw new InvalidOperationException($"Unable to safely reuse the service collection for '{invocation}'. Use an uncaptured, non-ref local variable holding the service collection, authentication builder, or WebApplicationBuilder (via its Services property), without assigning it within the registration statement.");
        }

        // An existing AuthenticationBuilder has Services; an AddAuthentication call already
        // supplies the service collection. Neither case replays the registration chain.
        var services = hasAuthenticationCall
            ? receiver
            : SyntaxFactory.MemberAccessExpression(SyntaxKind.SimpleMemberAccessExpression, receiver.WithoutTrivia(), SyntaxFactory.IdentifierName("Services"));
        return configuration.ReplaceNode(configurationCall.Expression, services.WithoutTrivia()).ToString();
    }

    private static bool IsInvocation(InvocationExpressionSyntax invocation, string? name) =>
        invocation.Expression switch
        {
            MemberAccessExpressionSyntax member => member.Name.Identifier.ValueText == name,
            MemberBindingExpressionSyntax member => member.Name.Identifier.ValueText == name,
            SimpleNameSyntax simpleName => simpleName.Identifier.ValueText == name,
            _ => false
        };

    internal static BaseMethodDeclarationSyntax GetModifiedMethod(string fileName, BaseMethodDeclarationSyntax method, Method methodChanges, IList<string> options, StringBuilder? output)
    {
        method = ModifyMethodAttributes(method, methodChanges, options);
        method = AddCodeSnippetsToMethod(fileName, method, methodChanges, options, output);
        method = EditMethodReturnType(method, methodChanges, options);
        method = AddMethodParameters(method, methodChanges, options);
        return method;
    }

    private static BaseMethodDeclarationSyntax ModifyMethodAttributes(BaseMethodDeclarationSyntax method, Method methodChanges, IList<string> options)
    {
        if (methodChanges.Attributes != null && methodChanges.Attributes.Any())
        {
            var attributes = ProjectModifierHelper.FilterCodeBlocks(methodChanges.Attributes, options);
            var methodAttributes = CreateAttributeList(attributes, method.AttributeLists, method.GetLeadingTrivia());

            method = method.WithAttributeLists(methodAttributes);
        }

        return method;
    }

    public CompilationUnitSyntax? ModifyRoot(CompilationUnitSyntax? root, IList<string> options, StringBuilder output, SemanticModel? semanticModel = null)
    {
        if (root is null)
        {
            return null;
        }

        if (!string.IsNullOrEmpty(_codeFile.FileName) && _codeFile.FileName.Equals("Program.cs") &&
            _codeFile.Methods != null && _codeFile.Methods.TryGetValue("Global", out var globalChanges))
        {
            var filteredChanges = ProjectModifierHelper.FilterCodeSnippets(globalChanges.CodeChanges, options);
            var updatedIdentifer = ProjectModifierHelper.GetBuilderVariableIdentifierTransformation(root.Members);
            if (updatedIdentifer.HasValue)
            {
                (string oldValue, string newValue) = updatedIdentifer.Value;
                filteredChanges = ProjectModifierHelper.UpdateVariables(filteredChanges, oldValue, newValue);
            }

            if (!options.Contains(Constants.UseTopLevelStatements, StringComparer.OrdinalIgnoreCase))
            {
                // Global registration guards also cover helpers outside Main's insertion scope.
                filteredChanges = filteredChanges?.Where(change => change.InvocationArguments is not null ||
                    string.IsNullOrEmpty(change.CheckInvocation) ||
                    !root.DescendantNodes().OfType<InvocationExpressionSyntax>()
                        .Any(invocation => IsInvocation(invocation, change.CheckInvocation))).ToArray();
                var mainMethod = root.DescendantNodes().OfType<MethodDeclarationSyntax>()
                    .FirstOrDefault(n => ProjectModifierHelper.Main.Equals(n.Identifier.ToString(), StringComparison.OrdinalIgnoreCase));
                if (mainMethod != null
                    && ApplyChangesToMethod(mainMethod.Body, filteredChanges, _codeFile.FileName, output, semanticModel, _dbContextNamespace) is BlockSyntax updatedBody)
                {
                    var updatedMethod = mainMethod.WithBody(updatedBody);
                    return AddUsings(root.ReplaceNode(mainMethod, updatedMethod), options);
                }
            }
            else if (root.Members.Any(node => node.IsKind(SyntaxKind.GlobalStatement)))
            {
                var updatedRoot = ApplyChangesToMethod(root, filteredChanges, _codeFile.FileName, output, semanticModel, _dbContextNamespace) as CompilationUnitSyntax;
                return AddUsings(updatedRoot ?? root, options);
            }

            return AddUsings(root, options);
        }
        else if (!string.IsNullOrEmpty(_codeFile.FileName))
        {
            root = AddUsings(root, options);
            var namespaceNode = root?.Members.OfType<BaseNamespaceDeclarationSyntax>()?.FirstOrDefault();
            string className = ProjectModifierHelper.GetClassName(_codeFile.FileName);
            // get classNode. All class changes are done on the ClassDeclarationSyntax and then that node is replaced using documentEditor.
            var classDeclarationSyntax = namespaceNode?.
                DescendantNodes().
                OfType<ClassDeclarationSyntax>().
                FirstOrDefault(node =>
                    node.Identifier.ValueText.Contains(className));
            if (classDeclarationSyntax != null)
            {
                var modifiedClassDeclarationSyntax = classDeclarationSyntax;
                //add class properties
                modifiedClassDeclarationSyntax = AddProperties(modifiedClassDeclarationSyntax, options);
                //add class attributes
                modifiedClassDeclarationSyntax = AddClassAttributes(modifiedClassDeclarationSyntax, options);
                //add code snippets/changes.
                if (_codeFile.Methods != null)
                {
                    modifiedClassDeclarationSyntax = ModifyMethods(_codeFile.FileName, modifiedClassDeclarationSyntax, _codeFile.Methods, options,output);
                }

                if (root is SyntaxNode syntaxRoot)
                {
                    root = root.ReplaceNode(classDeclarationSyntax, modifiedClassDeclarationSyntax);
                }
            }
        }

        return root;
    }

    public CompilationUnitSyntax AddUsings(CompilationUnitSyntax docRoot, IList<string> options)
    {
        // adding usings
        if (_codeFile.UsingsWithOptions != null && _codeFile.UsingsWithOptions.Any())
        {
            var usingsWithOptions = FilterUsingsWithOptions(_codeFile, options);
            _codeFile.Usings = _codeFile.Usings?.Concat(usingsWithOptions).ToArray() ?? usingsWithOptions.ToArray();
        }

        var usingNodes = CreateUsings(_codeFile.Usings);
        if (usingNodes.Any() && docRoot.Usings.Count == 0)
        {
            return docRoot.WithUsings(SyntaxFactory.List(usingNodes));
        }
        else
        {
            var uniqueUsings = GetUniqueUsings(docRoot.Usings.ToArray(), usingNodes);
            return uniqueUsings.Any() ? docRoot.WithUsings(docRoot.Usings.AddRange(uniqueUsings)) : docRoot;
        }
    }

    internal static SyntaxList<UsingDirectiveSyntax> GetUniqueUsings(UsingDirectiveSyntax[] existingUsings, UsingDirectiveSyntax[] newUsings)
    {
        return SyntaxFactory.List(
            newUsings.Where(u => !existingUsings.Any(oldUsing => oldUsing.Name != null && oldUsing.Name.ToString().Equals(u.Name?.ToString())))
                     .OrderBy(us => us.Name?.ToString()));
    }

    internal static IList<string> FilterUsingsWithOptions(CodeFile codeFile, IList<string> options)
    {
        List<string> usingsWithOptions = [];
        if (codeFile != null)
        {
            var filteredCodeBlocks = codeFile.UsingsWithOptions?.Where(us => ProjectModifierHelper.FilterOptions(us.Options, options)).ToList();
            if (filteredCodeBlocks != null && filteredCodeBlocks.Count != 0)
            {
                usingsWithOptions = filteredCodeBlocks.Where(cb => !string.IsNullOrEmpty(cb.Block)).Select(cb => cb.Block!).ToList();
            }
        }

        return usingsWithOptions;
    }

    //Add class members to the top of the class.
    public ClassDeclarationSyntax AddProperties(ClassDeclarationSyntax classDeclarationSyntax, IList<string> options)
    {
        var modifiedClassDeclarationSyntax = classDeclarationSyntax;
        if (_codeFile.ClassProperties != null && _codeFile.ClassProperties.Any() && classDeclarationSyntax != null)
        {
            _codeFile.ClassProperties = ProjectModifierHelper.FilterCodeBlocks(_codeFile.ClassProperties, options);
            // get a sample member for leading trivia; trailing trivia should only add a newline.
            var sampleMember = modifiedClassDeclarationSyntax.Members.FirstOrDefault();
            var memberLeadingTrivia = sampleMember?.GetLeadingTrivia() ?? SyntaxFactory.TriviaList(SyntaxFactory.Whitespace("    "));
            var memberTrailingTrivia = SyntaxFactory.TriviaList(SyntaxFactory.CarriageReturnLineFeed);

            //create MemberDeclarationSyntax[] with all the Property strings.
            var classProperties = CreateClassProperties(modifiedClassDeclarationSyntax.Members, memberLeadingTrivia, memberTrailingTrivia);

            if (classProperties.Length > 0)
            {
                //add to the top of the class.
                var members = modifiedClassDeclarationSyntax.Members;
                foreach (var property in classProperties)
                {
                    members = members.Insert(0, property);
                }

                modifiedClassDeclarationSyntax = modifiedClassDeclarationSyntax
                    .WithMembers(members);
            }
        }

        return modifiedClassDeclarationSyntax;
    }

    //Add class attributes '[Attribute]' to a class.
    public ClassDeclarationSyntax AddClassAttributes(ClassDeclarationSyntax classDeclarationSyntax, IList<string> options)
    {
        var modifiedClassDeclarationSyntax = classDeclarationSyntax;
        if (_codeFile.ClassAttributes != null && _codeFile.ClassAttributes.Any() && classDeclarationSyntax != null)
        {
            _codeFile.ClassAttributes = ProjectModifierHelper.FilterCodeBlocks(_codeFile.ClassAttributes, options);
            var classAttributes = CreateAttributeList(_codeFile.ClassAttributes, modifiedClassDeclarationSyntax.AttributeLists, classDeclarationSyntax.GetLeadingTrivia());
            modifiedClassDeclarationSyntax = modifiedClassDeclarationSyntax.WithAttributeLists(classAttributes);
        }
        return modifiedClassDeclarationSyntax;
    }

    internal static ClassDeclarationSyntax ModifyMethods(string fileName, ClassDeclarationSyntax classNode, Dictionary<string, Method> methods, IList<string> options, StringBuilder? output = null)
    {
        foreach ((string methodName, Method methodChanges) in methods)
        {
            if (methodChanges is null || methodChanges.Parameters is null)
            {
                continue;
            }

            var methodNode = ProjectModifierHelper.GetOriginalMethod(classNode, methodName, methodChanges);
            if (methodNode is null)
            {
                continue;
            }

            var parameters = ProjectModifierHelper.VerifyParameters(methodChanges.Parameters, methodNode.ParameterList.Parameters.ToList());
            foreach ((string oldValue, string newValue) in parameters)
            {
                methodChanges.CodeChanges = ProjectModifierHelper.UpdateVariables(methodChanges.CodeChanges, oldValue, newValue);
            }

            var updatedMethodNode = GetModifiedMethod(fileName, methodNode, methodChanges, options, output);
            if (updatedMethodNode != null)
            {
                classNode = classNode.ReplaceNode(methodNode, updatedMethodNode);
            }
        }

        return classNode;
    }

    internal static BaseMethodDeclarationSyntax AddMethodParameters(BaseMethodDeclarationSyntax originalMethod, Method methodChanges, IList<string> options)
    {
        if (methodChanges is null || methodChanges.AddParameters is null || !methodChanges.AddParameters.Any())
        {
            return originalMethod;
        }

        // Filter for IList<string>
        methodChanges.AddParameters = ProjectModifierHelper.FilterCodeBlocks(methodChanges.AddParameters, options);
        return AddParameters(originalMethod, methodChanges.AddParameters, options);
    }

    // Add all the different code snippet.
    internal static BaseMethodDeclarationSyntax AddCodeSnippetsToMethod(string fileName, BaseMethodDeclarationSyntax originalMethod, Method methodChanges, IList<string> options, StringBuilder? output)
    {
        if (methodChanges.CodeChanges == null || !methodChanges.CodeChanges.Any())
        {
            return originalMethod;
        }

        var filteredChanges = ProjectModifierHelper.FilterCodeSnippets(methodChanges.CodeChanges, options);

        if (filteredChanges is null || !filteredChanges.Any())
        {
            return originalMethod;
        }

        var blockSyntax = originalMethod.Body;
        var modifiedMethod = ApplyChangesToMethod(blockSyntax, filteredChanges, fileName, output);

        if (blockSyntax != null && modifiedMethod != null)
        {
            return originalMethod.ReplaceNode(blockSyntax, modifiedMethod);
        }

        return originalMethod;
    }

    internal static SyntaxNode? ApplyChangesToMethod(SyntaxNode? root, CodeSnippet[]? filteredChanges, string? fileName = null, StringBuilder? output = null, SemanticModel? semanticModel = null, string? dbContextNamespace = null)
    {
        if (root is null)
        {
            return null;
        }

        bool changesMade = false;
        if (filteredChanges is null)
        {
            return root;
        }

        var statements = GetDescendantNodes(root);
        var registrations = new Dictionary<CodeSnippet, SyntaxNode>();
        if (statements is not null && semanticModel is not null)
        {
            foreach (var change in filteredChanges)
            {
                if (FindAspireDbContextRegistration(statements, change.Block, semanticModel, dbContextNamespace) is { } registration)
                {
                    registrations[change] = registration;
                }
            }
        }

        var aspireRegistration = registrations.Values.FirstOrDefault();

        foreach (var change in filteredChanges)
        {
            if (registrations.ContainsKey(change) ||
                aspireRegistration is not null && change.CheckBlock == "builder.Configuration.GetConnectionString")
            {
                continue;
            }

            var update = ModifyMethod(root, change, output, aspireRegistration, dbContextNamespace);
            if (update != null)
            {
                changesMade = true;
                root = root.ReplaceNode(root, update);
            }
        }

        if (!changesMade)
        {
            output?.AppendLine(value: $"No modifications made for file: {fileName}");
        }
        else
        {
            output?.AppendLine($"Modified {fileName}");
        }

        return root;
    }

    internal static MethodDeclarationSyntax? GetMethodFromSyntaxRoot(CompilationUnitSyntax root, string methodIdentifier)
    {
        BaseNamespaceDeclarationSyntax? namespaceNode = root.Members.OfType<NamespaceDeclarationSyntax>()?.FirstOrDefault();
        if (namespaceNode == null)
        {
            namespaceNode = root.Members.OfType<FileScopedNamespaceDeclarationSyntax>()?.FirstOrDefault();
        }

        var classNode = namespaceNode?.Members.OfType<ClassDeclarationSyntax>()?.FirstOrDefault() ??
                        root?.Members.OfType<ClassDeclarationSyntax>()?.FirstOrDefault();
        if (classNode?.ChildNodes().FirstOrDefault(
                n => n is MethodDeclarationSyntax syntax &&
                syntax.Identifier.ToString().Equals(methodIdentifier, StringComparison.OrdinalIgnoreCase)) is MethodDeclarationSyntax method)
        {
            return method;
        }
        return null;
    }

    public static CodeSnippet AddLeadingTriviaSpaces(CodeSnippet snippet, int spaces)
    {
        snippet.LeadingTrivia = snippet.LeadingTrivia ?? new Formatting();
        snippet.LeadingTrivia.NumberOfSpaces += spaces;
        return snippet;
    }

    internal static CodeSnippet[] AddLeadingTriviaSpaces(CodeSnippet[] snippets, int spaces)
    {
        for (int i = 0; i < snippets.Length; i++)
        {
            var snippet = snippets[i];
            snippet = AddLeadingTriviaSpaces(snippet, spaces);
            snippets[i] = snippet;
        }

        return snippets;
    }

    internal static SyntaxNode ModifyMethod(SyntaxNode originalMethod, CodeSnippet codeChange, StringBuilder? output = null, SyntaxNode? aspireRegistration = null, string? dbContextNamespace = null)
    {
        SyntaxNode? modifiedMethod = null;
        try
        {
            switch (codeChange.CodeChangeType)
            {
                case CodeChangeType.Lambda:
                    {
                        modifiedMethod = AddOrUpdateLambda(originalMethod, codeChange);
                        break;
                    }
                case CodeChangeType.MemberAccess:
                    {
                        modifiedMethod = AddExpressionToParent(originalMethod, codeChange);
                        break;
                    }
                default:
                    {
                        modifiedMethod = UpdateMethod(originalMethod, codeChange, aspireRegistration, dbContextNamespace);
                        break;
                    }
            }
        }
        catch (Exception exception)
        {
            output?.AppendLine($"Error applying code change: {exception.Message}");
        }

        return modifiedMethod is not null && !modifiedMethod.IsEquivalentTo(originalMethod)
            ? originalMethod.ReplaceNode(originalMethod, modifiedMethod)
            : null!;
    }

    internal static SyntaxNode UpdateMethod(SyntaxNode originalMethod, CodeSnippet codeChange, SyntaxNode? aspireRegistration = null, string? dbContextNamespace = null)
    {
        var children = GetDescendantNodes(originalMethod);
        if (children is null)
        {
            return originalMethod;
        }

        var alreadyExists = codeChange.InvocationArguments is not null
            ? ExecutableStatementExists(children, codeChange.Block) ||
                !string.IsNullOrEmpty(codeChange.CheckBlock) && ExecutableStatementExists(children, codeChange.CheckBlock)
            : !string.IsNullOrEmpty(codeChange.CheckInvocation)
            ? originalMethod.DescendantNodes().OfType<InvocationExpressionSyntax>().Any(invocation => IsInvocation(invocation, codeChange.CheckInvocation))
            : ProjectModifierHelper.StatementExists(children, codeChange.Block) ||
                !string.IsNullOrEmpty(codeChange.CheckBlock) && ProjectModifierHelper.StatementExists(children, codeChange.CheckBlock);
        if (alreadyExists)
        {
            return originalMethod;
        }

        SyntaxNode updatedMethod;
        if (codeChange.InsertBefore?.Any() is true)
        {
            updatedMethod = InsertBefore(codeChange, children, originalMethod);
        }
        else if (!string.IsNullOrEmpty(codeChange.InsertAfter))
        {
            updatedMethod = InsertAfter(codeChange, children, originalMethod, aspireRegistration, dbContextNamespace);
        }
        else
        {
            updatedMethod = GetBlockStatement(originalMethod, codeChange);
        }

        return updatedMethod ?? originalMethod;
    }

    private static SyntaxNode? FindAspireDbContextRegistration(IEnumerable<SyntaxNode> statements, string? block, SemanticModel semanticModel, string? dbContextNamespace)
    {
        if (string.IsNullOrEmpty(block) || SyntaxFactory.ParseExpression(block) is not InvocationExpressionSyntax
            {
                Expression: MemberAccessExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax { Name.Identifier.ValueText: "Services" } services,
                    Name: GenericNameSyntax { Identifier.ValueText: "AddDbContext" } registration
                }
            } || registration.TypeArgumentList.Arguments.Count != 1)
        {
            return null;
        }

        var targetType = registration.TypeArgumentList.Arguments[0];
        if (!string.IsNullOrEmpty(dbContextNamespace) && targetType is IdentifierNameSyntax)
        {
            targetType = SyntaxFactory.ParseTypeName($"global::{dbContextNamespace}.{targetType}");
        }

        var builderIdentifier = services.Expression.ToString();
        var projectBuilderIdentifiers = statements
            .SelectMany(node => node.DescendantNodesAndSelf())
            .OfType<VariableDeclaratorSyntax>()
            .Select(declarator => declarator.Initializer?.Value)
            .OfType<InvocationExpressionSyntax>()
            .Where(invocation => invocation.Expression.ToString().Contains(".CreateBuilder") ||
                invocation.Expression.ToString().EndsWith("CreateBuilder", StringComparison.Ordinal))
            .Select(invocation => invocation.Parent is EqualsValueClauseSyntax
                ? invocation.Parent.Parent is VariableDeclaratorSyntax declarator
                    ? declarator.Identifier.ValueText
                    : null
                : null)
            .Where(identifier => !string.IsNullOrEmpty(identifier))
            .ToArray();

        if (projectBuilderIdentifiers.Length == 1 &&
            projectBuilderIdentifiers[0] is string projectBuilderIdentifier &&
            builderIdentifier is string &&
            builderIdentifier != projectBuilderIdentifier &&
            builderIdentifier is "builder" or "Builder")
        {
            builderIdentifier = projectBuilderIdentifier;
        }

        return statements.FirstOrDefault(node =>
            (node is GlobalStatementSyntax global ? global.Statement : node) is ExpressionStatementSyntax
            {
                Expression: InvocationExpressionSyntax
                {
                    Expression: MemberAccessExpressionSyntax
                    {
                        Name: GenericNameSyntax { Identifier.ValueText: "AddSqlServerDbContext" or "AddNpgsqlDbContext" }
                    } memberAccess
                } invocation
            } &&
            IsSameBuilder(memberAccess.Expression, builderIdentifier) &&
            semanticModel.GetSymbolInfo(invocation).Symbol is IMethodSymbol { ReducedFrom: { } extension, TypeArguments.Length: 1 } method &&
            extension.ContainingNamespace.ToDisplayString() == "Microsoft.Extensions.Hosting" &&
            (extension.Name, extension.ContainingAssembly.Name) is
                ("AddNpgsqlDbContext", "Aspire.Npgsql.EntityFrameworkCore.PostgreSQL") or
                ("AddSqlServerDbContext", "Aspire.Microsoft.EntityFrameworkCore.SqlServer") &&
            method.TypeArguments[0].TypeKind != TypeKind.Error &&
            (SymbolEqualityComparer.Default.Equals(method.TypeArguments[0],
                semanticModel.GetSpeculativeTypeInfo(invocation.SpanStart, targetType,
                    SpeculativeBindingOption.BindAsTypeOrNamespace).Type) ||
             IsSameContextTypeSyntax(invocation, targetType)));
    }

    private static bool IsSameContextTypeSyntax(InvocationExpressionSyntax invocation, TypeSyntax targetType)
    {
        if (invocation.Expression is not MemberAccessExpressionSyntax
            {
                Name: GenericNameSyntax
                {
                    TypeArgumentList.Arguments: { Count: 1 } arguments
                }
            })
        {
            return false;
        }

        var candidateName = arguments[0].ToString();
        var targetName = targetType.ToString();
        if (candidateName.StartsWith("global::", StringComparison.Ordinal))
        {
            candidateName = candidateName["global::".Length..];
        }
        if (targetName.StartsWith("global::", StringComparison.Ordinal))
        {
            targetName = targetName["global::".Length..];
        }

        return candidateName == targetName;
    }

    private static bool IsSameBuilder(ExpressionSyntax actualExpression, string expectedBuilderIdentifier)
    {
        if (actualExpression.ToString() == expectedBuilderIdentifier)
        {
            return true;
        }

        if (actualExpression is IdentifierNameSyntax &&
            expectedBuilderIdentifier is "builder" or "Builder")
        {
            return false;
        }

        return actualExpression.IsEquivalentTo(SyntaxFactory.ParseExpression(expectedBuilderIdentifier));
    }

    private static bool ExecutableStatementExists(IEnumerable<SyntaxNode> nodes, string block)
    {
        var statement = SyntaxFactory.ParseStatement(block.TrimEnd(' ', '\r', '\n', ';') + ";");
        return nodes.Any(node => SyntaxFactory.AreEquivalent(
            node is GlobalStatementSyntax global ? global.Statement : node, statement));
    }

    private static SyntaxNode InsertBefore(CodeSnippet codeChange, IEnumerable<SyntaxNode> children, SyntaxNode originalMethod)
    {
        var followingNode = GetFollowingNode(codeChange.InsertBefore, children);
        if (followingNode is null)
        {
            return originalMethod;
        }

        var leadingWhitespaceTrivia = followingNode.GetLeadingTrivia().LastOrDefault();
        if (leadingWhitespaceTrivia.IsKind(SyntaxKind.WhitespaceTrivia))
        {
            codeChange.LeadingTrivia.NumberOfSpaces += leadingWhitespaceTrivia.Span.Length;
        }

        var newNodes = GetNodeInsertionList(codeChange, originalMethod.Kind());
        if (newNodes is null)
        {
            return originalMethod;
        }

        return originalMethod.InsertNodesBefore(followingNode, newNodes);
    }


    private static SyntaxNode InsertAfter(CodeSnippet codeChange, IEnumerable<SyntaxNode> children, SyntaxNode originalMethod, SyntaxNode? aspireRegistration, string? dbContextNamespace)
    {
        var precedingNode = codeChange.InsertAfter?.Contains(".Services.AddDbContext", StringComparison.Ordinal) is true
            ? FindActualInsertionAnchor(codeChange.InsertAfter, children)
            : GetSpecifiedNode(codeChange.InsertAfter, children);
        var insertionBeforeNode = (SyntaxNode?)null;

        if (precedingNode is null && aspireRegistration is not null &&
            codeChange.InsertAfter?.Contains(".Services.AddDbContext", StringComparison.Ordinal) is true)
        {
            insertionBeforeNode = FindBuilderBuildStatement(originalMethod);
            if (insertionBeforeNode is null)
            {
                precedingNode = children.FirstOrDefault(node =>
                    node.IsEquivalentTo(aspireRegistration) ||
                    node.DescendantNodesAndSelf().Any(descendant => descendant.IsEquivalentTo(aspireRegistration)));
                if (precedingNode is not null && !precedingNode.IsEquivalentTo(aspireRegistration))
                {
                    precedingNode = precedingNode.DescendantNodesAndSelf()
                        .FirstOrDefault(descendant => descendant.IsEquivalentTo(aspireRegistration)) ?? precedingNode;
                }
            }
        }

        var anchor = insertionBeforeNode ?? precedingNode;
        if (anchor is null)
        {
            return originalMethod;
        }

        var leadingWhitespaceTrivia = anchor.GetLeadingTrivia().LastOrDefault();
        if (leadingWhitespaceTrivia.IsKind(SyntaxKind.WhitespaceTrivia))
        {
            codeChange.LeadingTrivia.NumberOfSpaces += leadingWhitespaceTrivia.Span.Length;
        }

        var insertionChange = QualifyDbContextType(codeChange, dbContextNamespace);
        var newNodes = GetNodeInsertionList(insertionChange, originalMethod.Kind());
        if (newNodes is null)
        {
            return originalMethod;
        }

        return insertionBeforeNode is not null
            ? originalMethod.InsertNodesBefore(insertionBeforeNode, newNodes)
            : originalMethod.InsertNodesAfter(precedingNode!, newNodes);
    }

    private static SyntaxNode? FindActualInsertionAnchor(string? insertAfter, IEnumerable<SyntaxNode> children)
    {
        if (string.IsNullOrEmpty(insertAfter))
        {
            return null;
        }

        var memberName = insertAfter.Split('.').LastOrDefault();
        if (memberName is null)
        {
            return null;
        }

        var invocation = children
            .SelectMany(node => node.DescendantNodesAndSelf())
            .OfType<InvocationExpressionSyntax>()
            .FirstOrDefault(node =>
                node.Expression is MemberAccessExpressionSyntax memberAccess &&
                ((memberAccess.Name is GenericNameSyntax generic &&
                  generic.Identifier.ValueText == memberName) ||
                 (memberAccess.Name is IdentifierNameSyntax identifier &&
                  identifier.Identifier.ValueText == memberName)));

        if (invocation is null)
        {
            return null;
        }

        return children.FirstOrDefault(node =>
            node.IsEquivalentTo(invocation) ||
            node.DescendantNodesAndSelf().Any(descendant => descendant.IsEquivalentTo(invocation)));
    }

    private static SyntaxNode? FindBuilderBuildStatement(SyntaxNode originalMethod)
    {
        var buildInvocation = originalMethod.DescendantNodesAndSelf()
            .OfType<InvocationExpressionSyntax>()
            .FirstOrDefault(invocation =>
                invocation.Expression is MemberAccessExpressionSyntax memberAccess &&
                memberAccess.Name.Identifier.ValueText == "Build");

        if (buildInvocation is null)
        {
            return null;
        }

        SyntaxNode? buildStatement = buildInvocation.AncestorsAndSelf()
            .OfType<GlobalStatementSyntax>()
            .FirstOrDefault();
        buildStatement ??= buildInvocation.AncestorsAndSelf()
            .OfType<StatementSyntax>()
            .FirstOrDefault();
        return buildStatement;
    }

    private static CodeSnippet QualifyDbContextType(CodeSnippet codeChange, string? dbContextNamespace)
    {
        if (string.IsNullOrEmpty(dbContextNamespace))
        {
            return codeChange;
        }

        var block = codeChange.Block;
        if (string.IsNullOrEmpty(block))
        {
            return codeChange;
        }

        var statement = SyntaxFactory.ParseStatement(block);
        var replacements = statement.DescendantNodesAndSelf()
            .OfType<GenericNameSyntax>()
            .Where(generic => generic.Identifier.ValueText is "AddEntityFrameworkStores" or "AddDbContext")
            .Select(generic => new
            {
                Generic = generic,
                Argument = generic.TypeArgumentList.Arguments.Count == 1
                    ? generic.TypeArgumentList.Arguments[0]
                    : null
            })
            .Where(item => item.Argument is IdentifierNameSyntax)
            .ToArray();

        if (replacements.Length == 0)
        {
            return codeChange;
        }

        foreach (var replacement in replacements)
        {
            if (replacement.Argument is IdentifierNameSyntax identifier)
            {
                var qualified = SyntaxFactory.ParseTypeName($"global::{dbContextNamespace}.{identifier.Identifier.ValueText}");
                statement = statement.ReplaceNode(identifier, qualified);
            }
        }

        return codeChange.WithBlock(statement.ToFullString());
    }

    private static SyntaxNode? GetFollowingNode(string[]? insertBefore, IEnumerable<SyntaxNode> descendantNodes)
    {
        if (insertBefore != null)
        {
            foreach (var specifier in insertBefore)
            {
                if (GetSpecifiedNode(specifier, descendantNodes) is SyntaxNode insertBeforeNode)
                {
                    return insertBeforeNode;
                }
            }
        }

        return null;
    }

    /// <summary>
    /// Creates a List of SyntaxNodes with the code change added, useful as an input for methods such as SyntaxNode.InsertNodesBefore that require a list
    /// Additionally, with this method we can use the same code for StatementSyntax and GlobalStatementSyntax nodes
    /// </summary>
    /// <param name="codeChange"></param>
    /// <param name="syntaxKind"></param>
    /// <returns></returns>
    private static List<SyntaxNode>? GetNodeInsertionList(CodeSnippet codeChange, SyntaxKind syntaxKind)
    {
        var statement = GetStatementWithTrivia(codeChange);
        if (statement is null)
        {
            return null;
        }

        return syntaxKind == SyntaxKind.CompilationUnit
           ? new List<SyntaxNode> { SyntaxFactory.GlobalStatement(statement) }
           : new List<SyntaxNode> { statement };
    }

    private static SyntaxNode GetBlockStatement(SyntaxNode node, CodeSnippet codeChange)
    {
        var syntaxKind = node.Kind();
        var statement = GetStatementWithTrivia(codeChange);
        if (syntaxKind == SyntaxKind.Block && node is BlockSyntax block)
        {
            block = codeChange.Prepend
                ? block.WithStatements(block.Statements.Insert(0, statement))
                : block.AddStatements(statement);

            return block;
        }
        if (syntaxKind == SyntaxKind.CompilationUnit && node is CompilationUnitSyntax compilationUnit)
        {
            var globalStatement = SyntaxFactory.GlobalStatement(statement);
            return codeChange.Prepend
                ? compilationUnit.WithMembers(compilationUnit.Members.Insert(0, globalStatement))
                : compilationUnit.AddMembers(globalStatement);
        }

        return node;
    }

    private static StatementSyntax GetStatementWithTrivia(CodeSnippet change)
    {
        var leadingTrivia = GetLeadingTrivia(change.LeadingTrivia);
        var trailingTrivia = GetTrailingTrivia(change.TrailingTrivia);

        return SyntaxFactory.ParseStatement(change.Block)
            .WithAdditionalAnnotations(Formatter.Annotation)
            .WithLeadingTrivia(leadingTrivia)
            .WithTrailingTrivia(trailingTrivia);
    }

    private static SyntaxTriviaList GetLeadingTrivia(Formatting codeFormatting)
    {
        var statementLeadingTrivia = SyntaxFactory.TriviaList();
        if (codeFormatting != null)
        {
            if (codeFormatting.Newline)
            {
                statementLeadingTrivia = statementLeadingTrivia.Add(SyntaxFactory.ElasticCarriageReturnLineFeed);
            }
            if (codeFormatting.NumberOfSpaces > 0)
            {
                statementLeadingTrivia = statementLeadingTrivia.Add(SyntaxFactory.Whitespace(new string(' ', codeFormatting.NumberOfSpaces)));
            }
        }

        return statementLeadingTrivia;
    }

    private static SyntaxTriviaList GetTrailingTrivia(Formatting codeFormatting)
    {
        var statementLeadingTrivia = SyntaxFactory.TriviaList();
        if (codeFormatting != null)
        {
            if (codeFormatting.Semicolon)
            {
                statementLeadingTrivia = statementLeadingTrivia.Add(SemiColonTrivia);
            }
            if (codeFormatting.Newline)
            {
                statementLeadingTrivia = statementLeadingTrivia.Add(SyntaxFactory.ElasticCarriageReturnLineFeed);
            }
        }

        return statementLeadingTrivia;
    }

    /// <summary>
    /// Searches through list of nodes and returns the first node that contains the specifierStatement
    /// Note: can be null
    /// </summary>
    /// <param name="specifierStatement"></param>
    /// <param name="descendantNodes"></param>
    /// <returns></returns>
    internal static SyntaxNode? GetSpecifiedNode(string? specifierStatement, IEnumerable<SyntaxNode> descendantNodes)
    {
        if (string.IsNullOrEmpty(specifierStatement))
        {
            return null;
        }

        var specifiedDescendant =
            descendantNodes?.FirstOrDefault(d => d != null && d.ToString().Contains(specifierStatement)) ??
            descendantNodes?.FirstOrDefault(d => d != null && d.ToString().Contains(ProjectModifierHelper.TrimStatement(specifierStatement)));

        return specifiedDescendant;
    }

    internal static BaseMethodDeclarationSyntax EditMethodReturnType(BaseMethodDeclarationSyntax originalMethod, Method methodChanges, IList<string> options)
    {
        if (methodChanges is null || methodChanges.EditType is null || !(originalMethod is MethodDeclarationSyntax modifiedMethod))
        {
            return originalMethod;
        }

        methodChanges.EditType = ProjectModifierHelper.FilterCodeBlocks(new CodeBlock[] { methodChanges.EditType }, options).FirstOrDefault();

        // After filtering, the method type might not need editing
        if (methodChanges.EditType is null || string.IsNullOrEmpty(methodChanges.EditType.Block))
        {
            return originalMethod;
        }

        var returnTypeString = modifiedMethod.ReturnType.ToFullString();
        if (modifiedMethod.Modifiers.Any(m => m.ToFullString().Contains("async")))
        {
            returnTypeString = $"async {returnTypeString}";
        }

        if (!ProjectModifierHelper.TrimStatement(returnTypeString).Equals(ProjectModifierHelper.TrimStatement(methodChanges.EditType.Block)))
        {
            var typeIdentifier = SyntaxFactory.IdentifierName(SyntaxFactory.Identifier(methodChanges.EditType.Block));
            modifiedMethod = modifiedMethod.WithReturnType(typeIdentifier.WithTrailingTrivia(SyntaxFactory.Whitespace(" ")));

            return modifiedMethod;
        }

        return originalMethod;
    }

    internal static BaseMethodDeclarationSyntax AddParameters(BaseMethodDeclarationSyntax methodNode, CodeBlock[] addParameters, IList<string> toolOptions)
    {
        var newMethod = methodNode;
        List<ParameterSyntax> newParameters = new List<ParameterSyntax>();
        foreach (var parameter in addParameters)
        {
            if (string.IsNullOrEmpty(parameter.Block))
            {
                continue;
            }

            var identifier = SyntaxFactory.Identifier(parameter.Block).WithLeadingTrivia(SyntaxFactory.Whitespace(" "));
            var parameterSyntax = SyntaxFactory.Parameter(identifier);
            if (!newMethod.ParameterList.Parameters.Any(p => p.ToFullString().Equals(parameter.Block)))
            {
                newParameters.Add(parameterSyntax);
            }
        }

        if (newParameters.Any())
        {
            newMethod = newMethod.AddParameterListParameters(newParameters.ToArray());
        }

        return newMethod;
    }

    private static SyntaxNode AddOrUpdateLambda(SyntaxNode originalMethod, CodeSnippet change)
    {
        var descendants = GetDescendantNodes(originalMethod);
        if (descendants is null)
        {
            return originalMethod;
        }

        var parent = GetSpecifiedNode(change.Parent, descendants);
        if (parent is null)
        {
            return originalMethod;
        }

        var children = GetDescendantNodes(parent);
        if (children is null)
        {
            return originalMethod;
        }

        var updatedParent = parent;
        // Check for existing lambda
        if (children.FirstOrDefault(
            d => d.IsKind(SyntaxKind.ParenthesizedLambdaExpression)
            || d.IsKind(SyntaxKind.SimpleLambdaExpression)) is LambdaExpressionSyntax existingLambda)
        {
            updatedParent = GetNodeWithUpdatedLambda(existingLambda, change, parent);
        }
        else // Add a new lambda
        {
            updatedParent = AddLambdaToParent(parent, children, change);
        }

        return originalMethod.ReplaceNode(parent, updatedParent);
    }

    /// <summary>
    /// Given an existing lamba expression, updates the parameters and block as necessary
    /// </summary>
    /// <param name="existingLambda"></param>
    /// <param name="change"></param>
    /// <param name="parent"></param>
    /// <returns>parent with updated lambda expression</returns>
    internal static SyntaxNode GetNodeWithUpdatedLambda(LambdaExpressionSyntax existingLambda, CodeSnippet change, SyntaxNode parent)
    {
        var lambdaWithUpdatedParameters = UpdateLambdaParameters(existingLambda, change);
        var lambdaWithUpdatedBlock = UpdateLambdaBlock(lambdaWithUpdatedParameters, change);

        return parent.ReplaceNode(existingLambda, lambdaWithUpdatedBlock);
    }

    private static LambdaExpressionSyntax UpdateLambdaParameters(LambdaExpressionSyntax existingLambda, CodeSnippet change)
    {
        var existingParameters = GetDescendantNodes(existingLambda)?.Where(n => n.IsKind(SyntaxKind.Parameter));
        if (existingParameters is null || string.IsNullOrEmpty(change.Parameter))
        {
            return existingLambda;
        }

        if (ProjectModifierHelper.StatementExists(existingParameters, change.Parameter))
        {
            return existingLambda;
        }

        var lambdaParam = SyntaxFactory.Parameter(SyntaxFactory.Identifier(change.Parameter));
        // Lambda might be ParenthesizedLambda or SimpleLambda
        if (existingLambda is ParenthesizedLambdaExpressionSyntax updatedLambda)
        {
            updatedLambda = updatedLambda.AddParameterListParameters(lambdaParam);
        }
        else // if SimpleLambda we are adding a parameter and making it a ParenthesizedLambda
        {
            updatedLambda = SyntaxFactory.ParenthesizedLambdaExpression(existingLambda).AddParameterListParameters(lambdaParam);
        }

        if (updatedLambda == null)
        {
            return existingLambda;
        }

        return updatedLambda;
    }

    private static LambdaExpressionSyntax UpdateLambdaBlock(LambdaExpressionSyntax existingLambda, CodeSnippet change)
    {
        if (ProjectModifierHelper.StatementExists(existingLambda.Body, change.Block))
        {
            return existingLambda;
        }

        var leadingWhitespaceTrivia = existingLambda.GetLeadingTrivia().LastOrDefault();
        if (leadingWhitespaceTrivia.IsKind(SyntaxKind.WhitespaceTrivia))
        {
            change.LeadingTrivia.NumberOfSpaces += leadingWhitespaceTrivia.Span.Length;
        }

        if (change.Replace)
        {
            return existingLambda.WithBody(GetStatementWithTrivia(change));
        }

        // Get new lambda block
        var updatedBlock = GetBlockStatement(existingLambda.Body, change);

        // Try to replace existing block with updated block
        if (existingLambda.WithBody(updatedBlock as CSharpSyntaxNode) is LambdaExpressionSyntax updatedLambda)
        {
            return updatedLambda;
        }

        return existingLambda;
    }

    internal static SyntaxNode AddLambdaToParent(SyntaxNode parent, IEnumerable<SyntaxNode> children, CodeSnippet change)
    {
        if (ProjectModifierHelper.StatementExists(children, change.Block) ||
            string.IsNullOrEmpty(change.Parameter) ||
            // Determine if there is an existing argument list to add the lambda
            !(children.FirstOrDefault(n => n.IsKind(SyntaxKind.ArgumentList)) is ArgumentListSyntax argList))
        {
            return parent;
        }

        // Create a lambda parameter
        var parameter = SyntaxFactory.Parameter(
            SyntaxFactory.Identifier(change.Parameter))
            .WithTrailingTrivia(SyntaxFactory.Space);

        var parentLeadingWhiteSpace = parent.GetLeadingTrivia().LastOrDefault();
        if (parentLeadingWhiteSpace.IsKind(SyntaxKind.WhitespaceTrivia))
        {
            change.LeadingTrivia.NumberOfSpaces += parentLeadingWhiteSpace.Span.Length;
        }

        // Ensure that block statement is valid
        if (!(GetBlockStatement(SyntaxFactory.Block(), change) is BlockSyntax block))
        {
            return parent;
        }

        // Update white space for non-top-level statements
        if (parentLeadingWhiteSpace.IsKind(SyntaxKind.WhitespaceTrivia))
        {
            block = block
                .WithOpenBraceToken(block.OpenBraceToken.WithLeadingTrivia(parentLeadingWhiteSpace))
                .WithCloseBraceToken(block.CloseBraceToken.WithLeadingTrivia(parentLeadingWhiteSpace));
        }

        // Create lambda expression with parameter and block (add leading newline to block for formatting)
        var newLambdaExpression = SyntaxFactory.SimpleLambdaExpression(
            parameter,
            block.WithLeadingTrivia(parentLeadingWhiteSpace));

        // Add lambda to parent block's argument list
        var argument = SyntaxFactory.Argument(newLambdaExpression);
        var updatedParent = parent.ReplaceNode(argList, argList.AddArguments(argument));

        return updatedParent;
    }

    // return modified parent node with code snippet added
    internal static SyntaxNode AddExpressionToParent(SyntaxNode originalMethod, CodeSnippet change)
    {
        // Determine the parent node onto which we are adding
        var descendantNodes = GetDescendantNodes(originalMethod);
        if (descendantNodes is null)
        {
            return originalMethod;
        }

        var parent = GetSpecifiedNode(change.Parent, descendantNodes);
        if (parent is null)
        {
            return originalMethod;
        }

        var children = GetDescendantNodes(parent);
        if (children is null)
        {
            return originalMethod;
        }

        if (ProjectModifierHelper.StatementExists(children, change.Block))
        {
            return originalMethod;
        }

        // Find parent's expression statement
        var exprNode = children.FirstOrDefault(n => n.IsKind(SyntaxKind.ExpressionStatement)) as ExpressionStatementSyntax;
        var invocationExpression = children.FirstOrDefault(n => n.IsKind(SyntaxKind.InvocationExpression)) as InvocationExpressionSyntax;
        if (exprNode is null && invocationExpression is null)
        {
            return originalMethod;
        }

        // Create new expression to update old expression
        var leadingTrivia = GetLeadingTrivia(change.LeadingTrivia);
        var identifier = SyntaxFactory.IdentifierName(change.Block);
        SyntaxNode? updatedParent = null;
        if (exprNode != null)
        {
            var newExpression = SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                exprNode.Expression.WithTrailingTrivia(leadingTrivia),
                identifier);

            var modifiedExprNode = exprNode.WithExpression(newExpression);
            if (modifiedExprNode is null)
            {
                return originalMethod;
            }

            // Replace existing expression with updated expression
            updatedParent = parent.ReplaceNode(exprNode, modifiedExprNode);
        }
        //add the scenario to check for an InvocationExpressionSyntax and update it if needed.
        else if (invocationExpression != null)
        {
            // Parse the method call string into an InvocationExpressionSyntax, helps extract the ArgumentList out.
            var identifierExpression = SyntaxFactory.ParseExpression(change.Block) as InvocationExpressionSyntax;
            //create a new MemberAccessExpression with the parsed method call and the identifier.
            var newExpression = SyntaxFactory.MemberAccessExpression(
                SyntaxKind.SimpleMemberAccessExpression,
                invocationExpression,
                identifierExpression?.Expression as IdentifierNameSyntax ?? identifier
            );

            InvocationExpressionSyntax? modifiedExprNode = null;
            if (identifierExpression != null)
            {
                // Combine the original invocation expression with the parsed method call's argument list
                modifiedExprNode = SyntaxFactory.InvocationExpression(
                    newExpression,
                    identifierExpression.ArgumentList
                );
            }
            else
            {
                modifiedExprNode = invocationExpression.WithExpression(newExpression);
            }

            // Ensure modifiedExprNode is not null
            if (modifiedExprNode is null)
            {
                return originalMethod;
            }

            // Replace existing expression with updated expression
            updatedParent = parent.ReplaceNode(invocationExpression, modifiedExprNode);
        }

        return updatedParent != null ? originalMethod.ReplaceNode(parent, updatedParent) : originalMethod;
    }

    internal static IEnumerable<SyntaxNode>? GetDescendantNodes(SyntaxNode root)
    {
        if (root is BlockSyntax block)
        {
            return block.Statements;
        }
        else if (root is CompilationUnitSyntax compilationUnit)
        {
            return compilationUnit.Members;
        }

        return root?.DescendantNodes();
    }

    // create UsingDirectiveSyntax[] using a string[] to add to the root of the class (root.Usings).
    internal static UsingDirectiveSyntax[] CreateUsings(string[]? usings)
    {
        var usingDirectiveList = new List<UsingDirectiveSyntax>();
        if (usings == null)
        {
            return usingDirectiveList.ToArray();
        }

        var nameLeadingTrivia = SyntaxFactory.TriviaList(SyntaxFactory.Space);
        var usingTrailingTrivia = SyntaxFactory.TriviaList(SyntaxFactory.CarriageReturnLineFeed);
        foreach (var usingDirectiveString in usings)
        {
            if (!string.IsNullOrEmpty(usingDirectiveString))
            {
                //leading space on the value of the using eg. (using' 'Microsoft.Yadada)
                var usingDirective = SyntaxFactory.UsingDirective(SyntaxFactory.IdentifierName(usingDirectiveString)
                    .WithLeadingTrivia(nameLeadingTrivia))
                    .WithAdditionalAnnotations(Formatter.Annotation)
                    .WithTrailingTrivia(usingTrailingTrivia);

                usingDirectiveList.Add(usingDirective);
            }
        }

        return usingDirectiveList.ToArray();
    }

    // create AttributeListSyntax using string[] to add on top of a ClassDeclrationSyntax
    internal static SyntaxList<AttributeListSyntax> CreateAttributeList(CodeBlock[] attributes, SyntaxList<AttributeListSyntax> attributeLists, SyntaxTriviaList leadingTrivia)
    {
        if (attributes == null)
        {
            return attributeLists;
        }

        foreach (var attribute in attributes)
        {
            var attributeList = new List<AttributeSyntax>();
            // filter by apps
            if (!string.IsNullOrEmpty(attribute.Block) && !ProjectModifierHelper.AttributeExists(attribute.Block, attributeLists))
            {
                attributeList.Add(SyntaxFactory.Attribute(SyntaxFactory.ParseName(attribute.Block)));
            }

            if (attributeList.Any())
            {
                var attributeListSyntax = SyntaxFactory.AttributeList(SyntaxFactory.SeparatedList(attributeList)).WithLeadingTrivia(leadingTrivia);
                if (!leadingTrivia.ToString().Contains("\n"))
                {
                    attributeListSyntax = attributeListSyntax.WithTrailingTrivia(SyntaxFactory.CarriageReturnLineFeed);
                }

                attributeLists = attributeLists.Insert(0, attributeListSyntax);
            }
        }

        return attributeLists;
    }

    //create MemberDeclarationSyntax[] to add at the top of ClassDeclarationSynax. Created from the property strings.
    internal MemberDeclarationSyntax[] CreateClassProperties(
        SyntaxList<MemberDeclarationSyntax> members,
        SyntaxTriviaList leadingTrivia,
        SyntaxTriviaList trailingTrivia)
    {
        var propertyDeclarationList = new List<MemberDeclarationSyntax>();
        if (_codeFile.ClassProperties != null && _codeFile.ClassProperties.Any())
        {
            foreach (var classProperty in _codeFile.ClassProperties)
            {
                if (!string.IsNullOrEmpty(classProperty.Block) && !PropertyExists(classProperty.Block, members))
                {
                    var additionalAnnotation = Formatter.Annotation;
                    var classPropertyDeclaration = SyntaxFactory.ParseMemberDeclaration(classProperty.Block)
                        ?.WithAdditionalAnnotations(additionalAnnotation)
                        ?.WithTrailingTrivia(trailingTrivia)
                        ?.WithLeadingTrivia(leadingTrivia);

                    if (classPropertyDeclaration != null)
                    {
                        propertyDeclarationList.Add(classPropertyDeclaration);
                    }
                }
            }
        }

        return propertyDeclarationList.ToArray();
    }

    internal static bool PropertyExists(string property, SyntaxList<MemberDeclarationSyntax> members)
    {
        if (string.IsNullOrEmpty(property))
        {
            return false;
        }
        var trimmedProperty = property.Trim(ProjectModifierHelper.CodeSnippetTrimChars);

        return members.Where(m => m.ToString().Trim(ProjectModifierHelper.CodeSnippetTrimChars).Equals(trimmedProperty)).Any();
    }

    private static SyntaxTrivia SemiColonTrivia => SyntaxFactory.Trivia(SyntaxFactory.SkippedTokensTrivia()
                .WithTokens(SyntaxFactory.TokenList(SyntaxFactory.Token(SyntaxKind.SemicolonToken))));
}
