// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.DotNet.Tools.Scaffold.Interactive.Flow;
using Microsoft.Extensions.Logging;
using Spectre.Console;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;

internal static class ScaffoldingModelStatus
{
    public static Task<T> RunAsync<T>(ILogger logger, Func<Task<T>> initialize)
        => RunAsync(AnsiConsole.Console, logger, initialize);

    internal static Task<T> RunAsync<T>(IAnsiConsole console, ILogger logger, Func<Task<T>> initialize)
    {
        const string message = "Initializing scaffolding model...";
        var capabilities = console.Profile.Capabilities;
        if (!capabilities.Interactive || !capabilities.Ansi)
        {
            logger.LogInformation(message);
            return initialize();
        }

        return console.Status().WithSpinner().StartAsync(message, _ => initialize());
    }
}
