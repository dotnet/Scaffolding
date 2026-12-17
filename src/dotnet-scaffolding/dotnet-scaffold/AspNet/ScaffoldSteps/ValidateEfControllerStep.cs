// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Core.Steps;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Scaffolding.Internal.Telemetry;
using Microsoft.DotNet.Scaffolding.Roslyn.Services;
using Microsoft.DotNet.Scaffolding.TextTemplating.DbContext;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Common;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Models;
using Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps.Settings;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Telemetry;
using Microsoft.Extensions.Logging;
using AspNetConstants = Microsoft.DotNet.Tools.Scaffold.AspNet.Common.Constants;
using Constants = Microsoft.DotNet.Scaffolding.Internal.Constants;
using INamespaceSymbol = Microsoft.CodeAnalysis.INamespaceSymbol;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;

/// <summary>
/// Scaffold step to validate EF Controller settings and initialize the EfControllerModel for scaffolding.
/// </summary>
internal class ValidateEfControllerStep : ScaffoldStep
{
    private readonly IFileSystem _fileSystem;
    private readonly ILogger _logger;
    private readonly ITelemetryService _telemetryService;

    /// <summary>
    /// Path to the project file.
    /// </summary>
    public string? Project { get; set; }
    /// <summary>
    /// Indicates if prerelease packages should be used.
    /// </summary>
    public bool Prerelease { get; set; }
    /// <summary>
    /// Database provider for the DbContext.
    /// </summary>
    public string? DatabaseProvider { get; set; }
    /// <summary>
    /// Name of the DbContext class.
    /// </summary>
    public string? DataContext { get; set; }
    /// <summary>
    /// Name of the model class for the controller.
    /// </summary>
    public string? Model { get; set; }
    /// <summary>
    /// Unqualified C# controller name without formatting characters, optionally followed by .cs. Directory paths are not supported.
    /// </summary>
    public string? ControllerName { get; set; }
    /// <summary>
    /// Type of the controller (API or MVC).
    /// </summary>
    public string? ControllerType { get; set; }

    /// <summary>
    /// Constructor for ValidateEfControllerStep.
    /// </summary>
    /// <param name="fileSystem">File system interface.</param>
    /// <param name="logger">Logger instance.</param>
    /// <param name="telemetryService">Telemetry service instance.</param>
    public ValidateEfControllerStep(
        IFileSystem fileSystem,
        ILogger<ValidateEfControllerStep> logger,
        ITelemetryService telemetryService)
    {
        _fileSystem = fileSystem;
        _logger = logger;
        _telemetryService = telemetryService;
    }

    /// <summary>
    /// Executes the step to validate EF Controller settings and initialize the EfControllerModel.
    /// </summary>
    /// <param name="context">Scaffolder context.</param>
    /// <param name="cancellationToken">Cancellation token.</param>
    /// <returns>Task indicating the completion of the operation.</returns>
    public override async Task<bool> ExecuteAsync(ScaffolderContext context, CancellationToken cancellationToken = default)
    {
        var efControllerSettings = ValidateEfControllerSettings(context.GetOptionResult<bool>(AspNetConstants.CliOptions.ViewsOption));
        var codeModifierProperties = new Dictionary<string, string>();
        if (efControllerSettings is null)
        {
            _telemetryService.TrackEvent(new ValidateScaffolderTelemetryEvent(nameof(ValidateEfControllerStep), context.Scaffolder.DisplayName, result: false));
            return false;
        }
        else
        {
            context.Properties.Add(nameof(EfControllerSettings), efControllerSettings);
        }

        //initialize CrudControllerModel
        _logger.LogInformation("Initializing scaffolding model...");
        var efControllerModel = await GetEfControllerModelAsync(context, efControllerSettings);
        if (efControllerModel is null)
        {
            _logger.LogError("An error occurred.");
            _telemetryService.TrackEvent(new ValidateScaffolderTelemetryEvent(nameof(ValidateEfControllerStep), context.Scaffolder.DisplayName, result: false));
            return false;
        }
        else
        {
            context.Properties.Add(nameof(EfControllerModel), efControllerModel);
        }

        //Install packages and add a DbContext (if needed)
        if (efControllerModel.DbContextInfo.EfScenario)
        {
            var dbContextProperties = AspNetDbContextHelper.GetDbContextProperties(efControllerSettings.Project, efControllerModel.DbContextInfo);
            if (dbContextProperties is not null)
            {
                context.Properties.Add(nameof(DbContextProperties), dbContextProperties);
            }

            var projectBasePath = Path.GetDirectoryName(efControllerSettings.Project);
            if (!string.IsNullOrEmpty(projectBasePath))
            {
                context.Properties.Add(Constants.StepConstants.BaseProjectPath, projectBasePath);
            }

            codeModifierProperties = AspNetDbContextHelper.GetDbContextCodeModifierProperties(efControllerModel.DbContextInfo);
        }

        context.Properties.Add(Constants.StepConstants.CodeModifierProperties, codeModifierProperties);
        _telemetryService.TrackEvent(new ValidateScaffolderTelemetryEvent(nameof(ValidateEfControllerStep), context.Scaffolder.DisplayName, result: true));
        return true;
    }

