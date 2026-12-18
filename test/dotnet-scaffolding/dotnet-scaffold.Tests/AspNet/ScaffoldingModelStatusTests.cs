// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;
using Microsoft.Extensions.Logging;
using Spectre.Console;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet;

public class ScaffoldingModelStatusTests
{
    [Theory]
    [InlineData(true, true, false)]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task InitializationUsesLiveStatusOnlyWhenTheConsoleSupportsIt(bool interactive, bool ansi, bool redirected)
    {
        const string message = "Initializing Ignite UI for Blazor scaffolding model...";
        using var buffer = new StringWriter();
        using var output = TextWriter.Synchronized(buffer);
        var console = AnsiConsole.Create(new AnsiConsoleSettings { Out = new AnsiConsoleOutput(output) });
        console.Profile.Capabilities.Interactive = interactive;
        console.Profile.Capabilities.Ansi = ansi;
        var logger = new RecordingLogger();
        var completion = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var calls = 0;
        const string diagnostic = "Model analysis diagnostic";
        var operation = ScaffoldingModelStatus.RunAsync(console, redirected, logger, initializationLogger =>
        {
            calls++;
            initializationLogger.LogWarning(diagnostic);
            return completion.Task;
        }, message);

        var live = interactive && ansi && !redirected;
        try
        {
            if (live)
            {
                var deadline = DateTime.UtcNow.AddSeconds(5);
                while (!ReadOutput().Contains(message, StringComparison.Ordinal) && DateTime.UtcNow < deadline)
                {
                    await Task.Delay(20);
                }

                Assert.Contains(message, ReadOutput());
                Assert.Empty(logger.Messages);
            }
            else
            {
                Assert.Empty(ReadOutput());
            }

            Assert.False(operation.IsCompleted);
        }
        finally
        {
            completion.SetResult(42);
            await operation;
        }

        Assert.Equal(42, await operation);
        Assert.Equal(1, calls);
        if (live)
        {
            Assert.Equal((LogLevel.Warning, diagnostic), Assert.Single(logger.Messages));
            Assert.EndsWith("\u001b[?25h", ReadOutput());
        }
        else
        {
            Assert.Equal(new[] { (LogLevel.Information, message), (LogLevel.Warning, diagnostic) }, logger.Messages);
        }

        string ReadOutput()
        {
            lock (output)
            {
                return buffer.ToString();
            }

        }
    }

    private sealed class RecordingLogger : ILogger
    {
        public List<(LogLevel Level, string Message)> Messages { get; } = new();

        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter)
            => Messages.Add((logLevel, formatter(state, exception)));
    }
}
