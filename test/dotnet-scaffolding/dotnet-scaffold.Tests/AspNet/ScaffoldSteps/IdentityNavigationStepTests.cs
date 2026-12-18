// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Core.Builder;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Core.Steps;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Tools.Scaffold.AspNet;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Common;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Models;
using Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.ScaffoldSteps;

public class IdentityNavigationStepTests
{
    [Theory]
    [InlineData(true, false, "\n")]
    [InlineData(false, true, "\r\n")]
    public async Task ExecuteAsync_AddsNavigationAndPartial_AndIsIdempotent(bool razorPages, bool reversed, string newline)
    {
        var (context, model, layoutPath, partialPath) = CreateContext(razorPages, overwrite: true);
        string opening = $"<div class=\"navbar-collapse{(reversed ? " flex-sm-row-reverse" : "")}\">";
        const string navigation = "    <ul class=\"navbar-nav flex-grow-1\"></ul>";
        const string partialTag = "    <partial name=\"_LoginPartial\" />";
        string layout = string.Join(newline, "<p>It's our site.</p>", opening, navigation, "</div>", "<footer>Here's the footer.</footer>");
        string expected = string.Join(newline, "<p>It's our site.</p>", opening,
            reversed ? partialTag : navigation, reversed ? navigation : partialTag, "</div>", "<footer>Here's the footer.</footer>");
        string? partial = null;
        var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
        fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
        fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(() => layout);
        fileSystem.Setup(f => f.FileExists(partialPath)).Returns(() => partial != null);
        fileSystem.Setup(f => f.WriteAllText(partialPath, It.IsAny<string>()))
            .Callback<string, string>((_, content) => partial = content);
        fileSystem.Setup(f => f.WriteAllText(layoutPath, expected))
            .Callback<string, string>((_, content) => layout = content);
        var step = new IdentityNavigationStep(fileSystem.Object, NullLogger<IdentityNavigationStep>.Instance)
        {
            ValidateOnly = true
        };

        Assert.True(await step.ExecuteAsync(context));
        fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        step.ValidateOnly = false;
        Assert.True(await step.ExecuteAsync(context));
        model.Overwrite = false;
        Assert.True(await step.ExecuteAsync(context));

        Assert.Equal(expected, layout);
        Assert.NotNull(partial);
        Assert.Contains("@using TestApp.Data", partial);
        Assert.Contains("@inject SignInManager<ApplicationUser>", partial);
        Assert.Contains("asp-page=\"/Account/Register\"", partial);
        Assert.Contains("asp-page=\"/Account/Login\"", partial);
        Assert.Contains("asp-page=\"/Account/Logout\"", partial);
        Assert.Contains(razorPages ? "@Url.Page(" : "@Url.Action(", partial);
        Assert.DoesNotContain("$(", partial);
        fileSystem.Verify(f => f.WriteAllText(layoutPath, expected), Times.Once);
        fileSystem.Verify(f => f.WriteAllText(partialPath, It.IsAny<string>()), Times.Once);
    }

