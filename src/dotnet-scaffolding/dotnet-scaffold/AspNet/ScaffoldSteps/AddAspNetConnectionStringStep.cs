// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Scaffolding.Internal.Telemetry;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Telemetry;
using Microsoft.Extensions.Logging;
using TelemetryConstants = Microsoft.DotNet.Tools.Scaffold.AspNet.Telemetry.TelemetryConstants;
namespace Microsoft.DotNet.Scaffolding.Core.Steps;

/// <summary>
/// Scaffold step for adding a connection string to the appsettings.json file of a project.
/// Updates or creates the ConnectionStrings section as needed.
/// </summary>
internal class AddAspNetConnectionStringStep : ScaffoldStep
{
    /// <summary>
    /// Gets or sets the base project path to search for appsettings.json.
    /// </summary>
    public required string BaseProjectPath { get; set; }
    /// <summary>
    /// Gets or sets the name of the connection string.
    /// </summary>
    public required string ConnectionStringName { get; set; }
    /// <summary>
    /// Gets or sets the connection string value.
    /// </summary>
    public required string ConnectionString { get; set; }
    /// <summary>
    /// Gets or sets the name of the DbContext class associated with the connection string.
    /// </summary>
    public string? DbContextName { get; set; }
    private readonly ILogger _logger;
    private readonly IFileSystem _fileSystem;
    private readonly ITelemetryService _telemetryService;
    /// <summary>
    /// Initializes a new instance of the <see cref="AddAspNetConnectionStringStep"/> class.
    /// </summary>
    public AddAspNetConnectionStringStep(
        ILogger<AddAspNetConnectionStringStep> logger,
        IFileSystem fileSystem,
        ITelemetryService telemetryService)
    {
        _logger = logger;
        _fileSystem = fileSystem;
        _telemetryService = telemetryService;
    }

