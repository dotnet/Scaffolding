// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Internal.Services;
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
        string layout = string.Join(newline, opening, navigation, "</div>");
        string expected = string.Join(newline, opening,
            reversed ? partialTag : navigation, reversed ? navigation : partialTag, "</div>");
        string? partial = null;
        var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
        fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
        fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(() => layout);
        fileSystem.Setup(f => f.FileExists(partialPath)).Returns(() => partial != null);
        fileSystem.Setup(f => f.WriteAllText(partialPath, It.IsAny<string>()))
            .Callback<string, string>((_, content) => partial = content);
        fileSystem.Setup(f => f.WriteAllText(layoutPath, expected))
            .Callback<string, string>((_, content) => layout = content);
        var step = new IdentityNavigationStep(fileSystem.Object, NullLogger<IdentityNavigationStep>.Instance);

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
    [InlineData(false)]
    [InlineData(true)]
    public async Task ExecuteAsync_PreservesExistingPartialAndRenderedNavigation(bool overwrite)
    {
        var (context, _, layoutPath, partialPath) = CreateContext(razorPages: true, overwrite);
        var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
        fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
        fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns("<partial name=\"_LoginPartial\" />");
        fileSystem.Setup(f => f.FileExists(partialPath)).Returns(true);
        var step = new IdentityNavigationStep(fileSystem.Object, NullLogger<IdentityNavigationStep>.Instance);

        Assert.True(await step.ExecuteAsync(context));

        fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
    }

    [Theory]
    [InlineData(false, "", true)]
    [InlineData(true, "<main>@RenderBody()</main>", true)]
    [InlineData(true, "<div class=\"navbar-collapse flex-sm-row-reverse\">", true)]
    [InlineData(true, "<div class=\"navbar-collapse\">\n</div>", false)]
    public async Task ExecuteAsync_LogsErrorAndPreservesFilesWhenNavigationCannotBeUpdated(bool exists, string layout, bool overwrite)
    {
        var (context, _, layoutPath, _) = CreateContext(razorPages: true, overwrite);
        var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
        fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(exists);
        fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(layout);
        var logger = new RecordingLogger();
        var step = new IdentityNavigationStep(fileSystem.Object, logger);

        Assert.False(await step.ExecuteAsync(context));

        fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        Assert.Equal(LogLevel.Error, Assert.Single(logger.Levels));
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
