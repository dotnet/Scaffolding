// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.IO;
using System.Linq;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.ProjectModel;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Tools.Test
{
    public class TargetInstallerTests
    {
        [SkippableTheory]
        [InlineData(8, "net8.0", "net8.0")]
        [InlineData(9, "net9.0", "net9.0")]
        [InlineData(10, "net10.0", "net10.0")]
        [InlineData(11, "net11.0", "net11.0")]
        [InlineData(9, "net8.0;net9.0", "net9.0")]
        [InlineData(11, "net8.0;net11.0", "net11.0")]
        public void TargetInstallationUsesBuiltToolAssets(int sdkMajor, string targetFrameworks, string expectedFramework)
        {
            var startInfo = new ProcessStartInfo(DotNetMuxer.MuxerPathOrDefault())
            {
                UseShellExecute = false,
                RedirectStandardOutput = true
            };
            startInfo.ArgumentList.Add("--list-sdks");
            string sdkVersion;
            using (var process = Process.Start(startInfo))
            {
                Assert.NotNull(process);
                var installedSdks = process.StandardOutput.ReadToEnd();
                process.WaitForExit();
                Assert.Equal(0, process.ExitCode);
                sdkVersion = installedSdks.Split('\n')
                    .Where(line => line.StartsWith($"{sdkMajor}.0.", StringComparison.Ordinal))
                    .Select(line => line.Split(' ')[0])
                    .LastOrDefault();
                Skip.If(
                    string.IsNullOrEmpty(sdkVersion),
                    $".NET SDK {sdkMajor}.0 must be installed to verify this MSBuild host.");
            }

            using (var fileProvider = new TemporaryFileProvider())
            {
                File.WriteAllText(
                    Path.Combine(fileProvider.Root, "global.json"),
                    Newtonsoft.Json.JsonConvert.SerializeObject(new
                    {
                        sdk = new
                        {
                            version = sdkVersion,
                            rollForward = "disable",
                            allowPrerelease = true
                        }
                    }));
                var projectPath = Path.Combine(fileProvider.Root, "test.csproj");
                var frameworkProperty = targetFrameworks.Contains(';') ? "TargetFrameworks" : "TargetFramework";
                File.WriteAllText(
                    projectPath,
                    $"<Project Sdk=\"Microsoft.NET.Sdk.Web\"><PropertyGroup><{frameworkProperty}>{targetFrameworks}</{frameworkProperty}></PropertyGroup></Project>");

                var existingImportPath = Path.Combine(fileProvider.Root, "obj", "test.csproj.codegeneration.targets");
                Directory.CreateDirectory(Path.GetDirectoryName(existingImportPath));
                File.WriteAllText(existingImportPath, "<Project />");

                var installer = new TargetInstaller(new ConsoleLogger());
                installer.EnsureTargetImported(projectPath, "Debug", fileProvider.Root);
                var targetsLocation = Path.GetDirectoryName(typeof(TargetInstaller).Assembly.Location);

                var contextPath = Path.Combine(fileProvider.Root, "context.json");
                startInfo.WorkingDirectory = fileProvider.Root;
                startInfo.RedirectStandardError = true;
                // Do not let the test runner's SDK override the temporary project's global.json.
                startInfo.Environment.Remove("MSBuildSDKsPath");
                startInfo.Environment.Remove("MSBUILD_EXE_PATH");
                startInfo.ArgumentList.Clear();
                foreach (var argument in new[]
                {
                    "msbuild",
                    projectPath,
                    "-t:EvaluateProjectInfoForCodeGeneration",
                    $"-p:CodeGenerationTargetLocation={targetsLocation}",
                    $"-p:OutputFile={contextPath}",
                    "-restore",
                    "-nodeReuse:false"
                })
                {
                    startInfo.ArgumentList.Add(argument);
                }

                using (var process = Process.Start(startInfo))
                {
                    Assert.NotNull(process);
                    var errorOutput = process.StandardError.ReadToEndAsync();
                    var output = process.StandardOutput.ReadToEnd();
                    process.WaitForExit();
                    Assert.True(process.ExitCode == 0, output + Environment.NewLine + errorOutput.GetAwaiter().GetResult());
                }

                var context = Newtonsoft.Json.JsonConvert.DeserializeObject<CommonProjectContext>(
                    File.ReadAllText(contextPath));

                Assert.NotNull(context);
                Assert.Equal(projectPath, context.ProjectFullPath);
                Assert.Equal(expectedFramework, context.TargetFramework);
                Assert.NotEmpty(context.CompilationAssemblies);
            }
        }

        [Fact]
        public void ProjectContextReportsMsBuildDiagnostic()
        {
            using (var fileProvider = new TemporaryFileProvider())
            {
                var projectPath = Path.Combine(fileProvider.Root, "test.csproj");
                File.WriteAllText(projectPath, "<Project>");

                var exception = Assert.Throws<InvalidOperationException>(
                    () => new MsBuildProjectContextBuilder(
                        projectPath, fileProvider.Root, workingDirectory: fileProvider.Root).Build());

                Assert.Contains("MSB4025", exception.Message);
            }
        }

        [Fact]
        public void TargetInstallationReportsProjectEvaluationDiagnostic()
        {
            var workingDirectory = Directory.CreateTempSubdirectory();
            try
            {
                var projectPath = Path.Combine(workingDirectory.FullName, "test.csproj");
                File.WriteAllText(projectPath, "<Project>");

                var installer = new TargetInstaller(new ConsoleLogger());
                var exception = Assert.Throws<InvalidOperationException>(
                    () => installer.EnsureTargetImported(projectPath, "Debug", workingDirectory.FullName));

                Assert.Contains("MSB4025", exception.Message);
            }
            finally
            {
                workingDirectory.Delete(recursive: true);
            }
        }

        [Fact]
        public void TargetInstallationUsesProjectExtensionsPath()
        {
            var workingDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString("N"));
            var projectDirectory = Path.Combine(workingDirectory, "src", "app");
            Directory.CreateDirectory(projectDirectory);

            try
            {
                Directory.CreateDirectory(workingDirectory);
                var projectPath = Path.Combine(projectDirectory, "test.csproj");
                File.WriteAllText(
                    projectPath,
                    "<Project Sdk=\"Microsoft.NET.Sdk\"><PropertyGroup><TargetFramework>net10.0</TargetFramework></PropertyGroup></Project>");
                File.WriteAllText(
                    Path.Combine(workingDirectory, "Directory.Build.props"),
                    "<Project><PropertyGroup><UseArtifactsOutput>true</UseArtifactsOutput><ArtifactsPath>$(MSBuildStartupDirectory)/artifacts</ArtifactsPath></PropertyGroup></Project>");

                var installer = new TargetInstaller(new ConsoleLogger());
                installer.EnsureTargetImported(projectPath, "Debug", workingDirectory);

                var expectedFilePath = Path.Combine(
                    workingDirectory,
                    "artifacts",
                    "obj",
                    "test",
                    "test.csproj.codegeneration.targets");
                Assert.True(File.Exists(expectedFilePath));
                Assert.False(File.Exists(Path.Combine(projectDirectory, "artifacts", "obj", "test", "test.csproj.codegeneration.targets")));

                var targetsLocation = Path.Combine(workingDirectory, "targets");
                var buildDirectory = Path.Combine(targetsLocation, "build");
                Directory.CreateDirectory(buildDirectory);
                var projectContext = System.Security.SecurityElement.Escape(
                    Newtonsoft.Json.JsonConvert.SerializeObject(new { ProjectFullPath = projectPath }));
                File.WriteAllText(
                    Path.Combine(buildDirectory, "microsoft.visualstudio.web.codegeneration.tools.targets"),
                    "<Project><Target Name=\"EvaluateProjectInfoForCodeGeneration\">" +
                    $"<WriteLinesToFile File=\"$(OutputFile)\" Lines=\"{projectContext}\" Overwrite=\"true\" />" +
                    "</Target></Project>");
                var context = new MsBuildProjectContextBuilder(
                    projectPath,
                    targetsLocation,
                    "Debug",
                    workingDirectory).Build();

                Assert.Equal(projectPath, context.ProjectFullPath);
            }
            finally
            {
                Directory.Delete(workingDirectory, recursive: true);
            }
        }
    }
}