    [Theory]
    [InlineData(false, "<partial name=\"_LoginPartial\" />")]
    [InlineData(true, "<partial name=\"_LoginPartial\" />")]
    [InlineData(false, "@(await Html.PartialAsync(\"_LoginPartial\"))")]
    [InlineData(true, "@(await Html.PartialAsync(\"_LoginPartial\"))")]
    [InlineData(false, "@if (result.Success) { await Html.RenderPartialAsync(\"_LoginPartial\"); }")]
    [InlineData(true, "@if (result.Success) { await Html.RenderPartialAsync(\"_LoginPartial\"); }")]
    public async Task ExecuteAsync_PreservesExistingPartialAndRenderedNavigation(bool overwrite, string reference)
    {
        var (context, _, layoutPath, partialPath) = CreateContext(razorPages: true, overwrite);
        var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
        fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
        fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(
            "<p>It's our site.</p>\n" + reference + "\n<footer>Here's the footer.</footer>");
        fileSystem.Setup(f => f.FileExists(partialPath)).Returns(true);
        var step = new IdentityNavigationStep(fileSystem.Object, NullLogger<IdentityNavigationStep>.Instance)
        {
            ValidateOnly = true
        };

        Assert.True(await step.ExecuteAsync(context));
        step.ValidateOnly = false;
        Assert.True(await step.ExecuteAsync(context));

        fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData("<main>@RenderBody()</main>", true, false)]
    [InlineData("<main>@RenderBody()</main>", true, true)]
    [InlineData("<div class=\"navbar-collapse flex-sm-row-reverse\">", true, false)]
    [InlineData("<div class=\"navbar-collapse flex-sm-row-reverse\">", true, true)]
    [InlineData("<div class=\"navbar-collapse\">\n</div>", false, false)]
    [InlineData("<div class=\"navbar-collapse\">\n</div>", false, true)]
    public async Task ExecuteAsync_LogsErrorAndPreservesFilesWhenNavigationCannotBeUpdated(string layout, bool overwrite, bool validateOnly)
    {
        var (context, _, layoutPath, _) = CreateContext(razorPages: true, overwrite);
        var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
        fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
        fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(layout);
        var logger = new RecordingLogger();
        var step = new IdentityNavigationStep(fileSystem.Object, logger) { ValidateOnly = validateOnly };

        Assert.False(await step.ExecuteAsync(context));

        fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.Equal(LogLevel.Error, Assert.Single(logger.Levels));
    }