    /// <summary>
    /// Validates the EF Controller settings provided by the user.
    /// </summary>
    /// <param name="addViews">Whether controller-specific view folders will be generated.</param>
    /// <returns>Validated EF Controller settings.</returns>
    internal EfControllerSettings? ValidateEfControllerSettings(bool addViews)
    {
        if (string.IsNullOrEmpty(Project) || !_fileSystem.FileExists(Project))
        {
            _logger.LogError($"Missing/Invalid {AspNetConstants.CliOptions.ProjectCliOption} option.");
            return null;
        }

        if (string.IsNullOrEmpty(Model))
        {
            _logger.LogError($"Missing/Invalid {AspNetConstants.CliOptions.ModelCliOption} option.");
            return null;
        }

        if (string.IsNullOrEmpty(ControllerName))
        {
            _logger.LogError($"Missing/Invalid {AspNetConstants.CliOptions.ControllerNameOption} option.");
            return null;
        }
        string controllerName = ControllerName.EndsWith(AspNetConstants.CSharpExtension, StringComparison.OrdinalIgnoreCase)
            ? ControllerName[..^AspNetConstants.CSharpExtension.Length]
            : ControllerName;
        var controllerIdentifier = SyntaxFactory.ParseToken(controllerName);
        string identifierText = controllerName.StartsWith('@') ? controllerName[1..] : controllerName;
        if (controllerIdentifier.RawKind != (int)SyntaxKind.IdentifierToken ||
            controllerIdentifier.ContainsDiagnostics ||
            !string.Equals(controllerIdentifier.Text, controllerName, StringComparison.Ordinal) ||
            !string.Equals(controllerIdentifier.ValueText, identifierText, StringComparison.Ordinal) ||
            IsReservedFileName(controllerName))
        {
            _logger.LogError($"Invalid {AspNetConstants.CliOptions.ControllerNameOption} option. " +
                "Specify a non-reserved, unqualified C# identifier without formatting characters, optionally followed by '.cs'.");
            return null;
        }

        if (addViews)
        {
            string viewFolderName = ViewHelper.GetControllerFolderName(controllerName);
            if (string.IsNullOrEmpty(viewFolderName) || IsReservedFileName(viewFolderName))
            {
                _logger.LogError($"Invalid {AspNetConstants.CliOptions.ControllerNameOption} option. " +
                    "Specify a controller name with a nonempty, non-reserved view folder name when generating views.");
                return null;
            }
        }

        ControllerName = controllerName;

        if (string.IsNullOrEmpty(ControllerType))
        {
            _logger.LogError($"Missing/Invalid '{nameof(ControllerType)}' value.");
            return null;
        }
        else if (
            !string.IsNullOrEmpty(ControllerType) &&
            !ControllerType.Equals("API", StringComparison.OrdinalIgnoreCase) &&
            !ControllerType.Equals("MVC", StringComparison.OrdinalIgnoreCase))
        {
            //defaulting to API controller
            ControllerType = "API";
        }

        if (string.IsNullOrEmpty(DataContext))
        {
            _logger.LogError($"Missing/Invalid {AspNetConstants.CliOptions.DataContextOption} option.");
            return null;
        }
        else
        {
            if (!DataContext.Split('.').All(SyntaxFacts.IsValidIdentifier) || DataContext.Equals("DbContext", StringComparison.OrdinalIgnoreCase))
            {
                _logger.LogInformation($"Invalid {AspNetConstants.CliOptions.DataContextOption} option");
                _logger.LogInformation($"Using default '{AspNetConstants.NewDbContext}'");
                DataContext = AspNetConstants.NewDbContext;
            }

            if (string.IsNullOrEmpty(DatabaseProvider) || !PackageConstants.EfConstants.EfPackagesDict.ContainsKey(DatabaseProvider))
            {
                DatabaseProvider = PackageConstants.EfConstants.SqlServer;
            }
        }

        return new EfControllerSettings
        {
            Model = Model,
            ControllerName = ControllerName,
            Project = Project,
            ControllerType = ControllerType,
            DataContext = DataContext,
            DatabaseProvider = DatabaseProvider,
            Prerelease = Prerelease
        };
    }

