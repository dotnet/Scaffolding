// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.CommandLine;
using Microsoft.DotNet.Scaffolding.CodeModification;
using Microsoft.DotNet.Scaffolding.Core.Builder;
using Microsoft.DotNet.Scaffolding.Core.Hosting;
using Microsoft.DotNet.Scaffolding.Core.Steps;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Scaffolding.Roslyn.Services;
using Microsoft.DotNet.Scaffolding.TextTemplating;
using Microsoft.DotNet.Tools.Scaffold.Aspire;
using Microsoft.DotNet.Tools.Scaffold.AspNet;
using Microsoft.DotNet.Tools.Scaffold.Command;
using Microsoft.DotNet.Tools.Scaffold.Interactive.AppBuilder;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Spectre.Console;

// The tool doesn't ship MSBuild or NuGet.Frameworks; register the SDK's copies before anything loads them.
try
{
    new MsBuildInitializer(NullLogger.Instance).Initialize();
}
catch (InvalidOperationException)
{
    // No usable SDK was found. Commands that need MSBuild retry registration and report the error themselves.
}

// Handle --full-help option before building the runner
// This allows users to invoke: dotnet scaffold --full-help
if (args.Contains("--full-help", StringComparer.OrdinalIgnoreCase))
{
    // Convert --full-help to the full-help subcommand
    args = ["full-help"];
}

IScaffoldRunnerBuilder builder = Host.CreateScaffoldBuilder();

ConfigureServices(builder.Services);
ConfigureSharedSteps(builder.Services);

AspireCommandService aspireCommandService = new(builder);
aspireCommandService.AddScaffolderCommands();
ConfigureCommandSteps(builder.Services, aspireCommandService);

AspNetCommandService aspNetCommandService = new(builder);
aspNetCommandService.AddScaffolderCommands();
ConfigureCommandSteps(builder.Services, aspNetCommandService);

IScaffoldRunner runner = builder.Build();

// add handler for routing the interactive tool through the Spectre.Console experience, all others
// are routed through System.CommandLine experience
builder.AddHandler(async (parseResult, cancellationToken) =>
{
    ScaffoldCommandAppBuilder appBuilder = new(runner, [.. parseResult.Tokens.Select(t => t.Value)]);
    ScaffoldCommandApp app = appBuilder.Build();
    return await app.RunAsync();
});

var telemetryWrapper = builder.ServiceProvider?.GetRequiredService<IFirstPartyToolTelemetryWrapper>();
telemetryWrapper?.ConfigureFirstTimeTelemetry();
int exitCode = await runner.RunAsync(args);
telemetryWrapper?.Flush();
return exitCode;

static void ConfigureServices(IServiceCollection services)
{
    services.AddSingleton<IFileSystem, FileSystem>();
    services.AddSingleton<IEnvironmentService, EnvironmentService>();
    //TODO figure out the telemetry story here
    services.AddTelemetry("dotnetScaffoldAspire");
    services.AddTelemetry("dotnetScaffoldAspnet");
    services.AddSingleton<IFirstPartyToolTelemetryWrapper, FirstPartyToolTelemetryWrapper>();
}

static void ConfigureSharedSteps(IServiceCollection services)
{
    services.AddTransient<CodeModificationStep>();
    services.AddTransient<AddPackagesStep>();
    services.AddTransient<TextTemplatingStep>();
    services.AddTransient<ValidateCodeModificationRecipesStep>();
}

static void ConfigureCommandSteps(IServiceCollection services, ICommandService commandService)
{
    Type[] stepTypes = commandService.GetScaffoldSteps();
    if (stepTypes is not null)
    {
        foreach (Type stepType in stepTypes)
        {
            services.AddTransient(stepType);
        }
    }
}
