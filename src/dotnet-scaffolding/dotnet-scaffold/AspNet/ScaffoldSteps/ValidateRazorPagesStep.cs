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
using Project = Microsoft.CodeAnalysis.Project;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;

/// <summary>
/// Scaffold step to validate Razor Pages settings and initialize the RazorPageModel for scaffolding.
/// </summary>
internal class ValidateRazorPagesStep : ScaffoldStep
{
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
    /// Name of the model class for the Razor Page.
    /// </summary>
    public string? Model { get; set; }
    /// <summary>
    /// Page type for Razor Pages scaffolding.
    /// </summary>
    public string? Page { get; set; }

    private readonly IFileSystem _fileSystem;
    private readonly ILogger _logger;
    private readonly ITelemetryService _telemetryService;

    /// <summary>
    /// Constructor for ValidateRazorPagesStep.
    /// </summary>
    /// <param name="fileSystem">The file system.</param>
    /// <param name="logger">The logger.</param>
    /// <param name="telemetryService">The telemetry service.</param>
    public ValidateRazorPagesStep(
        IFileSystem fileSystem,
        ILogger<ValidateRazorPagesStep> logger,
        ITelemetryService telemetryService)
    {
        _fileSystem = fileSystem;
        _logger = logger;
        _telemetryService = telemetryService;
    }

    /// <summary>
    /// Executes the step to validate Razor Pages settings and initialize the RazorPageModel.
    /// </summary>
    /// <param name="context">The scaffolder context.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that represents the asynchronous operation, with a boolean result indicating success or failure.</returns>
    public override async Task<bool> ExecuteAsync(ScaffolderContext context, CancellationToken cancellationToken = default)
    {
        var razorPagesSettings = ValidateRazorPagesSettings();
        var codeModifierProperties = new Dictionary<string, string>();
        if (razorPagesSettings is null)
        {
            _telemetryService.TrackEvent(new ValidateScaffolderTelemetryEvent(nameof(ValidateRazorPagesStep), context.Scaffolder.DisplayName, result: false));
            return false;
        }
        else
        {
            context.Properties.Add(nameof(CrudSettings), razorPagesSettings);
        }

        //initialize RazorPageModel
        _logger.LogInformation("Initializing scaffolding model...");
        var razorPageModel = await GetRazorPageModelAsync(context, razorPagesSettings, cancellationToken);
        if (razorPageModel is null)
        {
            _logger.LogError("An error occurred.");
            _telemetryService.TrackEvent(new ValidateScaffolderTelemetryEvent(nameof(ValidateRazorPagesStep), context.Scaffolder.DisplayName, result: false));
            return false;
        }
        else
        {
            context.Properties.Add(nameof(RazorPageModel), razorPageModel);
        }

        //Install packages and add a DbContext (if needed)
        if (razorPageModel.DbContextInfo.EfScenario && !razorPageModel.UsesReferencedDbContext)
        {
            var dbContextProperties = AspNetDbContextHelper.GetDbContextProperties(razorPagesSettings.Project, razorPageModel.DbContextInfo);
            if (dbContextProperties is not null)
            {
                context.Properties.Add(nameof(DbContextProperties), dbContextProperties);
            }

            var projectBasePath = Path.GetDirectoryName(razorPagesSettings.Project);
            if (!string.IsNullOrEmpty(projectBasePath))
            {
                context.Properties.Add(Constants.StepConstants.BaseProjectPath, projectBasePath);
            }

            codeModifierProperties = AspNetDbContextHelper.GetDbContextCodeModifierProperties(razorPageModel.DbContextInfo);
        }

        context.Properties.Add(Constants.StepConstants.CodeModifierProperties, codeModifierProperties);
        _telemetryService.TrackEvent(new ValidateScaffolderTelemetryEvent(nameof(ValidateRazorPagesStep), context.Scaffolder.DisplayName, result: true));
        return true;
    }

    /// <summary>
    /// Validates the Razor Pages settings provided by the user.
    /// </summary>
    /// <returns>A CrudSettings object with the validated settings, or null if validation fails.</returns>
    private CrudSettings? ValidateRazorPagesSettings()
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

        if (string.IsNullOrEmpty(Page))
        {
            _logger.LogError($"Missing/Invalid {AspNetConstants.CliOptions.PageTypeOption} option.");
            return null;
        }
        else if (!string.IsNullOrEmpty(Page) && !BlazorCrudHelper.CRUDPages.Contains(Page, StringComparer.OrdinalIgnoreCase))
        {
            //if an invalid page name, switch to just "CRUD" and scaffold all pages
            Page = BlazorCrudHelper.CrudPageType;
        }

