// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Core.Steps;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Models;
using Microsoft.Extensions.Logging;
using IdentityLayoutHelper = Microsoft.DotNet.Scaffolding.Shared.IdentityLayoutHelper;
using IFileSystem = Microsoft.DotNet.Scaffolding.Internal.Services.IFileSystem;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;

/// <summary>
/// Validates or adds Identity links to the MVC or Razor Pages navigation.
/// </summary>
internal class IdentityNavigationStep : ScaffoldStep
{
    private readonly IFileSystem _fileSystem;
    private readonly ILogger _logger;

    public bool ValidateOnly { get; set; }

    public IdentityNavigationStep(IFileSystem fileSystem, ILogger<IdentityNavigationStep> logger)
    {
        _fileSystem = fileSystem;
        _logger = logger;
    }

    public override Task<bool> ExecuteAsync(ScaffolderContext context, CancellationToken cancellationToken = default)
    {
        if (!context.Properties.TryGetValue(nameof(IdentityModel), out var modelObject) ||
            modelObject is not IdentityModel model || string.IsNullOrEmpty(model.BaseOutputPath))
        {
            _logger.LogError("Missing Identity model or project directory for navigation.");
            return Task.FromResult(false);
        }

        string sharedDirectory = Path.Combine(model.BaseOutputPath, model.IsRazorPages ? "Pages" : "Views", "Shared");
        string layoutPath = Path.Combine(sharedDirectory, "_Layout.cshtml");
        if (!_fileSystem.FileExists(layoutPath))
        {
            _logger.LogWarning("Layout '{LayoutPath}' was not found. Skipping Identity navigation integration.", layoutPath);
            return Task.FromResult(true);
        }

        string layout = _fileSystem.ReadAllText(layoutPath);
        if (!IdentityLayoutHelper.TryAddLoginPartial(layout, out string updatedLayout))
        {
            _logger.LogError("Unable to automatically update layout '{LayoutPath}'. Add <partial name=\"_LoginPartial\" /> inside its navigation bar before retrying.", layoutPath);
            return Task.FromResult(false);
        }

        bool updateLayout = !string.Equals(layout, updatedLayout, StringComparison.Ordinal);
        if (updateLayout && !model.Overwrite)
        {
            _logger.LogError("Layout '{LayoutPath}' requires Identity navigation links. Use --overwrite to update it, or add <partial name=\"_LoginPartial\" /> inside its navigation bar before retrying.", layoutPath);
            return Task.FromResult(false);
        }

        if (ValidateOnly)
        {
            return Task.FromResult(true);
        }

        string partialPath = Path.Combine(sharedDirectory, "_LoginPartial.cshtml");
        // Match the legacy scaffolder: never replace an existing, possibly customized login partial.
        if (!_fileSystem.FileExists(partialPath))
        {
            using var stream = typeof(IdentityNavigationStep).Assembly.GetManifestResourceStream("IdentityLoginPartial.cshtml")
                ?? throw new InvalidOperationException("Missing Identity login partial template.");
            using var reader = new StreamReader(stream);
            string partial = reader.ReadToEnd()
                .Replace("$(UserClassNamespace)", model.UserClassNamespace, StringComparison.Ordinal)
                .Replace("$(UserClassName)", model.UserClassName, StringComparison.Ordinal)
                .Replace("$(ReturnUrl)", model.IsRazorPages
                    ? "@Url.Page(\"/Index\", new { area = \"\" })"
                    : "@Url.Action(\"Index\", \"Home\", new { area = \"\" })", StringComparison.Ordinal);
            _fileSystem.WriteAllText(partialPath, partial);
        }

        if (updateLayout)
        {
            _fileSystem.WriteAllText(layoutPath, updatedLayout);
        }

        return Task.FromResult(true);
    }
}
