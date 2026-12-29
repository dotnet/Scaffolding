// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Core.Model;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;
using Microsoft.DotNet.Tools.Scaffold.Tests.Helpers;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Xunit;
using System.Xml.Linq;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.ScaffoldSteps;

public class WrappedAddPackagesStepTests
{
    private readonly Mock<IScaffolder> _mockScaffolder;
    private readonly ScaffolderContext _context;

    public WrappedAddPackagesStepTests()
    {
        _mockScaffolder = new Mock<IScaffolder>();
        
        _mockScaffolder.Setup(s => s.DisplayName).Returns("TestScaffolder");
        _mockScaffolder.Setup(s => s.Name).Returns("test-scaffolder");
        _context = new ScaffolderContext(_mockScaffolder.Object);
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsFailure_WhenDotNetAddPackageFails()
    {
        var telemetry = new Mock<ITelemetryService>();
        var environment = new Mock<IEnvironmentService>();
        environment.Setup(e => e.CurrentDirectory).Returns(Directory.GetCurrentDirectory());
        var step = new WrappedAddPackagesStep(
            NullLogger<WrappedAddPackagesStep>.Instance,
            telemetry.Object,
            new NuGetVersionService(environment.Object))
        {
            Packages = [new Package("Microsoft.Identity.Web")],
            ProjectPath = Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}.csproj")
        };

        Assert.False(step.ContinueOnError);
        Assert.False(await step.ExecuteAsync(_context, CancellationToken.None));
        telemetry.Verify(t => t.TrackEvent(
            It.IsAny<string>(),
            It.IsAny<IReadOnlyDictionary<string, string>>(),
            It.IsAny<IReadOnlyDictionary<string, double>>()), Times.Once);
    }

    [Fact]
    public async Task ExecuteAsync_ReturnsTrue_WhenNoPackagesToAdd()
    {
        // Arrange
        Mock<ITelemetryService> mockTelemetryService = new Mock<ITelemetryService>();
        Mock<IEnvironmentService> mockEnvironmentService = new Mock<IEnvironmentService>();
        mockEnvironmentService.Setup(e => e.CurrentDirectory).Returns(System.IO.Directory.GetCurrentDirectory());
        NuGetVersionService nugetVersionService = new NuGetVersionService(mockEnvironmentService.Object);
        
        WrappedAddPackagesStep step = new WrappedAddPackagesStep(
            NullLogger<WrappedAddPackagesStep>.Instance,
            mockTelemetryService.Object,
            nugetVersionService)
        {
            Packages = [],
            ProjectPath = string.Empty
        };

        // Act
        bool result = await step.ExecuteAsync(_context, CancellationToken.None);

        // Assert
        Assert.True(result);
    }

    [Fact]
    public async Task ExecuteAsync_PreservesAnchoredMajorVersion_WhenPrereleaseIsFalse()
    {
        string testDirectory = Path.Combine(Path.GetTempPath(), nameof(WrappedAddPackagesStepTests), Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(testDirectory);
        string projectPath = Path.Combine(testDirectory, "App.csproj");

        try
        {
            File.WriteAllText(Path.Combine(testDirectory, "NuGet.config"), ScaffoldCliHelper.StableNuGetConfig);
            File.WriteAllText(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net8.0</TargetFramework>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Microsoft.Data.SqlClient" Version="7.1.2" />
                  </ItemGroup>
                </Project>
                """);

            var (restoreExitCode, restoreOutput, restoreError) = await ScaffoldCliHelper.RunDotNetAsync(testDirectory, "restore", projectPath);
            Assert.True(restoreExitCode == 0, $"Restore should succeed.\nOutput: {restoreOutput}\nError: {restoreError}");

            var step = new WrappedAddPackagesStep(
                NullLogger<WrappedAddPackagesStep>.Instance,
                Mock.Of<ITelemetryService>(),
                new NuGetVersionService(Mock.Of<IEnvironmentService>(e => e.CurrentDirectory == testDirectory)))
            {
                Packages =
                [
                    new Package("Microsoft.Data.SqlClient.Extensions.Azure", IsVersionRequired: true)
                    {
                        UseLatestVersion = true,
                        MajorVersionAnchorPackage = "Microsoft.Data.SqlClient"
                    }
                ],
                ProjectPath = projectPath,
                Prerelease = false
            };

            bool result = await step.ExecuteAsync(_context, CancellationToken.None);
            Assert.True(result);

            XDocument project = XDocument.Load(projectPath);
            XElement? azurePackageReference = project
                .Descendants()
                .FirstOrDefault(element =>
                    element.Name.LocalName == "PackageReference" &&
                    string.Equals((string?)element.Attribute("Include"), "Microsoft.Data.SqlClient.Extensions.Azure", StringComparison.OrdinalIgnoreCase));

            Assert.NotNull(azurePackageReference);
            string? version = (string?)azurePackageReference!.Attribute("Version")
                ?? azurePackageReference.Elements().FirstOrDefault(element => element.Name.LocalName == "Version")?.Value;
            Assert.False(string.IsNullOrWhiteSpace(version));
            Assert.StartsWith("7.", version, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(testDirectory))
            {
                Directory.Delete(testDirectory, recursive: true);
            }
        }
    }

    [Fact]
    public async Task ExecuteAsync_UsesCancellationToken()
    {
        // Arrange
        Mock<ITelemetryService> mockTelemetryService = new Mock<ITelemetryService>();
        Mock<IEnvironmentService> mockEnvironmentService = new Mock<IEnvironmentService>();
        mockEnvironmentService.Setup(e => e.CurrentDirectory).Returns(System.IO.Directory.GetCurrentDirectory());
        NuGetVersionService nugetVersionService = new NuGetVersionService(mockEnvironmentService.Object);
        
        WrappedAddPackagesStep step = new WrappedAddPackagesStep(
            NullLogger<WrappedAddPackagesStep>.Instance,
            mockTelemetryService.Object,
            nugetVersionService)
        {
            Packages = [],
            ProjectPath = string.Empty
        };

        CancellationTokenSource cancellationTokenSource = new CancellationTokenSource();
        CancellationToken cancellationToken = cancellationTokenSource.Token;

        // Act
        bool result = await step.ExecuteAsync(_context, cancellationToken);

        // Assert
        Assert.True(result);
    }

    [Fact]
    public void Constructor_InitializesCorrectly()
    {
        // Arrange
        Mock<ITelemetryService> mockTelemetryService = new Mock<ITelemetryService>();
        Mock<IEnvironmentService> mockEnvironmentService = new Mock<IEnvironmentService>();
        mockEnvironmentService.Setup(e => e.CurrentDirectory).Returns(System.IO.Directory.GetCurrentDirectory());
        NuGetVersionService nugetVersionService = new NuGetVersionService(mockEnvironmentService.Object);

        // Act
        WrappedAddPackagesStep step = new WrappedAddPackagesStep(
            NullLogger<WrappedAddPackagesStep>.Instance,
            mockTelemetryService.Object,
            nugetVersionService)
        {
            Packages = [],
            ProjectPath = string.Empty
        };

        // Assert
        Assert.NotNull(step);
    }
}
