// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.DotNet.Tools.Scaffold.Interactive.Flow;
using Microsoft.Extensions.Logging;
using Spectre.Console;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;

internal static class ScaffoldingModelStatus
{
    public static Task<T> RunAsync<T>(ILogger logger, Func<ILogger, Task<T>> initialize, string message = DefaultMessage)
        => RunAsync(AnsiConsole.Console, Console.IsOutputRedirected, logger, initialize, message);

    private const string DefaultMessage = "Initializing scaffolding model...";

    internal static async Task<T> RunAsync<T>(IAnsiConsole console, bool isOutputRedirected, ILogger logger, Func<ILogger, Task<T>> initialize, string message = DefaultMessage)
    {
        var capabilities = console.Profile.Capabilities;
        if (isOutputRedirected || !capabilities.Interactive || !capabilities.Ansi)
        {
            logger.LogInformation(message);
            return await initialize(logger);
        }

        var deferredLogger = new DeferredLogger(logger);
        try
        {
            return await console.Status().WithSpinner().StartAsync(message, _ => initialize(deferredLogger));
        }
        finally
        {
            deferredLogger.Flush();
        }
    }

    private sealed class DeferredLogger(ILogger logger) : ILogger
    {
        private readonly Queue<Action> _pending = new();
        private bool _defer = true;

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => logger.BeginScope(state);
        public bool IsEnabled(LogLevel logLevel) => logger.IsEnabled(logLevel);

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
        {
            lock (_pending)
            {
                if (_defer)
                {
                    if (IsEnabled(logLevel))
                    {
                        _pending.Enqueue(() => logger.Log(logLevel, eventId, state, exception, formatter));
                    }
                    return;
                }
            }

            logger.Log(logLevel, eventId, state, exception, formatter);
        }

        public void Flush()
        {
            // Project analysis can retain this logger for later steps, which must log immediately.
            lock (_pending)
            {
                _defer = false;
                while (_pending.TryDequeue(out var write))
                {
                    write();
                }
            }
        }
    }
}
