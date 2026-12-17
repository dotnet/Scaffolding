// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Concurrent;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text.Json;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.ProjectModel;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Tools.Test
{
    public class TargetInstallerTests
    {
        [Fact]
        public void CustomTargetsImportLoadsProjectContextFromOutsideProject()
        {
            using var files = new TemporaryFileProvider();
            const string projectName = "Test.csproj";
            var projectDirectory = Directory.CreateDirectory(Path.Combine(files.Root, "App")).FullName;
            var projectPath = Path.Combine(projectDirectory, projectName);
            File.WriteAllText(projectPath, """
                <Project Sdk="Microsoft.NET.Sdk">
                  <PropertyGroup>
                    <TargetFramework>net11.0</TargetFramework>
                    <OutputType>Exe</OutputType>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(projectDirectory, "Directory.Build.props"), """
                <Project>
                  <PropertyGroup>
                    <BaseIntermediateOutputPath>custom-intermediate/</BaseIntermediateOutputPath>
                    <MSBuildProjectExtensionsPath>$(BaseIntermediateOutputPath)</MSBuildProjectExtensionsPath>
                  </PropertyGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(projectDirectory, "Program.cs"), "System.Console.WriteLine(\"Test\");");

            Directory.CreateDirectory(Path.Combine(files.Root, "build"));
            files.Add(Path.Combine("build", "microsoft.visualstudio.web.codegeneration.tools.targets"), """
                <Project>
                  <Import Project="$(TestCodeGenerationTargets)" />
                </Project>
                """);
            var metadata = typeof(TargetInstallerTests).Assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
                    .ToDictionary(attribute => attribute.Key, attribute => attribute.Value.Replace('\\', Path.DirectorySeparatorChar));
            var logger = new ConsoleLogger();
            Assert.NotEqual(projectDirectory, Directory.GetCurrentDirectory());
            Assert.True(new TargetInstaller(logger).EnsureTargetImported(projectPath, "Debug", files.Root));
            var importName = $"{projectName}.codegeneration.targets";
            var customDirectory = Path.Combine(projectDirectory, "custom-intermediate");
            Assert.True(File.Exists(Path.Combine(customDirectory, importName)));

            // Point the test fixture at the built task without modifying the tool's packaged layout.
            var contextPath = Path.Combine(files.Root, "context.json");
            var output = new ConcurrentQueue<string>();
            var result = Command.CreateDotNet("msbuild", new[]
                {
                    projectPath, "-restore", "-t:EvaluateProjectInfoForCodeGeneration",
                    $"-p:OutputFile={contextPath}",
                    $"-p:CodeGenerationTargetLocation={files.Root}",
                    $"-p:TestCodeGenerationTargets={metadata["CodeGenerationTargets"]}",
                    $"-p:EvaluateProjectInfoForCodeGenerationAssemblyPath={metadata["ProjectContextWriterAssembly"]}"
                })
                .InWorkingDirectory(files.Root)
                .OnOutputLine(output.Enqueue)
                .OnErrorLine(output.Enqueue)
                .Execute();

            Assert.True(result.ExitCode == 0, string.Join(Environment.NewLine, output));
            Assert.True(File.Exists(Path.Combine(customDirectory, "project.assets.json")));
            using var context = JsonDocument.Parse(File.ReadAllText(contextPath));
            Assert.Contains(context.RootElement.GetProperty("PackageDependencies").EnumerateArray(),
                package => string.Equals(package.GetProperty("Name").GetString(), "Newtonsoft.Json", StringComparison.OrdinalIgnoreCase));
            Assert.False(Directory.Exists(Path.Combine(projectDirectory, "obj")));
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