        if (string.IsNullOrEmpty(DataContext))
        {
            _logger.LogError($"Missing/Invalid {AspNetConstants.CliOptions.DataContextOption} option.");
            return null;
        }
        else
        {
            if (!SyntaxFacts.IsValidIdentifier(DataContext) || DataContext.Equals("DbContext", StringComparison.OrdinalIgnoreCase))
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

        return new CrudSettings
        {
            Model = Model,
            Project = Project,
            Page = Page,
            DataContext = DataContext,
            DatabaseProvider = DatabaseProvider,
            Prerelease = Prerelease
        };
    }

    internal static Task<(ReferencedProjectLookupResult Model, ReferencedProjectLookupResult Context)> ResolveReferencedProjectsAsync(
        string projectPath, string? modelName, string? contextName, ILogger logger, CancellationToken cancellationToken = default,
        Func<CancellationToken, Task<Project>>? loadProject = null, string? targetFramework = null)
    {
        cancellationToken.ThrowIfCancellationRequested();
        projectPath = Path.GetFullPath(projectPath);
        if (!string.IsNullOrEmpty(contextName) && !HasProjectReferences(projectPath, targetFramework))
        {
            contextName = null;
        }

        return ReferencedProjectModelResolver.ResolveAsync(projectPath, modelName, contextName, logger, cancellationToken, loadProject, targetFramework);
    }

    private static bool HasProjectReferences(string projectPath, string? targetFramework)
    {
        using var collection = new Microsoft.Build.Evaluation.ProjectCollection();
        var properties = new Dictionary<string, string>();
        if (!string.IsNullOrEmpty(targetFramework))
        {
            properties["TargetFramework"] = targetFramework;
        }

        return collection.LoadProject(projectPath, properties, null).GetItems("ProjectReference").Count != 0;
    }

    internal Func<string, ILogger, Task<(ProjectInfo Info, IEnumerable<Microsoft.CodeAnalysis.ISymbol> Classes)>>? LoadLocalProject { get; set; }
    internal Func<CancellationToken, Task<Project>>? LoadReferencedProject { get; set; }

    // Called after local project initialization, keeping MSBuild types off the initializer's JIT path.
    private async Task<(ReferencedProjectLookupResult Model, ReferencedProjectLookupResult Context)?> ResolveAtBoundaryAsync(
        string projectPath, string? modelName, string? contextName, CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(modelName) && string.IsNullOrEmpty(contextName))
        {
            return await ReferencedProjectModelResolver.ResolveAsync(projectPath, null, null, _logger, cancellationToken);
        }

