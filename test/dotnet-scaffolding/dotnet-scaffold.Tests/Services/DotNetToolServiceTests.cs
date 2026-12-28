// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using Microsoft.DotNet.Scaffolding.Core.ComponentModel;
using Microsoft.DotNet.Scaffolding.Internal.CliHelpers;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Scaffolding.Internal.Telemetry;
using Microsoft.DotNet.Tools.Scaffold.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.Services;

public class DotNetToolServiceTests
{
    private readonly DotNetToolService _service = new(
        NullLogger<DotNetToolService>.Instance,
        Mock.Of<IEnvironmentService>(),
        Mock.Of<IFileSystem>());

    [Theory]
    [InlineData("Microsoft.dotnet-scaffold", false)]
    [InlineData("microsoft.dotnet-scaffold", true)]
    public void GetCommands_BuiltInTool_UsesRunningAssembly(string packageName, bool isGlobalTool)
    {
        var tool = CreateUnavailableTool(packageName, isGlobalTool);
        Dictionary<string, string>? envVars = Environment.GetEnvironmentVariable(TelemetryConstants.DOTNET_SCAFFOLD_TELEMETRY_STATE) is null
            ? new() { [TelemetryConstants.DOTNET_SCAFFOLD_TELEMETRY_STATE] = TelemetryConstants.TELEMETRY_STATE_DISABLED }
            : null;

        var commands = _service.GetCommands(tool, envVars);

        Assert.Contains(commands, command => command.Name == "blazor-empty" && command.CommandGroup == "aspnet" && command.MinimumDotNetVersion is null);
        Assert.Contains(commands, command => command.Name == "entra-id" && command.MinimumDotNetVersion == 10);
        Assert.All(commands, command => Assert.Equal(CommandInfo.CurrentScaffoldMetadataVersion, command.ScaffoldMetadataVersion));
        Assert.All(new[] { "caching", "database", "storage" }, name =>
            Assert.Contains(commands, command => command.Name == name && command.CommandGroup == "aspire" && command.MinimumDotNetVersion == 9));
    }

