// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System;
using System.Diagnostics;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Internal.CliHelpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.Helpers;

public class DotnetCliRunnerTests
{
    [Fact]
    public async Task ExecuteAndCaptureOutputAsync_CapturesOutputAndExitCode()
    {
        var runner = OperatingSystem.IsWindows()
            ? DotnetCliRunner.Create("cmd.exe", ["/c", "echo output & echo error 1>&2 & exit /b 7"])
            : DotnetCliRunner.Create("sh", ["-c", "echo output; echo error >&2; exit 7"]);

        var (exitCode, output, error) = await runner.ExecuteAndCaptureOutputAsync();

        Assert.Equal(7, exitCode);
        Assert.Contains("output", output);
        Assert.Contains("error", error);
    }

    [Fact]
    public async Task ExecuteAndCaptureOutputAsync_CancellationTerminatesRunningProcess()
    {
        var pidPath = Path.Combine(Path.GetTempPath(), $"scaffold-runner-{Guid.NewGuid():N}.pid");
        var runner = OperatingSystem.IsWindows()
            ? DotnetCliRunner.Create("powershell.exe",
                ["-NoProfile", "-NonInteractive", "-Command", $"[IO.File]::WriteAllText('{pidPath}', [string]$PID); Start-Sleep -Seconds 60"])
            : DotnetCliRunner.Create("sh", ["-c", $"echo $$ > '{pidPath}'; exec sleep 60"]);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        var execution = runner.ExecuteAndCaptureOutputAsync(cancellation.Token);
        try
        {
            var pidText = string.Empty;
            while (string.IsNullOrWhiteSpace(pidText))
            {
                if (execution.IsCompleted)
                {
                    var result = await execution;
                    Assert.Fail($"Process exited before signaling readiness: {result.Error}");
                }

                await Task.Delay(50, cancellation.Token);
                if (File.Exists(pidPath))
                {
                    pidText = await File.ReadAllTextAsync(pidPath, cancellation.Token);
                }
            }

            using var process = Process.GetProcessById(int.Parse(pidText));
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => execution);
            Assert.True(process.HasExited);
        }
        finally
        {
            cancellation.Cancel();
            try
            {
                await execution;
            }
            catch (OperationCanceledException)
            {
            }

            File.Delete(pidPath);
        }
    }
}
