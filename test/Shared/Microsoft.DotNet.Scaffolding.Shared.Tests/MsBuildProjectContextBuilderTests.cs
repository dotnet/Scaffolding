// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using Microsoft.Extensions.ProjectModel;
using Moq;
using Xunit;

namespace Microsoft.DotNet.Scaffolding.Shared.Tests;

public class MsBuildProjectContextBuilderTests
{
    [Fact]
    public void BuildIncludesMsBuildDiagnosticInException()
    {
        var directory = Directory.CreateTempSubdirectory();
        try
        {
            var projectPath = Path.Combine(directory.FullName, "Diagnostic.proj");
            File.WriteAllText(projectPath, """
                <Project>
                  <Target Name="Restore" />
                  <Target Name="EvaluateProjectInfoForCodeGeneration">
                    <Error Code="SCAF0001" Text="Project evaluation failed." />
                  </Target>
                </Project>
                """);

            var builder = new MsBuildProjectContextBuilder(projectPath, directory.FullName);

            var exception = Assert.Throws<InvalidOperationException>(() => builder.Build());

            Assert.Contains(projectPath, exception.Message);
            Assert.Contains("error SCAF0001: Project evaluation failed.", exception.Message);
        }
        finally
        {
            directory.Delete(recursive: true);
        }
    }

    [Fact]
    public void BuildTracesMsBuildOutputOnSuccess()
    {
        var directory = Directory.CreateTempSubdirectory();
        var outputPathFile = Path.Combine(directory.FullName, "output-path.txt");
        try
        {
            var projectPath = Path.Combine(directory.FullName, "Diagnostic.proj");
            File.WriteAllText(projectPath, """
                <Project>
                  <Target Name="Restore" />
                  <Target Name="EvaluateProjectInfoForCodeGeneration">
                    <Message Text="Project evaluation ran." Importance="high" />
                    <WriteLinesToFile File="$(MSBuildProjectDirectory)/output-path.txt" Lines="$(OutputFile)" />
                    <WriteLinesToFile File="$(OutputFile)" Lines='{ "ProjectName": "Diagnostic" }' />
                  </Target>
                </Project>
                """);
            var logger = new Mock<ILogger>();
            var builder = new MsBuildProjectContextBuilder(projectPath, directory.FullName);

            var projectContext = builder.Build(logger.Object);

            Assert.Equal("Diagnostic", projectContext.ProjectName);
            logger.Verify(l => l.LogMessage(It.Is<string>(line => line.Trim() == "Project evaluation ran."), LogMessageLevel.Trace));
        }
        finally
        {
            if (File.Exists(outputPathFile))
            {
                File.Delete(File.ReadAllText(outputPathFile).Trim());
            }

            directory.Delete(recursive: true);
        }
    }
}