    [Theory]
    [InlineData("")]
    [InlineData(",\"CommandGroup\":null")]
    [InlineData(",\"CommandGroup\":\"\"")]
    [InlineData(",\"CommandGroup\":\"vendor\"")]
    [InlineData(",\"CommandGroup\":42")]
    public void GetCommands_BuiltInCommandWithInvalidCommandGroupIsRejected(string commandGroupProperty)
    {
        var logger = new RecordingLogger();
        string output = "[{\"Name\":\"test-command\",\"DisplayName\":\"Test command\",\"DisplayCategories\":[\"All\"],\"Parameters\":[]"
            + commandGroupProperty
            + "}]";
        var service = new ResultDotNetToolService(logger, 0, output, "");

        Assert.Empty(service.GetCommands(CreateUnavailableTool("Microsoft.dotnet-scaffold", false)));
        Assert.Contains("test-command", Assert.Single(logger.Messages));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetCommands_UnavailableThirdPartyTool_DoesNotReturnBuiltInCommands(bool isGlobalTool)
    {
        var tool = CreateUnavailableTool("Microsoft.dotnet-scaffold-custom", isGlobalTool);

        var commands = _service.GetCommands(tool);

        Assert.Empty(commands);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void GetAllCommandsParallel_DefaultComponents_QueriesOnlyBuiltInToolWithoutRestoring(bool emptyComponents, bool isGlobalTool)
    {
        var service = new RecordingDotNetToolService(
            localToolList: string.Join(Environment.NewLine,
                "Package Id Version Commands Manifest",
                "------------------------------------",
                "contoso.local 1.0.0 contoso-local manifest.json",
                isGlobalTool ? string.Empty : "MICROSOFT.DOTNET-SCAFFOLD 1.0.0 dotnet-scaffold manifest.json"),
            globalToolList: string.Join(Environment.NewLine,
                "Package Id Version Commands",
                "---------------------------",
                "microsoft.dotnet-scaffold 1.0.0 dotnet-scaffold",
                "contoso.global 1.0.0 contoso-global"));

        var commands = service.GetAllCommandsParallel(emptyComponents ? [] : null);

        var command = Assert.Single(commands);
        Assert.Equal("dotnet-scaffold", command.Key);
        Assert.Equal("test-command", command.Value.Name);

        var invocations = service.Invocations.ToArray();
        Assert.Equal(3, invocations.Length);
        Assert.Contains(invocations, invocation => invocation.Arguments == "tool list");
        Assert.Contains(invocations, invocation => invocation.Arguments == "tool list -g");
        Assert.DoesNotContain(invocations, invocation => invocation.Arguments == "tool restore");
        var metadataInvocation = Assert.Single(invocations, invocation => invocation.Arguments.EndsWith("get-commands", StringComparison.Ordinal));
        Assert.Contains(typeof(DotNetToolService).Assembly.Location, metadataInvocation.Arguments);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void GetAllCommandsParallel_ExplicitComponent_PreservesThirdPartyInvocationAndRestoreBehavior(bool isGlobalTool)
    {
        var service = new RecordingDotNetToolService();
        var tool = new DotNetToolInfo
        {
            PackageName = "Contoso.Scaffolder",
            Version = "1.0.0",
            Command = "contoso-scaffolder",
            IsGlobalTool = isGlobalTool
        };

        var commands = service.GetAllCommandsParallel([tool]);

        var command = Assert.Single(commands);
        Assert.Equal(tool.Command, command.Key);
        Assert.Equal("test-command", command.Value.Name);
        Assert.Null(command.Value.CommandGroup);

        var invocations = service.Invocations.ToArray();
        Assert.Equal(isGlobalTool ? 1 : 2, invocations.Length);
        if (!isGlobalTool)
        {
            Assert.Equal("tool restore", invocations[0].Arguments);
        }

        var metadataInvocation = invocations[^1];
        Assert.Equal(isGlobalTool ? tool.Command : "dotnet", Path.GetFileNameWithoutExtension(metadataInvocation.FileName));
        Assert.Equal(isGlobalTool ? "get-commands" : $"{tool.Command} get-commands", metadataInvocation.Arguments);
    }

    [Theory]
    [InlineData("[\"vendor\"]", "[\"vendor\"]")]
    [InlineData("{\"name\":\"vendor\"}", "{\"name\":\"vendor\"}")]
    [InlineData("42", "\"9\"")]
    [InlineData("\"aspnet\"", "99")]
    public void GetCommands_ThirdPartyMetadataIsIgnored(string commandGroup, string minimumDotNetVersion)
    {
        var logger = new RecordingLogger();
        string output = "[{\"Name\":\"test-command\",\"DisplayName\":\"Test command\",\"DisplayCategories\":[\"All\"],\"Parameters\":[],\"CommandGroup\":"
            + commandGroup
            + ",\"MinimumDotNetVersion\":"
            + minimumDotNetVersion
            + "}]";
        var service = new ResultDotNetToolService(logger, 0, output, "");

        var commands = service.GetCommands(CreateUnavailableTool("Contoso.Scaffolder", true));

        var command = Assert.Single(commands);
        Assert.Equal("test-command", command.Name);
        Assert.Null(command.CommandGroup);
        Assert.Null(command.MinimumDotNetVersion);
        Assert.Empty(logger.Messages);
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData("\"1\"", null)]
    [InlineData("0", null)]
    [InlineData("1", 9)]
    [InlineData("2", 9)]
    public void GetCommands_ThirdPartyMinimumDotNetVersionRequiresExplicitOptIn(string? scaffoldMetadataVersion, int? expected)
    {
        string output = "[{\"Name\":\"test-command\",\"DisplayName\":\"Test command\",\"DisplayCategories\":[\"All\"],\"Parameters\":[],\"MinimumDotNetVersion\":9"
            + (scaffoldMetadataVersion is null ? "" : ",\"ScaffoldMetadataVersion\":" + scaffoldMetadataVersion)
            + "}]";
        var service = new ResultDotNetToolService(new RecordingLogger(), 0, output, "");

        var command = Assert.Single(service.GetCommands(CreateUnavailableTool("Contoso.Scaffolder", true)));

        Assert.Equal(expected, command.MinimumDotNetVersion);
    }

    [Theory]
    [InlineData(1, "build failed on stdout", "missing dependency", "exit code 1")]
    [InlineData(0, "", "missing command output", "no output")]
    [InlineData(0, "not json", "unexpected banner", "invalid JSON")]
    [InlineData(0, "null", "", "null instead of a command list")]
    public void GetCommands_FailureLogsDiagnostics(int exitCode, string output, string error, string expectedMessage)
    {
        var logger = new RecordingLogger();
        var service = new ResultDotNetToolService(logger, exitCode, output, error);

        Assert.Empty(service.GetCommands(CreateUnavailableTool("Microsoft.dotnet-scaffold", false)));

        string message = Assert.Single(logger.Messages);
        Assert.Contains("Microsoft.dotnet-scaffold", message);
        Assert.Contains(expectedMessage, message);
        if (exitCode != 0 || output == "not json")
        {
            Assert.Contains(output, message);
            Assert.Contains(error, message);
        }
    }

    [Fact]
    public void GetCommands_EmptyCommandListIsNotAnError()
    {
        var logger = new RecordingLogger();
        var service = new ResultDotNetToolService(logger, 0, "[]", "");

        Assert.Empty(service.GetCommands(CreateUnavailableTool("Contoso.Scaffolder", true)));
        Assert.Empty(logger.Messages);
    }

    private sealed class ResultDotNetToolService(ILogger<DotNetToolService> logger, int exitCode, string output, string error)
        : DotNetToolService(logger, Mock.Of<IEnvironmentService>(), Mock.Of<IFileSystem>())
    {
        protected override int ExecuteAndCaptureOutput(DotnetCliRunner runner, out string? stdOut, out string? stdErr)
        {
            stdOut = output;
            stdErr = error;
            return exitCode;
        }
    }

    private sealed class RecordingLogger : ILogger<DotNetToolService>
    {
        public List<string> Messages { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;

        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Messages.Add(formatter(state, exception));
    }

    private static DotNetToolInfo CreateUnavailableTool(string packageName, bool isGlobalTool) => new()
    {
        PackageName = packageName,
        Version = "0.0.0",
        Command = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "dotnet-scaffold.dll"),
        IsGlobalTool = isGlobalTool
    };

    private sealed class RecordingDotNetToolService(string localToolList = "", string globalToolList = "") : DotNetToolService(
        NullLogger<DotNetToolService>.Instance,
        Mock.Of<IEnvironmentService>(),
        Mock.Of<IFileSystem>())
    {
        public ConcurrentQueue<(string FileName, string Arguments)> Invocations { get; } = new();

        protected override int ExecuteAndCaptureOutput(DotnetCliRunner runner, out string? stdOut, out string? stdErr)
        {
            var arguments = runner._psi.Arguments;
            Invocations.Enqueue((runner._psi.FileName, arguments));
            stdErr = string.Empty;
            stdOut = arguments switch
            {
                "tool list" => localToolList,
                "tool list -g" => globalToolList,
                "tool restore" => string.Empty,
                _ when arguments.EndsWith("get-commands", StringComparison.Ordinal) => """
                    [{"Name":"test-command","DisplayName":"Test command","DisplayCategories":["All"],"CommandGroup":"aspnet","Parameters":[]}]
                    """,
                _ => throw new InvalidOperationException($"Unexpected tool invocation: {runner._psi.FileName} {arguments}")
            };
            return 0;
        }
    }
}