    /// <inheritdoc />
    public override Task<bool> ExecuteAsync(ScaffolderContext context, CancellationToken cancellationToken = default)
    {
        var appSettingsFileSearch = _fileSystem.EnumerateFiles(BaseProjectPath, "appsettings.json", SearchOption.AllDirectories);
        var appSettingsFile = appSettingsFileSearch.FirstOrDefault();
        JsonNode? content;
        bool writeContent = false;
        string? originalContent = null;
        if (string.IsNullOrEmpty(appSettingsFile) || !_fileSystem.FileExists(appSettingsFile))
        {
            content = new JsonObject();
            writeContent = true;
        }
        else
        {
            try
            {
                originalContent = _fileSystem.ReadAllText(appSettingsFile);
                content = JsonNode.Parse(originalContent, documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to parse appsettings.json file at {appSettingsFile}: {ex.Message}");
                _telemetryService.TrackEvent(new AddAspNetConnectionStringTelemetryEvent(context.Scaffolder.DisplayName, TelemetryConstants.Failure, "Failed to parse appsettings.json"));
                return Task.FromResult(false);
            }
        }

        if (content is not JsonObject settings)
        {
            _logger.LogError("Failed to parse appsettings.json file at {File}: root JSON value must be an object.", appSettingsFile);
            _telemetryService.TrackEvent(new AddAspNetConnectionStringTelemetryEvent(context.Scaffolder.DisplayName, TelemetryConstants.Failure, "Failed to parse appsettings.json"));
            return Task.FromResult(false);
        }

        string dbContextName = string.IsNullOrEmpty(DbContextName) ? ConnectionStringName : DbContextName;
        if (HasExistingDbContextConnectionStringInStartup(dbContextName))
        {
            _logger.LogInformation($"Skipping adding connection string '{ConnectionStringName}' because project startup already configures '{dbContextName}' with a connection string.");
            _telemetryService.TrackEvent(new AddAspNetConnectionStringTelemetryEvent(context.Scaffolder.Name, TelemetryConstants.NoChange));
            return Task.FromResult(true);
        }

        string connectionStringNodeName = "ConnectionStrings";
        JsonObject? connectionStringObject = null;
        string? existingKey = null;
        foreach (var section in settings)
        {
            if (!string.Equals(section.Key, "ConnectionStrings", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (section.Value is not null and not JsonObject)
            {
                _logger.LogError("Failed to update '{File}': ConnectionStrings must be an object or null.", appSettingsFile);
                _telemetryService.TrackEvent(new AddAspNetConnectionStringTelemetryEvent(context.Scaffolder.DisplayName,
                    TelemetryConstants.Failure, "Invalid ConnectionStrings section"));
                return Task.FromResult(false);
            }

            if (section.Value is JsonObject candidate)
            {
                var entry = candidate.FirstOrDefault(pair =>
                    string.Equals(pair.Key, ConnectionStringName, StringComparison.OrdinalIgnoreCase));
                if (connectionStringObject is null || entry.Key is not null)
                {
                    connectionStringObject = candidate;
                    connectionStringNodeName = section.Key;
                    existingKey = entry.Key;
                }

                if (entry.Value is not null)
                {
                    break;
                }
            }
            else if (connectionStringObject is null)
            {
                connectionStringNodeName = section.Key;
            }
        }

        bool createSection = connectionStringObject is null;
        if (connectionStringObject is null)
        {
            writeContent = true;
            connectionStringObject = new JsonObject();
            settings[connectionStringNodeName] = connectionStringObject;
        }

        if ((existingKey is null || connectionStringObject[existingKey] is null) &&
            !string.IsNullOrEmpty(ConnectionString))
        {
            writeContent = true;
            connectionStringObject[existingKey ?? ConnectionStringName] = ConnectionString;
        }

        if (writeContent && !string.IsNullOrEmpty(appSettingsFile))
        {
            var options = new JsonSerializerOptions { WriteIndented = true };
            string updatedContent = originalContent is null ? content.ToJsonString(options)
                : createSection
                    ? SetJsonProperty(originalContent, null, connectionStringNodeName, connectionStringObject.ToJsonString(), connectionStringObject.ToJsonString(options))
                    : SetJsonProperty(originalContent, connectionStringNodeName, existingKey ?? ConnectionStringName, JsonSerializer.Serialize(ConnectionString));
            _fileSystem.WriteAllText(appSettingsFile, updatedContent);
            _logger.LogInformation($"Updated '{Path.GetFileName(appSettingsFile)}' with connection string '{ConnectionStringName}'");
            _telemetryService.TrackEvent(new AddAspNetConnectionStringTelemetryEvent(context.Scaffolder.Name, TelemetryConstants.Added));
        }
        else
        {
            _telemetryService.TrackEvent(new AddAspNetConnectionStringTelemetryEvent(context.Scaffolder.Name, TelemetryConstants.NoChange));
        }

        return Task.FromResult(true);
    }

    private static string SetJsonProperty(string json, string? sectionName, string propertyName, string serializedValue, string? indentedValue = null)
    {
        byte[] utf8 = Encoding.UTF8.GetBytes(json);
        var reader = new Utf8JsonReader(utf8,
            new JsonReaderOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        reader.Read();
        if (sectionName is not null)
        {
            while (reader.Read())
            {
                if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == 1 &&
                    string.Equals(reader.GetString(), sectionName, StringComparison.Ordinal))
                {
                    reader.Read();
                    break;
                }
            }
        }

        if (reader.TokenType != JsonTokenType.StartObject)
        {
            throw new JsonException("The configuration section must be a JSON object.");
        }

        int insertionIndex = Encoding.UTF8.GetCharCount(utf8.AsSpan(0, (int)reader.BytesConsumed));
        int objectDepth = reader.CurrentDepth;
        int? firstPropertyIndex = null;
        int lastValueEndByte = 0;
        while (reader.Read())
        {
            if (reader.TokenType == JsonTokenType.EndObject && reader.CurrentDepth == objectDepth)
            {
                int closingIndex = Encoding.UTF8.GetCharCount(utf8.AsSpan(0, (int)reader.TokenStartIndex));
                if (indentedValue is not null && firstPropertyIndex is int firstIndex)
                {
                    int lastValueEnd = Encoding.UTF8.GetCharCount(utf8.AsSpan(0, lastValueEndByte));
                    string separator = ", ";
                    if (json.AsSpan(insertionIndex, closingIndex - insertionIndex).Contains('\n'))
                    {
                        int lineStart = json.LastIndexOf('\n', firstIndex - 1) + 1;
                        string indent = new string(json[lineStart..firstIndex].TakeWhile(c => c is ' ' or '\t').ToArray());
                        string newline = json.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                        separator = "," + newline + indent;
                        serializedValue = indentedValue.ReplaceLineEndings(newline + indent);
                    }

                    // Insert before trailing trivia so any existing trailing comma remains valid.
                    return json.Insert(lastValueEnd, $"{separator}{JsonSerializer.Serialize(propertyName)}: {serializedValue}");
                }

                string property = $"{JsonSerializer.Serialize(propertyName)}: {serializedValue}";
                if (firstPropertyIndex is not null)
                {
                    property += ",";
                }

                if (json.AsSpan(insertionIndex, closingIndex - insertionIndex).Contains('\n'))
                {
                    int referenceIndex = firstPropertyIndex ?? closingIndex;
                    int lineStart = json.LastIndexOf('\n', referenceIndex - 1) + 1;
                    string indent = new string(json[lineStart..referenceIndex].TakeWhile(c => c is ' ' or '\t').ToArray());
                    if (firstPropertyIndex is null)
                    {
                        indent += "  ";
                    }

                    string newline = json.Contains("\r\n", StringComparison.Ordinal) ? "\r\n" : "\n";
                    property = newline + indent + property;
                }

                // Prepending avoids changing existing trailing commas and comments.
                return json.Insert(insertionIndex, property);
            }

            if (reader.TokenType == JsonTokenType.PropertyName && reader.CurrentDepth == objectDepth + 1)
            {
                firstPropertyIndex ??= Encoding.UTF8.GetCharCount(utf8.AsSpan(0, (int)reader.TokenStartIndex));
                bool matches = string.Equals(reader.GetString(), propertyName, StringComparison.Ordinal);
                reader.Read();
                int valueStartByte = (int)reader.TokenStartIndex;
                reader.Skip();
                lastValueEndByte = (int)reader.BytesConsumed;
                if (matches)
                {
                    int valueStart = Encoding.UTF8.GetCharCount(utf8.AsSpan(0, valueStartByte));
                    int valueEnd = Encoding.UTF8.GetCharCount(utf8.AsSpan(0, (int)reader.BytesConsumed));
                    return json[..valueStart] + serializedValue + json[valueEnd..];
                }
            }
        }

        throw new JsonException("The configuration section is incomplete.");
    }
    private bool HasExistingDbContextConnectionStringInStartup(string dbContextName)
    {
        if (string.IsNullOrEmpty(BaseProjectPath) || string.IsNullOrEmpty(dbContextName))
        {
            return false;
        }

        string[] startupFiles =
        [
            Path.Combine(BaseProjectPath, "Program.cs"),
            Path.Combine(BaseProjectPath, "Startup.cs")
        ];

        bool hasAnyRegistration = false;
        bool allRecognizedRegistrationsUseDifferentKey = true;
        bool hasUnrecognizedRegistration = false;

        foreach (string startupFile in startupFiles)
        {
            if (!_fileSystem.FileExists(startupFile))
            {
                continue;
            }

            string content = _fileSystem.ReadAllText(startupFile);
            SyntaxTree syntaxTree = CSharpSyntaxTree.ParseText(content);
            SyntaxNode root = syntaxTree.GetRoot();

            var invocations = root.DescendantNodes().OfType<InvocationExpressionSyntax>().ToList();
            var dbContextInvocations = invocations.Where(inv => IsAddDbContextInvocation(inv, dbContextName)).ToList();
            if (dbContextInvocations.Count == 0)
            {
                continue;
            }

            foreach (var dbContextInvocation in dbContextInvocations)
            {
                hasAnyRegistration = true;
                var connectionStringUsage = GetConnectionStringUsage(dbContextInvocation, ConnectionStringName);
                
                if (connectionStringUsage.HasScaffoldedKey)
                {
                    // This registration already uses the scaffolded key; no need to write.
                    allRecognizedRegistrationsUseDifferentKey = false;
                }
                else if (connectionStringUsage.HasUnrecognizedKey)
                {
                    // A key could not be fully recognized; we cannot determine whether it matches the scaffolded key.
                    // Be conservative: write the scaffolded key to avoid runtime failures.
                    hasUnrecognizedRegistration = true;
                }
                else if (connectionStringUsage.RecognizedKeys.Count > 0)
                {
                    // All recognized keys are different from the scaffolded key; this registration does not need it.
                    // Continue checking other registrations.
                }
                else
                {
                    // No connection string usage detected; this registration doesn't configure the key.
                    allRecognizedRegistrationsUseDifferentKey = false;
                }
            }
        }

        // Write the scaffolded key if:
        // 1. No registrations exist (allow normal operation to add one), OR
        // 2. At least one registration cannot be fully analyzed (conservative approach), OR
        // 3. At least one registration uses a different or no key
        if (!hasAnyRegistration || hasUnrecognizedRegistration || !allRecognizedRegistrationsUseDifferentKey)
        {
            return false;
        }

        // Skip write only if ALL registrations use a different, fully recognizable key
        return true;
    }

    private static bool IsAddDbContextInvocation(InvocationExpressionSyntax invocation, string dbContextName)
    {
        SimpleNameSyntax? invokedName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name,
            SimpleNameSyntax simpleName => simpleName,
            _ => null
        };

        if (invokedName is not GenericNameSyntax genericName)
        {
            return false;
        }

        string methodName = genericName.Identifier.ValueText;
        if (methodName is not ("AddDbContext" or "AddDbContextFactory" or "AddDbContextPool"))
        {
            return false;
        }

        return genericName.TypeArgumentList.Arguments.Any(arg =>
            string.Equals(GetTypeArgumentSimpleName(arg), dbContextName, StringComparison.OrdinalIgnoreCase));
    }

    private static (bool HasScaffoldedKey, bool HasUnrecognizedKey, HashSet<string> RecognizedKeys) GetConnectionStringUsage(
        InvocationExpressionSyntax dbContextInvocation,
        string connectionStringName)
    {
        var recognizedKeys = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        bool hasScaffoldedKey = false;
        bool hasUnrecognizedKey = false;

        var processedExpressions = new HashSet<SyntaxNode>();
        var pendingExpressions = new Queue<ExpressionSyntax>();
        var visitedLocals = new HashSet<VariableDeclaratorSyntax>();

        void InspectExpression(ExpressionSyntax expression)
        {
            if (expression is null || !processedExpressions.Add(expression))
            {
                return;
            }

            foreach (var invocation in expression.DescendantNodesAndSelf().OfType<InvocationExpressionSyntax>())
            {
                if (TryGetConnectionStringKey(invocation, out string? key, out bool isUnresolvedInvocation))
                {
                    recognizedKeys.Add(key!);
                    if (string.Equals(key, connectionStringName, StringComparison.OrdinalIgnoreCase))
                    {
                        hasScaffoldedKey = true;
                    }
                }
                else if (isUnresolvedInvocation || IsGetConnectionStringInvocation(invocation))
                {
                    hasUnrecognizedKey = true;
                }
            }

            foreach (var elementAccess in expression.DescendantNodesAndSelf().OfType<ElementAccessExpressionSyntax>())
            {
                if (TryGetConfigurationConnectionStringKey(elementAccess, out string? key, out bool isUnresolvedConfigurationIndexer))
                {
                    recognizedKeys.Add(key!);
                    if (string.Equals(key, connectionStringName, StringComparison.OrdinalIgnoreCase))
                    {
                        hasScaffoldedKey = true;
                    }
                }
                else if (isUnresolvedConfigurationIndexer)
                {
                    hasUnrecognizedKey = true;
                }
            }

            foreach (var identifier in expression.DescendantNodesAndSelf().OfType<IdentifierNameSyntax>())
            {
                TryQueueLocalVariable(identifier, visitedLocals, pendingExpressions, ref hasUnrecognizedKey);
            }
        }

        foreach (var expression in dbContextInvocation.ArgumentList.DescendantNodesAndSelf().OfType<ExpressionSyntax>())
        {
            InspectExpression(expression);
        }

        while (pendingExpressions.Count > 0)
        {
            InspectExpression(pendingExpressions.Dequeue());
        }

        return (hasScaffoldedKey, hasUnrecognizedKey, recognizedKeys);
    }

    private static void TryQueueLocalVariable(
        IdentifierNameSyntax identifier,
        HashSet<VariableDeclaratorSyntax> visitedLocals,
        Queue<ExpressionSyntax> pendingExpressions,
        ref bool hasUnrecognizedKey)
    {
        var declarator = FindLocalVariableDeclarator(identifier);
        if (declarator is null)
        {
            return;
        }

        // If the local is reassigned after its declaration, the captured value may differ
        // from the initializer, so we cannot safely determine its value.
        if (FindAssignmentsToLocal(identifier).Any())
        {
            hasUnrecognizedKey = true;
            return;
        }

        // Queue the initializer expression for analysis to resolve the actual value.
        if (declarator.Initializer is not null && visitedLocals.Add(declarator))
        {
            pendingExpressions.Enqueue(declarator.Initializer.Value);
        }
    }
    private static bool HasDifferentConnectionStringForDbContext(
            InvocationExpressionSyntax dbContextInvocation,
            string connectionStringName)
    {
        var usage = GetConnectionStringUsage(dbContextInvocation, connectionStringName);
        if (usage.HasScaffoldedKey)
        {
            return false;
        }

        if (usage.HasUnrecognizedKey)
        {
            return false;
        }

        return usage.RecognizedKeys.Count > 0;
    }

    private static bool IsGetConnectionStringInvocation(InvocationExpressionSyntax invocation)
    {
        SimpleNameSyntax? invokedName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name,
            SimpleNameSyntax simpleName => simpleName,
            _ => null
        };

        return invokedName is not null &&
            string.Equals(invokedName.Identifier.ValueText, "GetConnectionString", StringComparison.OrdinalIgnoreCase);
    }

    private static IEnumerable<AssignmentExpressionSyntax> FindAssignmentsToLocal(IdentifierNameSyntax identifier)
    {
        string name = identifier.Identifier.ValueText;
        SyntaxNode? current = identifier.Parent;

        while (current is not null)
        {
            if (current is BlockSyntax or CompilationUnitSyntax or SwitchSectionSyntax)
            {
                foreach (var assignment in current.DescendantNodes().OfType<AssignmentExpressionSyntax>())
                {
                    if (assignment.SpanStart < identifier.SpanStart &&
                        assignment.Left is IdentifierNameSyntax left &&
                        string.Equals(left.Identifier.ValueText, name, StringComparison.Ordinal))
                    {
                        yield return assignment;
                    }
                }
            }

            if (current is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or TypeDeclarationSyntax)
            {
                break;
            }

            current = current.Parent;
        }
    }

    private static VariableDeclaratorSyntax? FindLocalVariableDeclarator(IdentifierNameSyntax identifier)
    {
        string name = identifier.Identifier.ValueText;
        SyntaxNode? current = identifier.Parent;

        while (current is not null)
        {
            IEnumerable<VariableDeclaratorSyntax> declarators = current switch
            {
                BlockSyntax block => block.Statements
                    .OfType<LocalDeclarationStatementSyntax>()
                    .SelectMany(s => s.Declaration.Variables),
                CompilationUnitSyntax compilationUnit => compilationUnit.Members
                    .OfType<GlobalStatementSyntax>()
                    .Select(g => g.Statement)
                    .OfType<LocalDeclarationStatementSyntax>()
                    .SelectMany(s => s.Declaration.Variables),
                SwitchSectionSyntax switchSection => switchSection.Statements
                    .OfType<LocalDeclarationStatementSyntax>()
                    .SelectMany(s => s.Declaration.Variables),
                _ => []
            };

            var match = declarators
                .Where(d => d.SpanStart < identifier.SpanStart)
                .Where(d => string.Equals(d.Identifier.ValueText, name, StringComparison.Ordinal))
                .OrderByDescending(d => d.SpanStart)
                .FirstOrDefault();

            if (match is not null)
            {
                return match;
            }

            if (current is BaseMethodDeclarationSyntax or LocalFunctionStatementSyntax or TypeDeclarationSyntax)
            {
                break;
            }

            current = current.Parent;
        }

        return null;
    }
    private static string? GetTypeArgumentSimpleName(TypeSyntax typeSyntax) => typeSyntax switch
    {
        IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
        QualifiedNameSyntax qualified => qualified.Right.Identifier.ValueText,
        AliasQualifiedNameSyntax aliasQualified => aliasQualified.Name.Identifier.ValueText,
        _ => null
    };

    private static bool TryGetConnectionStringKey(InvocationExpressionSyntax invocation, out string? key, out bool isUnresolvedInvocation)
    {
        key = null;
        isUnresolvedInvocation = false;

        SimpleNameSyntax? invokedName = invocation.Expression switch
        {
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name,
            SimpleNameSyntax simpleName => simpleName,
            _ => null
        };

        if (invokedName is null || !string.Equals(invokedName.Identifier.ValueText, "GetConnectionString", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (invocation.ArgumentList.Arguments.Count == 0)
        {
            return false;
        }

        if (TryGetConnectionStringKeyFromExpression(invocation.ArgumentList.Arguments[0].Expression, out key, out isUnresolvedInvocation))
        {
            return true;
        }

        return false;
    }

    private static bool TryGetConnectionStringKeyFromExpression(ExpressionSyntax expression, out string? key, out bool isUnresolved)
    {
        key = null;
        isUnresolved = false;

        // String literal: GetConnectionString("MyKey")
        if (expression is LiteralExpressionSyntax literal &&
            literal.IsKind(SyntaxKind.StringLiteralExpression))
        {
            key = literal.Token.ValueText;
            return true;
        }

        // nameof() operator: GetConnectionString(nameof(ApplicationDbContext))
        if (expression is InvocationExpressionSyntax nameofInvocation &&
            IsNameofInvocation(nameofInvocation))
        {
            var argument = nameofInvocation.ArgumentList.Arguments.FirstOrDefault();
            if (argument is not null && argument.Expression is IdentifierNameSyntax identifier)
            {
                key = identifier.Identifier.ValueText;
                return true;
            }
        }

        // Configuration indexer: builder.Configuration["ConnectionStrings:MyKey"]
        // Also handles: GetConnectionString(builder.Configuration["ConnectionStrings:ActiveKey"])
        // where ActiveKey is indirection and must be marked unresolved
        if (expression is ElementAccessExpressionSyntax elementAccess)
        {
            return TryGetConfigurationConnectionStringKey(elementAccess, out key, out isUnresolved);
        }

        // Coalesce expression: GetConnectionString("Preferred") ?? Configuration["ConnectionStrings:ApplicationDbContext"]
        // Check both left and right sides
        if (expression is BinaryExpressionSyntax binExpr &&
            binExpr.Kind() == SyntaxKind.CoalesceExpression)
        {
            // Check left side (typically the primary GetConnectionString call)
            bool leftRecognized = TryGetConnectionStringKeyFromExpression(binExpr.Left, out string? leftKey, out bool leftUnresolved);
            
            // Check right side (fallback configuration access)
            bool rightRecognized = TryGetConnectionStringKeyFromExpression(binExpr.Right, out string? rightKey, out bool rightUnresolved);

            // If either side is recognized, use the scaffolded key (we need to be conservative here)
            if (leftRecognized)
            {
                key = leftKey;
                isUnresolved = leftUnresolved;
                return true;
            }

            if (rightRecognized)
            {
                key = rightKey;
                isUnresolved = rightUnresolved;
                return true;
            }

            // If either side is unresolved, mark as unresolved (conservative approach)
            if (leftUnresolved || rightUnresolved)
            {
                isUnresolved = true;
                return false;
            }
        }

        return false;
    }

    private static bool IsNameofInvocation(InvocationExpressionSyntax invocation)
    {
        SimpleNameSyntax? invokedName = invocation.Expression switch
        {
            IdentifierNameSyntax identifierName => identifierName,
            MemberAccessExpressionSyntax memberAccess => memberAccess.Name,
            _ => null
        };

        return invokedName is not null &&
               string.Equals(invokedName.Identifier.ValueText, "nameof", StringComparison.Ordinal);
    }

    private static bool TryGetConfigurationConnectionStringKey(
      ElementAccessExpressionSyntax elementAccess,
      out string? key,
      out bool isUnresolvedConfigurationIndexer)
    {
        key = null;
        isUnresolvedConfigurationIndexer = false;

        // Try to resolve the receiver expression to identify if it's a configuration object.
        // This handles: Configuration, builder.Configuration, and local aliases.
        string? configurationExpressionText = elementAccess.Expression switch
        {
            IdentifierNameSyntax identifier => identifier.Identifier.ValueText,
            MemberAccessExpressionSyntax memberAccess => memberAccess.ToString(),
            // If the receiver is an invocation (e.g., GetSection("ConnectionStrings")),
            // we cannot safely determine what it returns, so mark as unresolved.
            InvocationExpressionSyntax => null,
            _ => null
        };

        // Direct references to Configuration or builder.Configuration.
        if (!string.Equals(configurationExpressionText, "Configuration", StringComparison.OrdinalIgnoreCase) &&
            !string.Equals(configurationExpressionText, "builder.Configuration", StringComparison.OrdinalIgnoreCase))
        {
            // For unrecognized receivers (e.g., local aliases or invocation results), mark as unresolved to be conservative.
            if (configurationExpressionText is not null || elementAccess.Expression is InvocationExpressionSyntax)
            {
                isUnresolvedConfigurationIndexer = true;
            }
            return false;
        }

        if (elementAccess.ArgumentList.Arguments.Count == 0)
        {
            isUnresolvedConfigurationIndexer = true;
            return false;
        }

        var argumentExpression = elementAccess.ArgumentList.Arguments[0].Expression;
        if (argumentExpression is not LiteralExpressionSyntax literal ||
            !literal.IsKind(SyntaxKind.StringLiteralExpression))
        {
            isUnresolvedConfigurationIndexer = true;
            return false;
        }

        var argumentText = literal.Token.ValueText;
        if (argumentText.StartsWith("ConnectionStrings:", StringComparison.OrdinalIgnoreCase))
        {
            key = argumentText["ConnectionStrings:".Length..];
            return true;
        }

        return false;
    }
}
