// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.ComponentModel;
using System.IO;
using System.Text;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.Extensions.Internal;
using Newtonsoft.Json;

namespace Microsoft.Extensions.ProjectModel
{
    public class MsBuildProjectContextBuilder
    {
        private string _projectPath;
        private string _targetLocation;
        private string _configuration;
        private string _workingDirectory;

        public MsBuildProjectContextBuilder(
            string projectPath,
            string targetsLocation,
            string configuration = "Debug",
            string workingDirectory = null)
        {
            if (string.IsNullOrEmpty(projectPath))
            {
                throw new ArgumentException(MessageStrings.ProjectPathNotGiven);
            }

            if (string.IsNullOrEmpty(targetsLocation))
            {
                throw new ArgumentException(MessageStrings.TargetLocationNotGiven);
            }

            _configuration = configuration;
            _projectPath = projectPath;
            _targetLocation = targetsLocation;
            _workingDirectory = workingDirectory ?? Directory.GetCurrentDirectory();
        }

        internal static bool IsShortTargetFramework(string targetFramework)
            => !string.IsNullOrWhiteSpace(targetFramework) && targetFramework.IndexOfAny(new[] { ',', '=' }) < 0;

        internal static (string ExtensionsPath, string AssetsFile) EvaluateProjectPaths(string projectPath, string configuration, ILogger logger, string targetFramework = null)
        {
            if (string.IsNullOrEmpty(Path.GetDirectoryName(projectPath)))
            {
                logger.LogMessage("Cannot evaluate intermediate paths without a project directory.", LogMessageLevel.Trace);
                return (string.Empty, string.Empty);
            }

            var args = new List<string> { projectPath, "-nologo", "-getProperty:MSBuildProjectExtensionsPath,ProjectAssetsFile" };
            if (!string.IsNullOrEmpty(configuration))
            {
                args.Add($"-p:Configuration={configuration}");
            }

            if (IsShortTargetFramework(targetFramework))
            {
                args.Add($"-p:TargetFramework={targetFramework}");
            }
            else if (!string.IsNullOrEmpty(targetFramework))
            {
                logger.LogMessage($"Not passing target framework '{targetFramework}' to MSBuild because it is not a short TFM.", LogMessageLevel.Trace);
            }

            var output = new StringBuilder();
            var errors = new StringBuilder();
            try
            {
                var result = Command.CreateDotNet("msbuild", args)
                    .OnOutputLine(line => output.AppendLine(line))
                    .OnErrorLine(line => errors.AppendLine(line))
                    .Execute();
                if (result.ExitCode == 0)
                {
                    return ProjectModelHelper.ResolveProjectPaths(projectPath, output.ToString(), logger);
                }

                logger.LogMessage($"MSBuild could not evaluate intermediate paths for '{projectPath}' (exit code {result.ExitCode}):{Environment.NewLine}{errors}{output}", LogMessageLevel.Trace);
            }
            catch (Win32Exception ex)
            {
                logger.LogMessage($"Could not start MSBuild to evaluate intermediate paths for '{projectPath}': {ex.Message}", LogMessageLevel.Trace);
            }

            return ProjectModelHelper.ResolveProjectPaths(projectPath, null, logger);
        }

        public IProjectContext Build()
        {
            var errors = new List<string>();
            var output = new List<string>();
            var tmpFile = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            var result = Command.CreateDotNet(
                "msbuild",
                new string[]
                {
                    _projectPath,
                    $"/t:EvaluateProjectInfoForCodeGeneration",
                    $"/p:OutputFile={tmpFile};CodeGenerationTargetLocation={_targetLocation};Configuration={_configuration}",
                    "-restore"
                })
                .InWorkingDirectory(_workingDirectory)
                .OnErrorLine(e => errors.Add(e))
                .OnOutputLine(o => output.Add(o))
                .Execute();

            if (result.ExitCode != 0)
            {
                throw CreateProjectContextCreationFailedException(_projectPath, errors);
            }
            try
            {
                var info = File.ReadAllText(tmpFile);

                var buildContext = JsonConvert.DeserializeObject<CommonProjectContext>(info);

                return buildContext;
            }
            catch (Exception ex)
            {
                throw new InvalidOperationException("Failed to read the BuildContext information.", ex);
            }
        }

        private Exception CreateProjectContextCreationFailedException(string _projectPath, List<string> errors)
        {
            var errorMsg = $"Failed to get Project Context for {_projectPath}.";
            if (errors != null)
            {
                errorMsg += $"{Environment.NewLine} {string.Join(Environment.NewLine, errors)} ";
            }

            return new InvalidOperationException(errorMsg);
        }
    }
}
