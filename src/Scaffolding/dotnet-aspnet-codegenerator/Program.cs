// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Messaging;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.Extensions.Internal;
using Microsoft.Extensions.ProjectModel;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Tools
{
    public class Program
    {
        private static bool _isNoBuild;
        private const string TOOL_NAME = "dotnet-aspnet-codegenerator";
        private const string DESIGN_TOOL_NAME = "dotnet-aspnet-codegenerator-design";
        private const string DESIGN_PACKAGE_NAME = "Microsoft.VisualStudio.Web.CodeGeneration.Design";
        private const string PROJECT_JSON_SUPPORT_VERSION = "1.0.0-preview4-final";
        private static ScaffoldingServer server;

        // Wait time after the 'inside_man' process has exited to process any messages.
        private static readonly int ServerWaitTimeForExit = 3;

        internal bool SkipImportTarget { get; set; }

        private string _codeGenerationTargetsLocation;
        internal string CodeGenerationTargetsLocation
        {
            get
            {
                if (string.IsNullOrEmpty(_codeGenerationTargetsLocation))
                {
                    _codeGenerationTargetsLocation = GetTargetsLocation();
                }

                return _codeGenerationTargetsLocation;
            }
            set
            {
                _codeGenerationTargetsLocation = value;
            }
        }

        private ILogger _logger;
        internal ILogger Logger
        {
            get
            {
                if (_logger == null)
                {
                    _logger = new ConsoleLogger();
                }
                return _logger;
            }
            set
            {
                _logger = value;
            }
        }

        public static int Main(string[] args)
        {
            int exitCode = -1;
            Stopwatch stopWatch = new Stopwatch();
            stopWatch.Start();
            var instance = new Program();
            instance.Logger.LogMessage($"Command Line: {string.Join(" ", args)}", LogMessageLevel.Trace);

            _isNoBuild = ToolCommandLineHelper.IsNoBuild(args);
            try
            {
                DotnetToolDispatcher.EnsureValidDispatchRecipient(ref args);
                instance.SkipImportTarget = false;
                exitCode = instance.Execute(args, _isNoBuild);
            }
            finally
            {
                stopWatch.Stop();
                TimeSpan ts = stopWatch.Elapsed;
                string elapsedTime = string.Format("{0:00}:{1:00}:{2:00}.{3:00}",
                    ts.Hours, ts.Minutes, ts.Seconds,
                    ts.Milliseconds / 10);

                instance.Logger.LogMessage("RunTime " + elapsedTime, LogMessageLevel.Information);
            }

            return exitCode;
        }

        /// <summary>
        /// Steps of execution
        ///    1. Try getting the projectContext for the project
        ///    2. Invoke project dependency command with the first compatible tfm found in the project
        /// </summary>
        internal int Execute(string[] args, bool isNoBuild)
        {
            var app = new ScaffoldingApp(false);
            bool isShowHelp = false;
            app.OnExecute(() =>
            {
                try
                {
                    string project = app.ProjectPath.Value();
                    if (string.IsNullOrEmpty(project))
                    {
                        project = Directory.GetCurrentDirectory();
                    }

                    project = Path.GetFullPath(project);
                    var configuration = app.AppConfiguration.Value() ?? "Debug";

                    isShowHelp = ToolCommandLineHelper.IsHelpArgument(args)
                                                || app.GeneratorArgument == null
                                                || string.IsNullOrEmpty(app.GeneratorArgument.Value);

                    ProjectFileFinder projectFileFinder = new ProjectFileFinder(project);

                    if (isShowHelp)
                    {
                        app.ProjectContext = GetProjectInformation(projectFileFinder.ProjectFilePath, configuration);
                        app.ShowHelp();
                        return 0;
                    }
                    // Invoke the tool from the project's build directory.
                    return BuildAndDispatchDependencyCommand(
                        args,
                        projectFileFinder.ProjectFilePath,
                        app.BuildBasePath.Value(),
                        configuration,
                        isNoBuild,
                        Logger);
                }
                catch (Exception ex)
                {
                    Logger.LogMessage(Resources.GenericErrorMessage, LogMessageLevel.Error);
                    Logger.LogMessage(ex.Message, LogMessageLevel.Error);

                    if (isShowHelp)
                    {
                        app.ShowHelp();
                    }

                    Logger.LogMessage(ex.StackTrace, LogMessageLevel.Trace);
                    if (Logger is ConsoleLogger consoleLogger && !consoleLogger.IsTracing)
                    {
                        Logger.LogMessage(Resources.EnableTracingMessage);
                    }
                    return -1;
                }

            });

            return app.Execute(args);
        }

        private int BuildAndDispatchDependencyCommand(
            string[] args,
            string projectPath,
            string buildBasePath,
            string configuration,
            bool noBuild,
            ILogger logger)
        {
            if (string.IsNullOrEmpty(projectPath))
            {
                throw new ArgumentNullException(nameof(projectPath));
            }
            var context = GetProjectInformation(projectPath, configuration);
            var tfmMoniker = context.TargetFrameworkMoniker;
            var shortFramework = context.TargetFramework;
            var coreWorkerPath = DotnetToolDispatcher.IsNetCoreAppFramework(tfmMoniker)
                ? ResolveCoreWorker(context.CompilationAssemblies, tfmMoniker)
                : null;
            if (!noBuild)
            {
                var result = Build(logger, projectPath, configuration, shortFramework, buildBasePath);
                if (result != 0)
                {
                    return result;
                }
            }

            var depsFile = Path.Combine(Path.GetDirectoryName(context.AssemblyFullPath), context.DepsFile);
            if (coreWorkerPath != null)
            {
                ValidateBuildWorker(context, depsFile, coreWorkerPath);
            }

            // Start server
            var server = StartServer(logger, context);
            try
            {
                var command = CreateDipatchCommand(
                    context,
                    args,
                    buildBasePath,
                    configuration,
                    tfmMoniker,
                    shortFramework,
                    coreWorkerPath,
                    depsFile,
                    server);

                var exitCode = command
                    .OnErrorLine(e => logger.LogMessage(e, LogMessageLevel.Error))
                    .OnOutputLine(e => logger.LogMessage(e, LogMessageLevel.Information))
                    .Execute()
                    .ExitCode;

                return exitCode;
            }
            finally
            {
                server.WaitForExit(TimeSpan.FromSeconds(ServerWaitTimeForExit));
            }
        }

        // Creates a command to execute dotnet-aspnet-codegenerator-design
        private Command CreateDipatchCommand(
            IProjectContext context,
            string[] args,
            string buildBasePath,
            string configuration,
            string tfmMoniker,
            string shortFramework,
            string coreWorkerPath,
            string depsFile,
            ScaffoldingServer server)
        {
            var projectDirectory = Directory.GetParent(context.ProjectFullPath).FullName;

            // Command Resolution Args
            // To invoke dotnet-aspnet-codegenerator-design with the user project's dependency graph,
            // we need to pass in the runtime config and deps file to dotnet for netcore app projects.
            // For projects that target net4x, since the dotnet-aspnet-codegenerator-design.exe is in the project's bin folder
            // and `dotnet build` generates a binding redirect file for it, we can directly invoke the exe from output location.

            var targetDir = Path.GetDirectoryName(context.AssemblyFullPath);
            var runtimeConfigPath = Path.Combine(targetDir, context.RuntimeConfig);
            string dotnetCodeGenInsideManPath = coreWorkerPath;
            if (dotnetCodeGenInsideManPath == null)
            {
                dotnetCodeGenInsideManPath = Path.Combine(Path.GetDirectoryName(context.AssemblyFullPath), DESIGN_TOOL_NAME + ".exe");
                if (!File.Exists(dotnetCodeGenInsideManPath))
                {
                    throw new InvalidOperationException(Resources.AddDesignPackage);
                }
            }

            var dependencyArgs = ToolCommandLineHelper.GetProjectDependencyCommandArgs(
                     args,
                     shortFramework,
                     server.Port.ToString());

            return DotnetToolDispatcher.CreateDispatchCommand(
                    runtimeConfigPath: runtimeConfigPath,
                    depsFile: depsFile,
                    dependencyToolPath: dotnetCodeGenInsideManPath,
                    dispatchArgs: dependencyArgs,
                    tfmMoniker: tfmMoniker,
                    configuration: configuration,
                    projectDirectory: projectDirectory,
                    assemblyFullPath: context.AssemblyFullPath)
                .InWorkingDirectory(projectDirectory);
        }

        private static void ValidateBuildWorker(IProjectContext context, string depsFile, string coreWorkerPath)
        {
            var error = string.Format(Resources.StaleWorkerBuild, depsFile);
            if (!File.Exists(depsFile))
            {
                throw new InvalidOperationException(error);
            }

            JObject deps;
            using (var stream = File.OpenText(depsFile))
            using (var reader = new JsonTextReader(stream))
            {
                try
                {
                    deps = JObject.Load(reader);
                }
                catch (JsonReaderException ex)
                {
                    throw new InvalidOperationException(error, ex);
                }
            }

            var runtimeTarget = (string)(deps["runtimeTarget"] as JObject)?["name"];
            var libraries = runtimeTarget == null ? null : (deps["targets"] as JObject)?[runtimeTarget] as JObject;
            var workerName = DESIGN_TOOL_NAME + ".dll";
            var builtDesign = libraries?.Properties().FirstOrDefault(library =>
                ((library.Value as JObject)?["runtime"] as JObject)?.Properties().Any(asset =>
                    string.Equals(Path.GetFileName(asset.Name), workerName, StringComparison.OrdinalIgnoreCase)) == true);
            var restoredDesign = context.PackageDependencies?.FirstOrDefault(dependency =>
                dependency.Type == DependencyType.Package &&
                string.Equals(dependency.Name, DESIGN_PACKAGE_NAME, StringComparison.OrdinalIgnoreCase));
            var builtWorkerPath = Path.Combine(Path.GetDirectoryName(depsFile), workerName);
            if (builtDesign == null ||
                (restoredDesign != null && !string.Equals(builtDesign.Name, $"{DESIGN_PACKAGE_NAME}/{restoredDesign.Version}",
                    StringComparison.OrdinalIgnoreCase)) ||
                !File.Exists(builtWorkerPath) ||
                !string.Equals(GetWorkerVersion(builtWorkerPath), GetWorkerVersion(coreWorkerPath), StringComparison.Ordinal))
            {
                throw new InvalidOperationException(error);
            }
        }

        internal static string ResolveCoreWorker(IEnumerable<ResolvedReference> references, string tfmMoniker)
        {
            var projectWorker = references
                .FirstOrDefault(reference => string.Equals(Path.GetFileNameWithoutExtension(reference.Name),
                    DESIGN_TOOL_NAME, StringComparison.OrdinalIgnoreCase))?.ResolvedPath;
            if (string.IsNullOrEmpty(projectWorker))
            {
                throw new InvalidOperationException(Resources.AddDesignPackage);
            }

            var version = new FrameworkName(tfmMoniker).Version;
            var framework = $"net{version.Major}.{version.Minor}";
            var workerPath = Path.Combine(AppContext.BaseDirectory, "workers", framework, DESIGN_TOOL_NAME + ".dll");
            if (!File.Exists(workerPath))
            {
                throw new InvalidOperationException(string.Format(Resources.BundledWorkerNotFound, framework));
            }

            var bundledVersion = GetWorkerVersion(workerPath);
            var projectVersion = GetWorkerVersion(projectWorker);
            if (!string.Equals(projectVersion, bundledVersion, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(string.Format(Resources.WorkerVersionMismatch, bundledVersion, projectVersion));
            }

            return workerPath;
        }

        private static string GetWorkerVersion(string path)
        {
            var versionPath = path;
            // Installed tool paths inside the NuGet store can exceed MAX_PATH.
            if (OperatingSystem.IsWindows() && !path.StartsWith(@"\\?\", StringComparison.Ordinal))
            {
                var fullPath = Path.GetFullPath(path);
                versionPath = fullPath.StartsWith(@"\\", StringComparison.Ordinal)
                    ? @"\\?\UNC\" + fullPath.Substring(2)
                    : @"\\?\" + fullPath;
            }

            var version = FileVersionInfo.GetVersionInfo(versionPath).ProductVersion?.Split('+')[0];
            if (string.IsNullOrEmpty(version))
            {
                throw new InvalidOperationException(string.Format(Resources.WorkerVersionNotFound, path));
            }

            return version;
        }

        private IProjectContext GetProjectInformation(string projectPath, string configuration)
        {
            var projectFileFinder = new ProjectFileFinder(projectPath);
            if (projectFileFinder.IsMsBuildProject)
            {
                if (!SkipImportTarget)
                {
                    // First install the target to obj folder so that it imports the one in the tools package.
                    // Here we are taking an assumption that the 'obj' folder is the right place to put the project extension target.
                    // This may not always be true if the user's settings override the default in the csproj.
                    // However, currently restoring the project always creates the obj folder irrespective of the user's settings.

                    new TargetInstaller(_logger)
                        .EnsureTargetImported(
                            Path.GetFileName(projectFileFinder.ProjectFilePath),
                            Path.Combine(Path.GetDirectoryName(projectFileFinder.ProjectFilePath), "obj"));
                }

                return new MsBuildProjectContextBuilder(projectFileFinder.ProjectFilePath, CodeGenerationTargetsLocation, configuration)
                    .Build();
            }

            throw new InvalidOperationException(string.Format(Resources.InvalidMsBuildProjectFile, projectFileFinder.ProjectFilePath));
        }

        private string GetTargetsLocation()
        {
            const string build = "build";
            var assembly = typeof(Program).GetTypeInfo().Assembly;
            var path = Path.GetDirectoryName(assembly.Location);
            // Crawl up from assembly location till we find 'build' directory.
            do
            {
                if (Directory.EnumerateDirectories(path, build, SearchOption.TopDirectoryOnly).Any())
                {
                    return path;
                }

                path = Path.GetDirectoryName(path);
            } while (path != null);

            throw new DirectoryNotFoundException(string.Format(Resources.TargetDirectoryNotFound, build));
        }

        private int Build(ILogger logger, string projectPath, string configuration, string shortFramework, string buildBasePath)
        {

            logger.LogMessage(Resources.BuildingProject);
            var buildResult = DotNetBuildCommandHelper.Build(
                projectPath,
                configuration,
                shortFramework,
                buildBasePath);

            if (buildResult.Result.ExitCode != 0)
            {
                //Build failed.
                // Stop the process here.
                logger.LogMessage(Resources.BuildFailed);
                logger.LogMessage(string.Join(Environment.NewLine, buildResult.StdOut), LogMessageLevel.Error);
                logger.LogMessage(string.Join(Environment.NewLine, buildResult.StdErr), LogMessageLevel.Error);
            }

            return buildResult.Result.ExitCode;
        }

        private ScaffoldingServer StartServer(ILogger logger, IProjectContext projectInformation)
        {
            server = ScaffoldingServer.Listen(logger);
            server.AddHandler(new ProjectInformationMessageHandler(projectInformation, logger));
            server.AddHandler(new FileSystemChangeMessageHandler(logger));
            server.Accept();
            return server;
        }
    }
}
