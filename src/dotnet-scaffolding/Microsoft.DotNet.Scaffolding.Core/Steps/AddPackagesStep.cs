// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.DotNet.Scaffolding.Core.CommandLine;
using Microsoft.DotNet.Scaffolding.Core.Model;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.Extensions.Logging;
using NuGet.Versioning;

namespace Microsoft.DotNet.Scaffolding.Core.Steps;

/// <summary>
/// A scaffold step that adds NuGet packages to a project.
/// </summary>
internal class AddPackagesStep : ScaffoldStep
{
    /// <summary>
    /// Gets or sets the list of package names to add.
    /// </summary>
    public required IReadOnlyList<Package> Packages { get; set; }

    /// <summary>
    /// Gets or sets the path to the project file.
    /// </summary>
    public required string ProjectPath { get; set; }

    /// <summary>
    /// Gets or sets a value indicating whether to include prerelease versions of packages.
    /// </summary>
    public bool Prerelease { get; set; } = false;

    private readonly ILogger _logger;
    private readonly NuGetVersionService _nugetVersionHelper;

    /// <summary>
    /// Initializes a new instance of the <see cref="AddPackagesStep"/> class.
    /// </summary>
    /// <param name="logger">The logger to use for output.</param>
    /// <param name="nugetVersionHelper">The NuGet version helper for package version resolution.</param>
    public AddPackagesStep(ILogger<AddPackagesStep> logger, NuGetVersionService nugetVersionHelper)
    {
        _logger = logger;
        _nugetVersionHelper = nugetVersionHelper;
    }

    /// <summary>
    /// Executes the step to add the specified packages to the project.
    /// </summary>
    /// <param name="context">The scaffolder context for the current operation.</param>
    /// <param name="cancellationToken">A cancellation token for the operation.</param>
    /// <returns>True if the packages were added successfully; otherwise, false.</returns>
    public override async Task<bool> ExecuteAsync(ScaffolderContext context, CancellationToken cancellationToken = default)
    {
        // Try to get the target framework from the context
        TargetFramework? targetFramework = context.GetSpecifiedTargetFramework();

        foreach (Package package in Packages)
        {
            string? packageVersion = null;
            Package resolvedPackage = package;
            if (package.IsVersionRequired && package.PackageVersion is null && !string.IsNullOrEmpty(package.MajorVersionAnchorPackage))
            {
                packageVersion = await ResolveAnchoredVersionAsync(package, package.MajorVersionAnchorPackage);
            }

            if (packageVersion is null && package.IsVersionRequired && !Prerelease)
            {
                resolvedPackage = await package.WithResolvedVersionAsync(targetFramework, _nugetVersionHelper, ProjectPath, _logger);
                packageVersion = resolvedPackage.PackageVersion;

                // Stabilization: if a concrete compatible version could not be resolved (for example a
                // transient NuGet metadata query failure), fall back to a floating version constrained to
                // the target framework's major version. Without this, 'dotnet add package' would be invoked
                // with no version and install the absolute latest package, which is frequently incompatible
                // with the project's target framework (e.g. installing a net10.0-only package into a net9.0
                // project) and produced flaky NU1202 failures in CI. The trailing '-*' keeps the fallback
                // prerelease-aware so preview target frameworks are still satisfied.
                if (string.IsNullOrEmpty(packageVersion) &&
                    !resolvedPackage.UseLatestVersion &&
                    targetFramework.TryGetMajorVersion(out int majorVersion))
                {
                    packageVersion = $"{majorVersion}.*-*";
                    _logger.LogInformation(
                        "Could not resolve a specific version of '{PackageName}' for the target framework; falling back to floating version '{PackageVersion}' to keep the package compatible.",
                        resolvedPackage.Name,
                        packageVersion);
                }
            }

            // Add the package to the project
            // An explicit version cannot be combined with --prerelease.
            if (!DotnetCommands.AddPackage(
                packageName: resolvedPackage.Name,
                logger: _logger,
                projectFile: ProjectPath,
                packageVersion: packageVersion,
                includePrerelease: Prerelease && string.IsNullOrEmpty(packageVersion)))
            {
                _logger.LogError("Failed to add package '{PackageName}' to '{ProjectPath}'.", resolvedPackage.Name, ProjectPath);
                return false;
            }
        }

        return true;
    }

    /// <summary>
    /// Resolves the latest version of <paramref name="package"/> that shares the major version of the anchor
    /// package as resolved in the project, so companion packages stay within the anchor's dependency constraints.
    /// </summary>
    private async Task<string?> ResolveAnchoredVersionAsync(Package package, string anchorPackage)
    {
        NuGetVersion? anchorVersion = DotnetCommands.GetResolvedPackageVersion(ProjectPath, anchorPackage, _logger);
        if (anchorVersion is null)
        {
            _logger.LogDebug("Could not determine the resolved version of '{AnchorPackage}'; using default version resolution for '{PackageName}'.", anchorPackage, package.Name);
            return null;
        }

        NuGetVersion? version = await _nugetVersionHelper.GetLatestVersionForMajorAsync(
            package.Name,
            anchorVersion.Major,
            includePrerelease: anchorVersion.IsPrerelease,
            Path.GetDirectoryName(ProjectPath));
        if (version is null)
        {
            _logger.LogDebug("No version of '{PackageName}' matches major version {MajorVersion} of '{AnchorPackage}'; using default version resolution.", package.Name, anchorVersion.Major, anchorPackage);
        }

        return version?.ToNormalizedString();
    }
}
