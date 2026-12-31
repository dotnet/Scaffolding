// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.DotNet.Scaffolding.Core.Model;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Core.Steps;
using Microsoft.DotNet.Scaffolding.Internal.CliHelpers;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Models;
using Microsoft.Extensions.Logging;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;

internal sealed class CreateIdentityMigrationStep(ILogger<CreateIdentityMigrationStep> logger) : ScaffoldStep
{
    public override Task<bool> ExecuteAsync(ScaffolderContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!context.Properties.TryGetValue(nameof(IdentityModel), out var modelValue) ||
            modelValue is not IdentityModel model ||
            model.ProjectInfo.ProjectPath is not { Length: > 0 } projectPath ||
            model.DbContextInfo.DbContextClassName is not { Length: > 0 } contextName ||
            !model.ProjectInfo.LowestSupportedTargetFramework.TryGetMajorVersion(out var majorVersion))
        {
            logger.LogError("Unable to create the initial Identity migration: project, DbContext, or target framework information is missing.");
            return Task.FromResult(false);
        }

        var framework = FormattableString.Invariant($"net{majorVersion}.0");
        var outputDirectory = Path.Combine("Data", "Migrations");
        var runner = DotnetCliRunner.CreateDotNet("ef", [
            "migrations", "add", "CreateIdentitySchema",
            "--context", contextName,
            "--project", projectPath,
            "--startup-project", projectPath,
            "--framework", framework,
            "--output-dir", outputDirectory
        ]);
        runner._psi.WorkingDirectory = model.BaseOutputPath;

        logger.LogInformation("Creating the initial Identity migration for '{ContextName}'...", contextName);
        var exitCode = runner.ExecuteAndCaptureOutput(out var output, out var error);
        if (exitCode != 0)
        {
            logger.LogError(
                "EF Core could not create the initial Identity migration for '{ContextName}' (exit code {ExitCode}). After fixing the error, run 'dotnet ef migrations add CreateIdentitySchema --context {ContextName} --project \"{ProjectPath}\" --startup-project \"{ProjectPath}\" --framework {Framework} --output-dir \"{OutputDirectory}\"' from the project directory.\n{Output}\n{Error}",
                contextName, exitCode, contextName, projectPath, projectPath, framework, outputDirectory, output, error);
            return Task.FromResult(false);
        }

        if (!string.IsNullOrWhiteSpace(output))
        {
            logger.LogInformation("{Output}", output.TrimEnd());
        }

        if (!string.IsNullOrWhiteSpace(error))
        {
            logger.LogWarning("{Error}", error.TrimEnd());
        }

        return Task.FromResult(true);
    }
}
