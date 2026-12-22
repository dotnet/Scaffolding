// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;
using Microsoft.Extensions.Logging;
using Moq;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.ScaffoldSteps;

public class ValidateIdentityStepTests : IDisposable
{
    private readonly string _projectDirectory = Path.Combine(Path.GetTempPath(), nameof(ValidateIdentityStepTests), Guid.NewGuid().ToString());

    [Theory]
    [InlineData("Program.cs", "builder.Services.AddServerSideBlazor();")]
    [InlineData("Startup.cs", "class Startup { void Configure(dynamic app) { app.MapBlazorHub(); } }")]
    [InlineData("Hosting/HostingExtensions.cs", "static class HostingExtensions { static void Configure(dynamic services) { services.AddServerSideBlazor(); } }")]
    public async Task ExecuteAsync_RejectsClassicHostingBeforeProjectInitialization(string fileName, string source)
    {
        Directory.CreateDirectory(_projectDirectory);
        var project = Path.Combine(_projectDirectory, "Blazor.Identity.csproj");
        File.WriteAllText(project, $"""
            <Project>
              <ItemGroup><Compile Include="{fileName}" /></ItemGroup>
            </Project>
            """);
        var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
        fileSystem.Setup(fs => fs.FileExists(project)).Returns(true);
        var sourcePath = Path.Combine(_projectDirectory, fileName.Replace('/', Path.DirectorySeparatorChar));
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

    [Fact]
    public async Task ExecuteAsync_ExcludedModernHostingDoesNotBypassClassicHostingGuard()
    {
        Directory.CreateDirectory(_projectDirectory);
        var project = Path.Combine(_projectDirectory, "Blazor.Identity.csproj");
        File.WriteAllText(project, """
            <Project>
              <PropertyGroup>
                <LangVersion>preview</LangVersion>
                <DefineConstants>CLASSIC_HOSTING</DefineConstants>
              </PropertyGroup>
              <ItemGroup>
                <Compile Include="**/*.cs" />
                <Compile Remove="Samples/**/*.cs" />
              </ItemGroup>
            </Project>
            """);
        File.WriteAllText(Path.Combine(_projectDirectory, "Hosting.cs"), """
            #if CLASSIC_HOSTING
            builder.Services.AddServerSideBlazor();
            #else
            app.MapRazorComponents<App>();
            #endif
            """);
        var sampleDirectory = Directory.CreateDirectory(Path.Combine(_projectDirectory, "Samples")).FullName;
        File.WriteAllText(Path.Combine(sampleDirectory, "Excluded.cs"), "app.MapRazorComponents<App>();");
        var logger = new Mock<ILogger<ValidateIdentityStep>>();
        var step = new ValidateIdentityStep(new FileSystem(), logger.Object, Mock.Of<ITelemetryService>())
        {
            Project = project,
            DataContext = "IdentityDataContext",
            BlazorScenario = true
        };
        var context = new ScaffolderContext(Mock.Of<IScaffolder>());

        Assert.False(await step.ExecuteAsync(context));

        Assert.Empty(context.Properties);
        var error = Assert.Single(logger.Invocations, invocation =>
            invocation.Method.Name == nameof(ILogger.Log) && invocation.Arguments[0] is LogLevel.Error);
        Assert.Contains("Classic Blazor Server", error.Arguments[2].ToString());
        Assert.False(Directory.Exists(Path.Combine(_projectDirectory, "obj")));
        Assert.False(Directory.Exists(Path.Combine(_projectDirectory, "Data")));
    }

    public void Dispose()
    {
        if (Directory.Exists(_projectDirectory))
        {
            Directory.Delete(_projectDirectory, recursive: true);
        }
    }
}