    private static bool IsReservedFileName(string name)
    {
        string upperName = name.ToUpperInvariant();
        return upperName is "CON" or "PRN" or "AUX" or "NUL" ||
            (upperName.Length == 4 &&
             (upperName.StartsWith("COM", StringComparison.Ordinal) || upperName.StartsWith("LPT", StringComparison.Ordinal)) &&
             (upperName[3] is >= '1' and <= '9' or '\u00b9' or '\u00b2' or '\u00b3'));
    }

    /// <summary>
    /// Initializes and returns the EfControllerModel for scaffolding.
    /// </summary>
    /// <param name="settings">EF Controller settings.</param>
    /// <param name="context">Scaffolder context.</param>
    /// <returns>Initialized EfControllerModel.</returns>
    private async Task<EfControllerModel?> GetEfControllerModelAsync(ScaffolderContext context, EfControllerSettings settings)
    {
        ProjectInfo projectInfo = ClassAnalyzers.GetProjectInfo(settings.Project, _logger);
        context.SetSpecifiedTargetFramework(projectInfo.LowestSupportedTargetFramework);
        var projectDirectory = Path.GetDirectoryName(projectInfo.ProjectPath);
        if (projectInfo is null || projectInfo.CodeService is null || string.IsNullOrEmpty(projectDirectory))
        {
            return null;
        }

        //find and set --model class properties
        var allClasses = await projectInfo.CodeService.GetAllClassSymbolsAsync(includeReferencedProjects: true);
        var consumer = await ClassAnalyzers.GetConsumerCompilationAsync(projectInfo);
        if (consumer is null)
        {
            _logger.LogError("Unable to load the target project's compilation for EF controller validation.");
            return null;
        }
        if (!ClassAnalyzers.TryResolveClass(allClasses, settings.Model, consumer, _logger, out var modelSymbol))
        {
            return null;
        }
        var modelInfo = ClassAnalyzers.GetValidatedModelInfo(
            modelSymbol, settings.Model, _logger, consumer,
            validateAllProperties: context.GetOptionResult<bool>(AspNetConstants.CliOptions.ViewsOption) &&
                !settings.ControllerType.Equals("API", StringComparison.OrdinalIgnoreCase));
        if (modelInfo is null || modelSymbol is null)
        {
            return null;
        }

        //find DbContext info or create properties for a new one.
        var dbContextClassName = settings.DataContext;
        DbContextInfo dbContextInfo = new();
        string? pendingGlobalTypeName = null;

        if (!string.IsNullOrEmpty(dbContextClassName) && !string.IsNullOrEmpty(settings.DatabaseProvider))
        {
            if (!ClassAnalyzers.TryResolveClass(allClasses, dbContextClassName, consumer, _logger, out var dbContextClassSymbol))
            {
                return null;
            }
            if (dbContextClassSymbol is null && dbContextClassName.Contains('.'))
            {
                _logger.LogError($"Invalid {AspNetConstants.CliOptions.DataContextOption} '{dbContextClassName}'");
                return null;
            }
            if (dbContextClassSymbol is null &&
                !await ClassAnalyzers.CanCreateDbContextAsync(projectInfo.CodeService, settings.Project, dbContextClassName, _logger))
            {
                return null;
            }
            dbContextInfo = ClassAnalyzers.GetDbContextInfo(settings.Project, dbContextClassSymbol, dbContextClassName, settings.DatabaseProvider, modelInfo);
            if (dbContextClassSymbol is not null)
            {
                if (!ClassAnalyzers.ValidateControllerTypes(modelSymbol, dbContextClassSymbol, consumer, dbContextInfo, _logger))
                {
                    return null;
                }
                dbContextInfo.RegistrationTypeName = dbContextClassSymbol.ToDisplayString(Microsoft.CodeAnalysis.SymbolDisplayFormat.FullyQualifiedFormat);
            }
            dbContextInfo.EfScenario = true;
            if (dbContextClassSymbol is null && string.IsNullOrEmpty(dbContextInfo.DbContextNamespace))
            {
                pendingGlobalTypeName = SyntaxFactory.ParseToken(dbContextClassName).ValueText;
            }
        }

        var projectService = new MSBuildProjectService(settings.Project);
        if (!projectService.TryGetEvaluatedProperties(["RootNamespace"], out var properties, out var error))
        {
            _logger.LogError("Unable to determine the controller namespace for '{Project}': {Error}", settings.Project, error);
            return null;
        }

        string rootNamespace = properties["RootNamespace"];
        string originalNamespace = GetControllerNamespace(rootNamespace);
        var documents = await projectInfo.CodeService.GetAllDocumentsAsync();
        var compilation = documents.Count > 0 ? await documents[0].Project.GetCompilationAsync() : null;
        if (compilation is null)
        {
            _logger.LogError("Unable to check controller namespace conflicts for '{Project}'.", settings.Project);
            return null;
        }

        string controllerNamespace = GetNonConflictingControllerNamespace(originalNamespace, compilation.Assembly.GlobalNamespace, pendingGlobalTypeName);
        if (controllerNamespace != originalNamespace)
        {
            _logger.LogWarning("Controller namespace '{OriginalNamespace}' conflicts with an existing or generated type. Using '{ControllerNamespace}'.",
                originalNamespace, controllerNamespace);
        }

        EfControllerModel scaffoldingModel = new()
        {
            ControllerName = settings.ControllerName,
            ControllerNamespace = controllerNamespace,
            ControllerType = settings.ControllerType,
            ProjectInfo = projectInfo,
            ModelInfo = modelInfo,
            DbContextInfo = dbContextInfo,
            ControllerOutputPath = Path.Combine(projectDirectory, AspNetConstants.DotnetCommands.ControllerCommandOutput)
        };

        if (scaffoldingModel.ProjectInfo is not null && scaffoldingModel.ProjectInfo.CodeService is not null)
        {
            scaffoldingModel.ProjectInfo.CodeChangeOptions =
            [
                scaffoldingModel.DbContextInfo.EfScenario ? "EfScenario" : string.Empty
            ];
        }

        return scaffoldingModel;
    }

