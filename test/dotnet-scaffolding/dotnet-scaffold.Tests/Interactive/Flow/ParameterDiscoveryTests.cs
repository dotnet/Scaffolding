// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Core.ComponentModel;
using Microsoft.DotNet.Scaffolding.Internal;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Tools.Scaffold.Interactive.Flow.Steps;
using Moq;
using Spectre.Console;
using Spectre.Console.Flow;
using Spectre.Console.Rendering;
using Xunit;
using static Microsoft.DotNet.Tools.Scaffold.Interactive.Flow.Steps.ParameterDiscovery;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.Interactive.Flow;

public class ParameterDiscoveryTests
{
    [Theory]
    [InlineData(unchecked((int)0x80070020), true)]
    [InlineData(unchecked((int)0x8007001E), false)]
    public void ProjectPicker_OnlySkipsSharingViolationsWhenOpeningSolutionProjects(int hresult, bool skipsProject)
    {
        var workspace = Path.GetFullPath("workspace");
        var solution = Path.Combine(workspace, "App.sln");
        var readableProject = Path.Combine(workspace, "App.csproj");
        var externalProject = Path.GetFullPath("../External.csproj", workspace);
        var error = new IOException("Opening the external project failed.", hresult);
        var fileSystem = new Mock<IFileSystem>();
        fileSystem.Setup(files => files.DirectoryExists(workspace)).Returns(true);
        fileSystem.Setup(files => files.EnumerateFiles(workspace, "*.csproj", It.IsAny<EnumerationOptions>()))
            .Returns([readableProject]);
        fileSystem.Setup(files => files.EnumerateFiles(workspace, "*.sln", SearchOption.TopDirectoryOnly))
            .Returns([solution]);
        fileSystem.Setup(files => files.ReadAllText(solution)).Returns("""
            Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "External", "../External.csproj", "{11111111-1111-1111-1111-111111111111}"
            EndProject
            """);
        fileSystem.Setup(files => files.OpenFileStream(externalProject, FileMode.Open, FileAccess.Read, It.IsAny<FileShare>()))
            .Throws(error);
        var environment = new Mock<IEnvironmentService>();
        environment.SetupGet(service => service.CurrentDirectory).Returns(workspace);
        var discovery = new ParameterDiscovery(
            new Parameter { Name = "project", DisplayName = "Project", Required = true, Type = CliTypes.String },
            fileSystem.Object,
            environment.Object);

        if (skipsProject)
        {
            Assert.Equal(readableProject, Assert.Single(discovery.GetProjectFiles()).Value);
        }
        else
        {
            Assert.Same(error, Assert.Throws<IOException>(() => discovery.GetProjectFiles()));
        }
    }

    [SkippableTheory]
    [InlineData(false)]
    [InlineData(true)]
    public void ProjectPicker_FindsReadableProjectsWhenASubdirectoryIsInaccessible(bool includeSolution)
    {
        if (!OperatingSystem.IsMacOS() && !OperatingSystem.IsLinux())
        {
            Skip.If(true, "This test uses Unix directory permissions.");
            return;
        }

        var root = Directory.CreateTempSubdirectory();
        var workingDirectory = root.CreateSubdirectory("workspace");
        var blocked = workingDirectory.CreateSubdirectory("blocked");
        var project = Path.Combine(workingDirectory.CreateSubdirectory(".projects").FullName, "App.csproj");
        var externalProject = Path.Combine(root.FullName, "External.csproj");
        File.WriteAllText(project, "<Project />");
        File.WriteAllText(Path.Combine(blocked.FullName, "Blocked.csproj"), "<Project />");
        if (includeSolution)
        {
            File.WriteAllText(externalProject, "<Project />");
            File.WriteAllText(Path.Combine(workingDirectory.FullName, "App.sln"), """
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "Blocked", "blocked/Blocked.csproj", "{11111111-1111-1111-1111-111111111111}"
                EndProject
                Project("{FAE04EC0-301F-11D3-BF4B-00C04F79EFBC}") = "External", "../External.csproj", "{22222222-2222-2222-2222-222222222222}"
                EndProject
                """);
        }

        var mode = File.GetUnixFileMode(blocked.FullName);
        try
        {
            File.SetUnixFileMode(blocked.FullName, UnixFileMode.None);
            var accessError = Record.Exception(() => Directory.GetFileSystemEntries(blocked.FullName));
            Skip.If(accessError is null, "The test process can read the restricted directory.");
            Assert.IsType<UnauthorizedAccessException>(accessError);

            var environment = new Mock<IEnvironmentService>();
            environment.SetupGet(service => service.CurrentDirectory).Returns(workingDirectory.FullName);
            var discovery = new ParameterDiscovery(
                new Parameter { Name = "project", DisplayName = "Project", Required = true, Type = CliTypes.String },
                new FileSystem(),
                environment.Object);

            string[] expectedProjects = includeSolution ? [project, externalProject] : [project];
            Assert.Equal(expectedProjects, discovery.GetProjectFiles().Select(option => option.Value));
        }
        finally
        {
            File.SetUnixFileMode(blocked.FullName, mode);
            root.Delete(recursive: true);
        }
    }

