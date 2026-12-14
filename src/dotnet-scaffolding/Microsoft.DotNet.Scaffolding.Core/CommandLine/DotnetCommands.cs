// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.Text.Json;
using Microsoft.DotNet.Scaffolding.Internal.CliHelpers;
using Microsoft.Extensions.Logging;
using NuGet.Versioning;

namespace Microsoft.DotNet.Scaffolding.Core.CommandLine;

/// <summary>
/// Provides static methods for executing dotnet CLI commands related to scaffolding.
/// </summary>
internal static class DotnetCommands
{
    /// <summary>
    /// Adds a NuGet package to a project using the dotnet CLI.
    /// </summary>
    /// <param name="packageName">The name of the package to add.</param>
    /// <param name="logger">The logger for output.</param>
    /// <param name="projectFile">The project file to add the package to (optional).</param>
    /// <param name="packageVersion">The version of the package to add (optional).</param>
    /// <param name="includePrerelease">Whether to include prerelease versions.</param>
    /// <returns>True if the package was added successfully; otherwise, false.</returns>
    public static bool AddPackage(string packageName, ILogger logger, string? projectFile = null, string? packageVersion = null, bool includePrerelease = false)
    {
        if (!string.IsNullOrEmpty(packageName))
        {
            var arguments = new List<string>();
            if (!string.IsNullOrEmpty(projectFile))
            {
                arguments.Add(projectFile);
            }

            arguments.AddRange(["package", packageName]);

            string packageDisplayName = packageName;

            if (!string.IsNullOrEmpty(packageVersion))
            {
                arguments.AddRange(["-v", packageVersion]);
                packageDisplayName = $"{packageName} (v{packageVersion})";
            }

            if (includePrerelease)
            {
                arguments.Add("--prerelease");
            }

            logger.LogInformation($"\nAdding package '{packageDisplayName}'...");
            var runner = DotnetCliRunner.CreateDotNet("add", arguments);

            // Set working directory to the project's directory so that NuGet.config
            // resolution uses the project's NuGet.config rather than inheriting feeds
            // from the current working directory (which may have preview/dev feeds).
            if (!string.IsNullOrEmpty(projectFile))
            {
                var projectDir = Path.GetDirectoryName(Path.GetFullPath(projectFile));
                if (!string.IsNullOrEmpty(projectDir))
                {
                    runner._psi.WorkingDirectory = projectDir;
                }
            }

            // Buffer the output here because we'll only display it in the failure scenario
            var exitCode = runner.ExecuteAndCaptureOutput(out var stdOut, out var stdErr);

            if (exitCode != 0)
            {
                if (!string.IsNullOrWhiteSpace(stdOut))
                {
                    logger.LogInformation($"\n{stdOut}");
                }
                if (!string.IsNullOrWhiteSpace(stdErr))
                {
                    logger.LogInformation($"\n{stdErr}");
                }

                logger.LogInformation("Failed.");
            }
            else
            {
                logger.LogInformation("Done");
            }

            return exitCode == 0;
        }

        return false;
    }

    /// <summary>
    /// Gets the version of a package resolved in a project's restore graph, including transitive dependencies.
    /// </summary>
    /// <param name="projectFile">The restored project file to inspect.</param>
    /// <param name="packageName">The ID of the package to find.</param>
    /// <param name="logger">The logger for output.</param>
    /// <returns>The lowest resolved version across the project's target frameworks, or <see langword="null"/> if it cannot be determined.</returns>
    public static NuGetVersion? GetResolvedPackageVersion(string projectFile, string packageName, ILogger logger)
    {
        var runner = DotnetCliRunner.CreateDotNet("package", ["list", "--project", projectFile, "--include-transitive", "--format", "json", "--no-restore"]);
        var projectDir = Path.GetDirectoryName(Path.GetFullPath(projectFile));
        if (!string.IsNullOrEmpty(projectDir))
        {
            runner._psi.WorkingDirectory = projectDir;
        }

        var exitCode = runner.ExecuteAndCaptureOutput(out var stdOut, out var stdErr);
        if (exitCode != 0 || string.IsNullOrWhiteSpace(stdOut))
        {
            logger.LogDebug("Unable to list packages for '{ProjectFile}': {Error}", projectFile, stdErr);
            return null;
        }

        return ParseResolvedPackageVersion(stdOut, packageName);
    }

    internal static NuGetVersion? ParseResolvedPackageVersion(string packageListJson, string packageName)
    {
        try
        {
            using JsonDocument document = JsonDocument.Parse(packageListJson);
            if (!document.RootElement.TryGetProperty("projects", out JsonElement projects) || projects.ValueKind != JsonValueKind.Array)
            {
                return null;
            }

            NuGetVersion? lowestVersion = null;
            foreach (JsonElement project in projects.EnumerateArray())
            {
                if (!project.TryGetProperty("frameworks", out JsonElement frameworks) || frameworks.ValueKind != JsonValueKind.Array)
                {
                    continue;
                }

                foreach (JsonElement framework in frameworks.EnumerateArray())
                {
                    foreach (string section in new[] { "topLevelPackages", "transitivePackages" })
                    {
                        if (!framework.TryGetProperty(section, out JsonElement packages) || packages.ValueKind != JsonValueKind.Array)
                        {
                            continue;
                        }

                        foreach (JsonElement package in packages.EnumerateArray())
                        {
                            if (package.TryGetProperty("id", out JsonElement id) &&
                                string.Equals(id.GetString(), packageName, StringComparison.OrdinalIgnoreCase) &&
                                package.TryGetProperty("resolvedVersion", out JsonElement resolvedVersion) &&
                                NuGetVersion.TryParse(resolvedVersion.GetString(), out NuGetVersion? version) &&
                                (lowestVersion is null || version < lowestVersion))
                            {
                                lowestVersion = version;
                            }
                        }
                    }
                }
            }

            return lowestVersion;
        }
        catch (JsonException)
        {
            return null;
        }
    }
}