    internal static string GetNonConflictingControllerNamespace(
        string controllerNamespace, INamespaceSymbol globalNamespace, string? pendingGlobalTypeName = null)
    {
        var segments = controllerNamespace.Split('.');
        INamespaceSymbol? currentNamespace = globalNamespace;
        for (int i = 0; i < segments.Length && currentNamespace is not null; i++)
        {
            string name = SyntaxFactory.ParseToken(segments[i]).ValueText;
            while (currentNamespace.GetTypeMembers(name).Length > 0 || (i == 0 && name == pendingGlobalTypeName))
            {
                name = "_" + name;
                segments[i] = name;
            }

            currentNamespace = currentNamespace.GetNamespaceMembers().FirstOrDefault(symbol => symbol.Name == name);
        }

        return string.Join(".", segments);
    }

    internal static string GetControllerNamespace(string rootNamespace)
    {
        if (string.IsNullOrEmpty(rootNamespace))
        {
            return "Controllers";
        }

        var segments = rootNamespace.Split('.', StringSplitOptions.RemoveEmptyEntries);
        for (int i = 0; i < segments.Length; i++)
        {
            var token = SyntaxFactory.ParseToken(segments[i]);
            if (token.RawKind == (int)SyntaxKind.IdentifierToken && !token.ContainsDiagnostics && token.Text == segments[i])
            {
                continue;
            }

            var name = new System.Text.StringBuilder();
            foreach (char character in segments[i])
            {
                name.Append(SyntaxFacts.IsIdentifierPartCharacter(character) ? character : '_');
            }

            if (name.Length == 0 || !SyntaxFacts.IsIdentifierStartCharacter(name[0]))
            {
                name.Insert(0, '_');
            }

            string identifier = name.ToString();
            if (SyntaxFacts.GetKeywordKind(identifier) != SyntaxKind.None)
            {
                identifier = "@" + identifier;
            }

            segments[i] = identifier;
        }

        return $"{(segments.Length == 0 ? "_" : string.Join(".", segments))}.Controllers";
    }
}