    [Theory]
    [InlineData(80, 25, 0)]
    [InlineData(80, 25, 60)]
    [InlineData(80, 25, 220)]
    [InlineData(120, 30, 0)]
    [InlineData(40, 25, 0)]
    [InlineData(80, 15, 0)]
    [InlineData(40, 15, 220)]
    public void ApplicationPicker_StartsAtFirstOption_AndHighlightsArrowNavigation(int width, int height, int namePadding)
    {
        var options = CreateApplicationOptions(namePadding);
        var (result, frames) = ShowPicker(options, width, height,
            [ConsoleKey.DownArrow, ConsoleKey.UpArrow, ConsoleKey.Enter]);

        Assert.Same(options[0], result);
        Assert.Equal(3, frames.Count);
        Assert.Matches("\u001b\\[94m(?:> )?Application-00", frames[0]);
        Assert.Matches("\u001b\\[94m(?:> )?Application-01", frames[1]);
        Assert.Matches("\u001b\\[94m(?:> )?Application-00", frames[2]);
        foreach (var frame in frames)
        {
            var applications = Regex.Matches(frame, @"Application-\d\d").Select(match => match.Value).ToList();
            Assert.NotEmpty(applications);
            Assert.Equal(applications.Count, applications.Distinct().Count());
        }
    }

    [Fact]
    public void ApplicationPicker_PaginatesWithoutChangingSelectedValue()
    {
        var options = CreateApplicationOptions();
        var keys = Enumerable.Repeat(ConsoleKey.DownArrow, 25)
            .Concat([ConsoleKey.UpArrow, ConsoleKey.Enter])
            .ToArray();

        var (result, frames) = ShowPicker(options, 80, 25, keys);

        Assert.Same(options[24], result);
        Assert.Contains("\u001b[94m> Application-25", frames[25]);
        Assert.Contains("\u001b[94m> Application-24", frames[26]);
        Assert.DoesNotContain("Application-00", frames[25]);
        Assert.Contains(options[24].Value, frames[26]);
    }

    [Fact]
    public void ApplicationPicker_HeightBoundedLabels_PreserveSelectedValue()
    {
        var options = CreateApplicationOptions(220);
        var keys = Enumerable.Repeat(ConsoleKey.DownArrow, 24)
            .Concat([ConsoleKey.Enter])
            .ToArray();

        var (result, frames) = ShowPicker(options, 40, 15, keys);

        Assert.Same(options[24], result);
        Assert.Matches("\u001b\\[94m(?:> )?Application-24", frames[24]);
        var renderedText = Regex.Replace(frames[24], "\u001b\\[[0-9;?]*[A-Za-z]", "");
        renderedText = Regex.Replace(renderedText, @"\s+", "");
        Assert.Contains("...", renderedText);
        Assert.Contains(options[24].Value[^36..], renderedText);
    }

    [Theory]
    [InlineData("Application [test]", "Application [test]", "Application [test]")]
    [InlineData("Model", "Namespace.Model", "Model (Namespace.Model)")]
    [InlineData("None", "", "None (empty to skip parameter)")]
    public void Picker_FormatsLabelsWithoutRepeatingIdenticalValues(string name, string value, string expected)
    {
        var option = new StepOption { Name = name, Value = value };
        var prompt = CreateDiscovery().CreateSelectionPrompt([option], new FlowNavigation());

        var label = prompt.Raw.Converter!(new FlowStepOption<StepOption>(option));

        Assert.Equal(expected, label.RemoveMarkup());
    }

    private static List<StepOption> CreateApplicationOptions(int namePadding = 0) =>
        Enumerable.Range(0, 40)
            .Select(i =>
            {
                var label = $"Application-{i:00}{new string('x', namePadding)} 00000000-0000-0000-0000-{i:000000000000}";
                return new StepOption { Name = label, Value = label };
            })
            .ToList();

    private static ParameterDiscovery CreateDiscovery() =>
        new(
            new Parameter
            {
                DisplayName = "Select Existing Application",
                Name = "application",
                Required = true,
                Type = CliTypes.String
            },
            Mock.Of<IFileSystem>(),
            Mock.Of<IEnvironmentService>());

    private static (StepOption? Result, List<string> Frames) ShowPicker(
        List<StepOption> options, int width, int height, ConsoleKey[] inputKeys)
    {
        using var output = new StringWriter();
        var realConsole = AnsiConsole.Create(new AnsiConsoleSettings
        {
            Ansi = AnsiSupport.Yes,
            ColorSystem = ColorSystemSupport.Standard,
            Interactive = InteractionSupport.Yes,
            Out = new AnsiConsoleOutput(output)
        });
        realConsole.Profile.Width = width;
        realConsole.Profile.Height = height;
        // CI detection overrides the settings above; this fake terminal must remain interactive.
        realConsole.Profile.Capabilities.Interactive = true;
        realConsole.Profile.Capabilities.Ansi = true;
        realConsole.Profile.Capabilities.Unicode = false;
        var frames = new List<string>();
        var keys = new Queue<ConsoleKey>(inputKeys);
        var input = new Mock<IAnsiConsoleInput>();
        input.Setup(x => x.ReadKeyAsync(It.IsAny<bool>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                frames.Add(output.ToString());
                output.GetStringBuilder().Clear();
                return Task.FromResult<ConsoleKeyInfo?>(new ConsoleKeyInfo('\0', keys.Dequeue(), false, false, false));
            });
        var console = new Mock<IAnsiConsole>();
        console.SetupGet(x => x.Profile).Returns(realConsole.Profile);
        console.SetupGet(x => x.Cursor).Returns(realConsole.Cursor);
        console.SetupGet(x => x.Input).Returns(input.Object);
        console.SetupGet(x => x.ExclusivityMode).Returns(realConsole.ExclusivityMode);
        console.SetupGet(x => x.Pipeline).Returns(realConsole.Pipeline);
        console.Setup(x => x.Write(It.IsAny<IRenderable>()))
            .Callback<IRenderable>(renderable =>
            {
                output.GetStringBuilder().Clear();
                realConsole.Write(renderable);
            });

        var prompt = CreateDiscovery().CreateSelectionPrompt(
            options, new FlowNavigation { Back = true, Exit = true }, console: console.Object);
        var result = prompt.Raw.Show(console.Object);

        return (result.Value, frames);
    }
}
