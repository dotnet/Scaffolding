// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Core.Steps;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;
using Microsoft.Extensions.Logging;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;

internal class DetectBlazorWasmStep(ILogger<DetectBlazorWasmStep> logger, IFileSystem fileSystem) : ScaffoldStep
{
    public string? ProjectPath { get; set; }

    public override Task<bool> ExecuteAsync(ScaffolderContext context, CancellationToken cancellationToken = default)
    {
        if (!BlazorWebAssemblyClientProjectResolver.TryGetClient(ProjectPath, fileSystem, out var client, out var error))
        {
            logger.LogError("{ClientResolutionError}", error);
            return Task.FromResult(false);
        }

        context.Properties["IsBlazorWasmProject"] = client.HasValue;
        if (client is { } resolved)
        {
            context.Properties["BlazorWasmClientProjectPath"] = resolved.ProjectPath;
        }

        return Task.FromResult(true);
    }
}
