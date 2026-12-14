using Microsoft.DotNet.Scaffolding.Core.Helpers;
using Microsoft.DotNet.Scaffolding.Core.Model;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Scaffolding.Internal.Telemetry;
using Microsoft.DotNet.Tools.Scaffold.Helpers;
using Microsoft.DotNet.Tools.Scaffold.Services;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using Spectre.Console.Flow;

namespace Microsoft.DotNet.Tools.Scaffold.Interactive.Flow.Steps;

/// <summary>
/// Startup flow step that performs first-time initialization, telemetry setup, and argument parsing.
/// Initializes MSBuild, gathers environment variables, and prepares the context for further steps.
/// </summary>
internal class StartupFlowStep : IFlowStep
{
    private readonly IEnvironmentService _environmentService;
    private readonly IDotNetToolService _dotnetToolService;
    private readonly IFileSystem _fileSystem;
    private readonly ILogger _logger;
    private readonly IFirstTimeUseNoticeSentinel _firstTimeUseNoticeSentinel;
    private readonly bool _initializeMsbuild;
    private readonly Func<ConsoleKeyInfo> _readKey;

    /// <summary>
    /// Initializes a new instance of the <see cref="StartupFlowStep"/> class.
    /// </summary>
    public StartupFlowStep(
        IDotNetToolService dotnetToolService,
        IEnvironmentService environmentService,
        IFileSystem fileSystem,
        ILogger logger,
        IFirstTimeUseNoticeSentinel firstTimeUseNoticeSentinel,
        bool initializeMsbuild = true,
        Func<ConsoleKeyInfo>? readKey = null)
    {
        _dotnetToolService = dotnetToolService;
        _environmentService = environmentService;
        _fileSystem = fileSystem;
        _logger = logger;
        _firstTimeUseNoticeSentinel = firstTimeUseNoticeSentinel;
        _initializeMsbuild = initializeMsbuild;
        _readKey = readKey ?? (() => Console.ReadKey());
    }

    /// <inheritdoc/>
    public string Id => nameof(StartupFlowStep);
    /// <inheritdoc/>
    public string DisplayName => "Startup step";

    /// <inheritdoc/>
    public ValueTask ResetAsync(IFlowContext context, CancellationToken cancellationToken)
    {
        return new ValueTask();
    }

    /// <inheritdoc/>
    public ValueTask<FlowStepResult> RunAsync(IFlowContext context, CancellationToken cancellationToken)
    {
        return new ValueTask<FlowStepResult>(FlowStepResult.Success);
    }

    /// <inheritdoc/>
    public ValueTask<FlowStepResult> ValidateUserInputAsync(IFlowContext context, CancellationToken cancellationToken)
    {
        var envVars = InitializeFirstTimeTelemetry();
        AnsiConsole.Status()
            .WithSpinner()
            .Start("Initializing dotnet-scaffold", statusContext =>
            {
                statusContext.Refresh();
                SelectTelemetryEnvironmentVariables(context, envVars);
                // Parse args passed
                statusContext.Status = "Parsing args.";
                var remainingArgs = context.GetRemainingArgs();
                if (remainingArgs != null)
                {
                    var argDict = CliHelpers.ParseILookup(remainingArgs.Parsed);
                    if (argDict != null)
                    {
                        SelectCommandArgs(context, argDict);
                    }
                }

                // Detect project TFM to determine which scaffolders should be available
                statusContext.Status = "Detecting project framework.";
                TargetFramework? detectedTfm = DetectLowestTargetFramework();
                if (detectedTfm.HasValue)
                {
                    context.Set(new FlowProperty(
                        FlowContextProperties.DetectedTargetFramework,
                        detectedTfm.Value,
                        isVisible: false));
                }

                statusContext.Status = "Done\n";
            });

        return new ValueTask<FlowStepResult>(FlowStepResult.Success);
    }

    /// <summary>
    /// Initializes telemetry environment variables for first-time use.
    /// </summary>
    private IDictionary<string, string> InitializeFirstTimeTelemetry()
    {
        var telemetryEnvironmentVariables = new Dictionary<string, string>();
        if (_environmentService.GetEnvironmentVariableAsBool(TelemetryConstants.TELEMETRY_OPTOUT))
        {
            telemetryEnvironmentVariables.Add(TelemetryConstants.DOTNET_SCAFFOLD_TELEMETRY_STATE, TelemetryConstants.TELEMETRY_STATE_DISABLED);
        }
        else if (_firstTimeUseNoticeSentinel.SkipFirstTimeExperience || _firstTimeUseNoticeSentinel.Exists())
        {
            telemetryEnvironmentVariables.Add(TelemetryConstants.DOTNET_SCAFFOLD_TELEMETRY_STATE, TelemetryConstants.TELEMETRY_STATE_ENABLED);
        }
        else
        {
            AnsiConsole.Write(new Markup(_firstTimeUseNoticeSentinel.Title.ToHeader()));
            AnsiConsole.WriteLine();
            AnsiConsole.WriteLine();
            AnsiConsole.WriteLine(_firstTimeUseNoticeSentinel.DisclosureText);
            AnsiConsole.WriteLine();
            AnsiConsole.WriteLine("Press any key to continue...");
            _readKey();
            _firstTimeUseNoticeSentinel.CreateIfNotExists();
            telemetryEnvironmentVariables.Add(TelemetryConstants.DOTNET_SCAFFOLD_TELEMETRY_STATE, TelemetryConstants.TELEMETRY_STATE_DISABLED);
        }

        return telemetryEnvironmentVariables;
    }

    /// <summary>
    /// Sets command arguments in the flow context.
    /// </summary>
    private void SelectCommandArgs(IFlowContext context, IDictionary<string, List<string>> args)
    {
        if (args is not null)
        {
            context.Set(new FlowProperty(
                FlowContextProperties.CommandArgs,
                args,
                isVisible: false));
        }
    }

    /// <summary>
    /// Sets telemetry environment variables in the flow context.
    /// </summary>
    private void SelectTelemetryEnvironmentVariables(IFlowContext context, IDictionary<string, string> envVars)
    {
        if (envVars is not null)
        {
            context.Set(new FlowProperty(
                FlowContextProperties.TelemetryEnvironmentVariables,
                envVars,
                isVisible: false));
        }
    }

    /// <summary>
    /// Detects the lowest target framework from project(s) in the current directory.
    /// Returns the TargetFramework enum value, or null if not detected.
    /// </summary>
    private TargetFramework? DetectLowestTargetFramework()
    {
        try
        {
            var workingDirectory = _environmentService.CurrentDirectory;
            if (!_fileSystem.DirectoryExists(workingDirectory))
            {
                return null;
            }

            // Find .csproj files in current directory and subdirectories
            var projects = _fileSystem.EnumerateFiles(workingDirectory, "*.csproj", SearchOption.AllDirectories).ToList();
            if (projects.Count == 0)
            {
                return null;
            }

            // Find the lowest TFM across all projects
            TargetFramework? lowestTfm = null;

            foreach (var projectPath in projects)
            {
                TargetFramework? tfm = TargetFrameworkHelpers.GetTargetFrameworkForProject(projectPath);
                if (tfm.HasValue)
                {
                    if (!lowestTfm.HasValue || tfm.Value < lowestTfm.Value)
                    {
                        lowestTfm = tfm.Value;
                    }
                }
            }

            return lowestTfm;
        }
        catch
        {
            return null;
        }
    }
}