        try
        {
            var targetFramework = new Microsoft.DotNet.Scaffolding.Roslyn.Services.MSBuildProjectService(Path.GetFullPath(projectPath)).GetLowestTargetFramework();
            return await ResolveReferencedProjectsAsync(projectPath, modelName, contextName, _logger, cancellationToken, LoadReferencedProject, targetFramework);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or InvalidOperationException or Microsoft.Build.Exceptions.InvalidProjectFileException)
        {
            _logger.LogError(ex, "Referenced project lookup failed for {Project}", projectPath);
        }
        return null;
    }

    private async Task<(ProjectInfo Info, IEnumerable<Microsoft.CodeAnalysis.ISymbol> Classes)> LoadLocalProjectAsync(string projectPath)
    {
        var info = ClassAnalyzers.GetProjectInfo(projectPath, _logger);
        var classes = info.CodeService is null ? [] : await info.CodeService.GetAllClassSymbolsAsync();
        return (info, classes);
    }

    /// <summary>
    /// Initializes and returns the RazorPageModel for scaffolding.
    /// </summary>
    /// <param name="context">The scaffolder context.</param>
    /// <param name="settings">The validated CRUD settings.</param>
    /// <param name="cancellationToken">The cancellation token.</param>
    /// <returns>A task that represents the asynchronous operation, with the RazorPageModel as the result.</returns>
    private async Task<RazorPageModel?> GetRazorPageModelAsync(ScaffolderContext context, CrudSettings settings, CancellationToken cancellationToken)
    {
        var local = LoadLocalProject is null
            ? await LoadLocalProjectAsync(settings.Project)
            : await LoadLocalProject(settings.Project, _logger);
        var projectInfo = local.Info;
        context.SetSpecifiedTargetFramework(projectInfo.LowestSupportedTargetFramework);
        var projectDirectory = Path.GetDirectoryName(projectInfo.ProjectPath);
        if (projectInfo is null || projectInfo.CodeService is null || string.IsNullOrEmpty(projectDirectory))
        {
            return null;
        }

        //find and set --model class properties
        ModelInfo? modelInfo = null;
        var allClasses = local.Classes;
        var modelClassSymbol = allClasses.FirstOrDefault(x => x.Name.Equals(settings.Model, StringComparison.OrdinalIgnoreCase));
        var localContext = allClasses.FirstOrDefault(x => x.Name.Equals(settings.DataContext, StringComparison.OrdinalIgnoreCase));
        var lookup = await ResolveAtBoundaryAsync(settings.Project,
            modelClassSymbol is null ? settings.Model : null,
            localContext is null ? settings.DataContext : null, cancellationToken);
        if (lookup is null)
        {
            if (modelClassSymbol is null)
            {
                _logger.LogError($"Invalid {AspNetConstants.CliOptions.ModelCliOption} '{settings.Model}'");
            }

            return null;
        }

        var referenced = lookup.Value;
        if (referenced.Model.Status == ReferencedProjectLookupStatus.Ambiguous ||
            referenced.Context.Status == ReferencedProjectLookupStatus.Ambiguous)
        {
            return null;
        }

        modelClassSymbol ??= referenced.Model.Symbol;

        if (string.IsNullOrEmpty(settings.Model) || modelClassSymbol is null)
        {
            _logger.LogError($"Invalid {AspNetConstants.CliOptions.ModelCliOption} '{settings.Model}'") ;
            return null;
        }
        else
        {
            modelInfo = ClassAnalyzers.GetModelClassInfo(modelClassSymbol);
        }

        var validateModelInfoResult = ClassAnalyzers.ValidateModelForCrudScaffolders(modelInfo, _logger);
        if (!validateModelInfoResult)
        {
            _logger.LogError($"Invalid {AspNetConstants.CliOptions.ModelCliOption} '{settings.Model}'");
            return null;
        }

        //find DbContext info or create properties for a new one.
        var dbContextClassName = settings.DataContext;
        DbContextInfo dbContextInfo = new();

        if (!string.IsNullOrEmpty(dbContextClassName) && !string.IsNullOrEmpty(settings.DatabaseProvider))
        {
            if (referenced.Context.Status == ReferencedProjectLookupStatus.Found)
            {
                var symbol = referenced.Context.Symbol!;
                var setName = ReferencedProjectModelResolver.FindDbSetName(symbol, modelInfo.ModelFullName, referenced.Context.Compilation!);
                if (setName is null)
                {
                    _logger.LogError($"Referenced DbContext '{symbol.ToDisplayString()}' from project '{symbol.ContainingAssembly.Name}' has no DbSet for '{modelInfo.ModelFullName}' accessible as an instance property with an accessible getter. Add a DbSet<{modelInfo.ModelFullName}> as a public instance property with a public getter to that DbContext before scaffolding.");
                    return null;
                }

                dbContextInfo = new DbContextInfo
                {
                    DbContextClassName = symbol.Name,
                    DbContextNamespace = symbol.ContainingNamespace.IsGlobalNamespace ? string.Empty : symbol.ContainingNamespace.ToDisplayString(),
                    DatabaseProvider = settings.DatabaseProvider,
                    EntitySetVariableName = setName,
                    EfScenario = true
                };
                _logger.LogInformation($"Using existing DbContext '{symbol.ToDisplayString()}' from project '{symbol.ContainingAssembly.Name}'. Make sure it is registered in the web app's services.");
            }
            else
            {
                dbContextInfo = ClassAnalyzers.GetDbContextInfo(settings.Project, localContext, dbContextClassName, settings.DatabaseProvider, modelInfo);
                dbContextInfo.EfScenario = true;
            }
        }

        string razorPageNamespace = string.Empty;
        var projectName = Path.GetFileNameWithoutExtension(settings.Project);
        if (!string.IsNullOrEmpty(projectName))
        {
            razorPageNamespace = $"{projectName}.Pages.{modelInfo.ModelTypeName}Pages";
        }

        RazorPageModel scaffoldingModel = new()
        {
            ProjectInfo = projectInfo,
            ModelInfo = modelInfo,
            ModelTypeFullName = modelClassSymbol.ToDisplayString(Microsoft.CodeAnalysis.SymbolDisplayFormat.FullyQualifiedFormat),
            DbContextInfo = dbContextInfo,
            UsesReferencedDbContext = referenced.Context.Status == ReferencedProjectLookupStatus.Found,
            PageType = settings.Page,
            RazorPageNamespace = razorPageNamespace
        };

        if (scaffoldingModel.ProjectInfo is not null && scaffoldingModel.ProjectInfo.CodeService is not null)
        {
            scaffoldingModel.ProjectInfo.CodeChangeOptions =
            [
                scaffoldingModel.DbContextInfo.EfScenario && !scaffoldingModel.UsesReferencedDbContext ? "EfScenario" : string.Empty
            ];
        }

        return scaffoldingModel;
    }
}
