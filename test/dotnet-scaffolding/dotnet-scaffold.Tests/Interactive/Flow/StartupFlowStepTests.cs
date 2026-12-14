// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Scaffolding.Internal.Telemetry;
using Microsoft.DotNet.Tools.Scaffold.Interactive.Flow;
using Microsoft.DotNet.Tools.Scaffold.Interactive.Flow.Steps;
using Microsoft.DotNet.Tools.Scaffold.Services;
using Microsoft.Extensions.Logging;
using Moq;
using Spectre.Console;
using Spectre.Console.Flow;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.Interactive.Flow;

public class StartupFlowStepTests
{
    private const string DisclosureText = "Test telemetry disclosure";
    private const string PressAnyKeyText = "Press any key to continue...";
    private const string InitializingText = "Initializing dotnet-scaffold";

    [Fact]
    public async Task ValidateUserInputAsync_FirstRun_ShowsPromptBeforeInitializingStatus()
    {
        var sentinel = CreateSentinel(exists: false);
        var result = await RunStepAsync(optOut: false, sentinel);

        Assert.Equal(FlowStepState.Success, result.StepResult.State);
        Assert.Equal(1, result.ReadCount);
        Assert.Equal(ConsoleKey.B, Assert.Single(result.RemainingKeys).Key);
        Assert.NotNull(result.OutputAtKeyRead);
        Assert.Contains(DisclosureText, result.OutputAtKeyRead);
        Assert.Contains(PressAnyKeyText, result.OutputAtKeyRead);
        Assert.DoesNotContain(InitializingText, result.OutputAtKeyRead);
        Assert.True(
            result.Output.IndexOf(PressAnyKeyText, StringComparison.Ordinal) <
            result.Output.IndexOf(InitializingText, StringComparison.Ordinal));
        sentinel.Verify(s => s.CreateIfNotExists(), Times.Once);
        Assert.Equal(TelemetryConstants.TELEMETRY_STATE_DISABLED, result.TelemetryState);
    }

    [Fact]
    public async Task ValidateUserInputAsync_ExistingSentinel_SkipsPromptAndInitializes()
    {
        var sentinel = CreateSentinel(exists: true);
        var result = await RunStepAsync(optOut: false, sentinel);

        Assert.Equal(FlowStepState.Success, result.StepResult.State);
        Assert.Equal(0, result.ReadCount);
        Assert.Equal(2, result.RemainingKeys.Count);
        Assert.DoesNotContain(DisclosureText, result.Output);
        Assert.DoesNotContain(PressAnyKeyText, result.Output);
        Assert.Contains(InitializingText, result.Output);
        sentinel.Verify(s => s.CreateIfNotExists(), Times.Never);
        Assert.Equal(TelemetryConstants.TELEMETRY_STATE_ENABLED, result.TelemetryState);
    }

    [Fact]
    public async Task ValidateUserInputAsync_TelemetryOptOut_SkipsPromptAndInitializes()
    {
        var sentinel = CreateSentinel(exists: false);
        var result = await RunStepAsync(optOut: true, sentinel);

        Assert.Equal(FlowStepState.Success, result.StepResult.State);
        Assert.Equal(0, result.ReadCount);
        Assert.Equal(2, result.RemainingKeys.Count);
        Assert.DoesNotContain(DisclosureText, result.Output);
        Assert.DoesNotContain(PressAnyKeyText, result.Output);
        Assert.Contains(InitializingText, result.Output);
        sentinel.Verify(s => s.Exists(), Times.Never);
        sentinel.Verify(s => s.CreateIfNotExists(), Times.Never);
        Assert.Equal(TelemetryConstants.TELEMETRY_STATE_DISABLED, result.TelemetryState);
    }

    private static Mock<IFirstTimeUseNoticeSentinel> CreateSentinel(bool exists)
    {
        var sentinel = new Mock<IFirstTimeUseNoticeSentinel>();
        sentinel.SetupGet(s => s.Title).Returns("Telemetry");
        sentinel.SetupGet(s => s.DisclosureText).Returns(DisclosureText);
        sentinel.SetupGet(s => s.SkipFirstTimeExperience).Returns(false);
        sentinel.Setup(s => s.Exists()).Returns(exists);
        return sentinel;
    }

    private static async Task<StartupRunResult> RunStepAsync(bool optOut, Mock<IFirstTimeUseNoticeSentinel> sentinel)
    {
        var environment = new Mock<IEnvironmentService>();
        environment.Setup(e => e.GetEnvironmentVariableAsBool(TelemetryConstants.TELEMETRY_OPTOUT, It.IsAny<bool>()))
            .Returns(optOut);
        environment.SetupGet(e => e.CurrentDirectory).Returns(Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N")));
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(f => f.DirectoryExists(It.IsAny<string>())).Returns(false);

        using var output = new StringWriter();
        var keys = new Queue<ConsoleKeyInfo>(
        [
            new ConsoleKeyInfo('a', ConsoleKey.A, false, false, false),
            new ConsoleKeyInfo('b', ConsoleKey.B, false, false, false)
        ]);
        int readCount = 0;
        string? outputAtKeyRead = null;
        var step = new StartupFlowStep(
            Mock.Of<IDotNetToolService>(),
            environment.Object,
            fileSystem.Object,
            Mock.Of<ILogger>(),
            sentinel.Object,
            readKey: () =>
            {
                readCount++;
                outputAtKeyRead = output.ToString();
                return keys.Dequeue();
            });
        var flow = new FlowRunner([step], new Dictionary<string, object>(), nonInteractive: true);

        var originalConsole = AnsiConsole.Console;
        try
        {
            // Non-interactive output makes Spectre render the status text in order instead of as an animated spinner.
            AnsiConsole.Console = AnsiConsole.Create(new AnsiConsoleSettings
            {
                Ansi = AnsiSupport.No,
                ColorSystem = ColorSystemSupport.NoColors,
                Interactive = InteractionSupport.No,
                Out = new AnsiConsoleOutput(output)
            });

            var stepResult = await step.ValidateUserInputAsync(flow.Context, CancellationToken.None);
            var telemetryState = flow.Context.GetTelemetryEnvironmentVariables(throwIfEmpty: true)![
                TelemetryConstants.DOTNET_SCAFFOLD_TELEMETRY_STATE];

            return new StartupRunResult(stepResult, output.ToString(), outputAtKeyRead, readCount, keys, telemetryState);
        }
        finally
        {
            AnsiConsole.Console = originalConsole;
        }
    }

    private sealed record StartupRunResult(
        FlowStepResult StepResult,
        string Output,
        string? OutputAtKeyRead,
        int ReadCount,
        Queue<ConsoleKeyInfo> RemainingKeys,
        string TelemetryState);
}