    [Theory]
    [InlineData(true, false, false)]
    [InlineData(true, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, true, true)]
    [InlineData(false, false, false)]
    [InlineData(false, false, true)]
    [InlineData(false, true, false)]
    [InlineData(false, true, true)]
    public async Task ExecuteAsync_MissingLayoutSkipsNavigationWithWarning(bool razorPages, bool overwrite, bool validateOnly)
    {
        var (context, _, layoutPath, _) = CreateContext(razorPages, overwrite);
        var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
        fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(false);
        var logger = new RecordingLogger();
        var step = new IdentityNavigationStep(fileSystem.Object, logger) { ValidateOnly = validateOnly };

        Assert.True(await step.ExecuteAsync(context));

        fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.Equal(LogLevel.Warning, Assert.Single(logger.Levels));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_ValidationDefersBothWritesUntilNavigationIsApplied(bool razorPages)
    {
        var (context, _, layoutPath, partialPath) = CreateContext(razorPages, overwrite: true);
        const string layout = "<div class=\"navbar-collapse\">\n</div>";
        var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
        fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
        fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(layout);
        var step = new IdentityNavigationStep(fileSystem.Object, NullLogger<IdentityNavigationStep>.Instance)
        {
            ValidateOnly = true
        };

        Assert.True(await step.ExecuteAsync(context));

        fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        fileSystem.Setup(f => f.FileExists(partialPath)).Returns(false);
        fileSystem.Setup(f => f.WriteAllText(partialPath, It.IsAny<string>()));
        fileSystem.Setup(f => f.WriteAllText(layoutPath, It.IsAny<string>()));
        step.ValidateOnly = false;

        Assert.True(await step.ExecuteAsync(context));

        fileSystem.Verify(f => f.WriteAllText(partialPath, It.IsAny<string>()), Times.Once);
        fileSystem.Verify(f => f.WriteAllText(layoutPath, It.IsAny<string>()), Times.Once);
    }

    [Fact]
    public void IdentityPipeline_ValidatesNavigationBeforePackagesAndWritesAfterGeneration()
    {
        var builder = new Mock<IScaffoldBuilder>();
        builder.SetReturnsDefault(builder.Object);
        var steps = new List<Type>();
        var navigationConfigurations = new List<Action<ScaffoldStepConfigurator<IdentityNavigationStep>>>();
        builder.Setup(b => b.WithStep<IdentityNavigationStep>(It.IsAny<Action<ScaffoldStepConfigurator<IdentityNavigationStep>>>()))
            .Callback<Action<ScaffoldStepConfigurator<IdentityNavigationStep>>, Action<ScaffoldStepConfigurator<IdentityNavigationStep>>?>((configure, _) =>
            {
                steps.Add(typeof(IdentityNavigationStep));
                navigationConfigurations.Add(configure);
            })
            .Returns(builder.Object);
        Capture<WrappedAddPackagesStep>(builder, steps);
        Capture<WrappedTextTemplatingStep>(builder, steps);
        Capture<WrappedCodeModificationStep>(builder, steps);
        var otherBuilder = new Mock<IScaffoldBuilder>();
        otherBuilder.SetReturnsDefault(otherBuilder.Object);
        var runner = new Mock<IScaffoldRunnerBuilder>();
        runner.Setup(r => r.AddScaffolder(It.IsAny<ScaffolderCatagory>(), It.IsAny<string>()))
            .Returns(otherBuilder.Object);
        runner.Setup(r => r.AddScaffolder(ScaffolderCatagory.AspNet, "identity"))
            .Returns(builder.Object);

        new AspNetCommandService(runner.Object).AddScaffolderCommands();

        Assert.Equal(2, navigationConfigurations.Count);
        Assert.Equal(typeof(IdentityNavigationStep), steps[0]);
        Assert.Contains(typeof(WrappedAddPackagesStep), steps);
        Assert.Contains(typeof(WrappedTextTemplatingStep), steps);
        Assert.Contains(typeof(WrappedCodeModificationStep), steps);
        Assert.Equal(typeof(IdentityNavigationStep), steps[steps.Count - 1]);
        var (context, _, _, _) = CreateContext(razorPages: true, overwrite: true);
        var step = new IdentityNavigationStep(Mock.Of<IFileSystem>(), NullLogger<IdentityNavigationStep>.Instance);
        var config = new ScaffoldStepConfigurator<IdentityNavigationStep> { Step = step, Context = context };
        navigationConfigurations[0](config);
        Assert.True(step.ValidateOnly);
        navigationConfigurations[1](config);
        Assert.False(step.ValidateOnly);
    }

    private static void Capture<TStep>(Mock<IScaffoldBuilder> builder, List<Type> steps) where TStep : ScaffoldStep
    {
        builder.Setup(b => b.WithStep<TStep>(It.IsAny<Action<ScaffoldStepConfigurator<TStep>>>()))
            .Callback(() => steps.Add(typeof(TStep)))
            .Returns(builder.Object);
    }

    private sealed class RecordingLogger : ILogger<IdentityNavigationStep>
    {
        public List<LogLevel> Levels { get; } = [];
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(LogLevel logLevel) => true;
        public void Log<TState>(LogLevel logLevel, EventId eventId, TState state, Exception? exception, Func<TState, Exception?, string> formatter)
            => Levels.Add(logLevel);
    }

    private static (ScaffolderContext Context, IdentityModel Model, string LayoutPath, string PartialPath) CreateContext(
        bool razorPages, bool overwrite)
    {
        string projectDirectory = Path.Combine("test", "TestApp");
        string sharedDirectory = Path.Combine(projectDirectory, razorPages ? "Pages" : "Views", "Shared");
        var model = new IdentityModel
        {
            ProjectInfo = new ProjectInfo(null),
            DbContextInfo = new DbContextInfo(),
            IdentityNamespace = "TestApp.Areas.Identity",
            UserClassName = "ApplicationUser",
            UserClassNamespace = "TestApp.Data",
            BaseOutputPath = projectDirectory,
            IsRazorPages = razorPages,
            Overwrite = overwrite
        };
        var context = new ScaffolderContext(new Mock<IScaffolder>().Object);
        context.Properties.Add(nameof(IdentityModel), model);
        return (context, model, Path.Combine(sharedDirectory, "_Layout.cshtml"), Path.Combine(sharedDirectory, "_LoginPartial.cshtml"));
    }
}
