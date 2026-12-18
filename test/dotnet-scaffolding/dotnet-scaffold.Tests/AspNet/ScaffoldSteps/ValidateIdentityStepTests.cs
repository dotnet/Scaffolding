// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.ScaffoldSteps;

public class ValidateIdentityStepTests
{
    [Theory]
    [InlineData("Program.cs", "builder.Services.AddServerSideBlazor();")]
    [InlineData("Startup.cs", "class Startup { void Configure(dynamic app) { app.MapBlazorHub(); } }")]
    [InlineData("Hosting/HostingExtensions.cs", "static class HostingExtensions { static void Configure(dynamic services) { services.AddServerSideBlazor(); } }")]
    public async Task ExecuteAsync_RejectsClassicHostingBeforeProjectInitialization(string fileName, string source)
    {
        var project = Path.GetFullPath(Path.Combine("Blazor.Identity", "Blazor.Identity.csproj"));
        var projectDirectory = Path.GetDirectoryName(project)!;
        var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
        fileSystem.Setup(fs => fs.FileExists(project)).Returns(true);
        var sourcePath = Path.Combine(projectDirectory, fileName.Replace('/', Path.DirectorySeparatorChar));
        fileSystem.Setup(fs => fs.EnumerateFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)).Returns(new[] { sourcePath });
        fileSystem.Setup(fs => fs.ReadAllText(sourcePath)).Returns(source);
        var logger = new Mock<ILogger<ValidateIdentityStep>>();
        var step = new ValidateIdentityStep(fileSystem.Object, logger.Object, Mock.Of<ITelemetryService>())
        {
            Project = project,
            DataContext = "IdentityDataContext",
            DatabaseProvider = "sqlite-efcore",
            BlazorScenario = true
        };
        var context = new ScaffolderContext(Mock.Of<IScaffolder>());

        Assert.False(await step.ExecuteAsync(context));

        Assert.Empty(context.Properties);
        var error = Assert.Single(logger.Invocations, invocation =>
            invocation.Method.Name == nameof(ILogger.Log) && invocation.Arguments[0] is LogLevel.Error);
        Assert.Contains("Classic Blazor Server", error.Arguments[2].ToString());
        Assert.Contains("AddRazorComponents and MapRazorComponents", error.Arguments[2].ToString());
    }
}
