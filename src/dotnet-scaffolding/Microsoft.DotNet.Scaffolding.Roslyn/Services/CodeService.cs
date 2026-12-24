// Copyright (c) Microsoft Corporation. All rights reserved.
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;
using Microsoft.CodeAnalysis.MSBuild;
using Microsoft.CodeAnalysis.Text;
using Microsoft.DotNet.Scaffolding.Roslyn.Extensions;
using Microsoft.DotNet.Scaffolding.Roslyn.Helpers;
using Microsoft.Extensions.Logging;

namespace Microsoft.DotNet.Scaffolding.Roslyn.Services;
/// <summary>
/// Service that manages Roslyn workspace. It ensures that all projects of interest are loaded in the workspace and are up to date.
///     - If user's input path is project we also always open it since we expect some contracts might
///       want to get access to that project.
///     - all other projects loaded to the workspace only per-request to avoid running DT builds on all
///       full solution. When some caller need to ensure project is loaded (for example ProjectService
///       when it creates a new instance of <see cref="IProject"/>) it should call OpenProjectAsync
///       here and that would ensure project is loaded in the workspace.
/// </summary>
public class CodeService : ICodeService, IDisposable
{
    private readonly ILogger _logger;
    private MSBuildWorkspace? _msBuildWorkspace;
    private AdhocWorkspace? _fallbackWorkspace;
    private IDisposable? _workspaceFailedRegistration;
    private Compilation? _compilation;
    private bool _loadReferencedProjectSources;
    private readonly string _projectPath;
    private bool _initialized;
    private readonly object _initLock = new();

    public CodeService(ILogger logger, string projectPath)
    {
        _logger = logger;
        _projectPath = projectPath;
    }

    private void Initialize()
    {
        lock (_initLock)
        {
            if (_initialized)
            {
                return;
            }

            new MsBuildInitializer(_logger).Initialize();
            _initialized = true;
        }
    }

    private void EnsureInitialized()
    {
        if (!_initialized)
        {
            Initialize();
        }
    }

    /// <inheritdoc />
    public async Task<Workspace?> GetWorkspaceAsync()
    {
        EnsureInitialized();

        // If we already determined the MSBuildWorkspace can't load the project, return the
        // cached fallback workspace so document-based operations and ProjectModifier work.
        if (_fallbackWorkspace is not null)
        {
            return _fallbackWorkspace;
        }

        var msBuildWorkspace = await GetMsBuildWorkspaceAsync();

        // Happy path: MSBuildWorkspace successfully loaded the project.
        if (msBuildWorkspace?.CurrentSolution?.GetProject(_projectPath) is not null)
        {
            return msBuildWorkspace;
        }

        // Fallback: MSBuildWorkspace didn't load the project (e.g., a preview SDK version
        // such as net11.0 where the SDK resolver fails silently). Build an AdhocWorkspace
        // from the SDK's compiler inputs so that GetAllDocumentsAsync, GetDocumentAsync,
        // and ProjectModifier.RunAsync can still read and write files.
        _fallbackWorkspace = await BuildFallbackWorkspaceAsync();
        return (Workspace?)_fallbackWorkspace ?? msBuildWorkspace;
    }

    /// <inheritdoc />
    public bool TryApplyChanges(Solution? solution)
    {
        EnsureInitialized();
        if (solution is null)
        {
            return false;
        }

        // If the fallback workspace is active the solution came from it.
        // AdhocWorkspace.TryApplyChanges updates in-memory state but does not write to disk,
        // so we manually persist any changed documents before delegating.
        if (_fallbackWorkspace is not null)
        {
            var currentSolution = _fallbackWorkspace.CurrentSolution;
            var solutionChanges = solution.GetChanges(currentSolution);
            foreach (var projectChange in solutionChanges.GetProjectChanges())
            {
                foreach (var changedDocId in projectChange.GetChangedDocuments())
                {
                    var newDoc = solution.GetDocument(changedDocId);
                    if (newDoc?.FilePath is not null)
                    {
                        var sourceText = newDoc.GetTextAsync().GetAwaiter().GetResult();
                        File.WriteAllText(newDoc.FilePath, sourceText.ToString(), Encoding.UTF8);
                    }
                }
            }

            return _fallbackWorkspace.TryApplyChanges(solution);
        }

        return _msBuildWorkspace?.TryApplyChanges(solution) == true;
    }

    private async Task<MSBuildWorkspace?> GetMsBuildWorkspaceAsync(bool refresh = false)
    {
        EnsureInitialized();

        if (_msBuildWorkspace is not null && !refresh)
        {
            return _msBuildWorkspace;
        }

        MSBuildWorkspace? workspace = null;
        try
        {
            workspace = MSBuildWorkspace.Create();
            _workspaceFailedRegistration = workspace.RegisterWorkspaceFailedHandler(OnWorkspaceFailed);
            workspace.LoadMetadataForReferencedProjects = !_loadReferencedProjectSources;
            await workspace.OpenProjectAsync(_projectPath);
            _msBuildWorkspace = workspace;
            return _msBuildWorkspace;
        }
        catch (Exception ex)
        {
            _logger.LogDebug("MSBuildWorkspace failed to open project '{ProjectPath}': {Message}", _projectPath, ex.Message);
            _workspaceFailedRegistration?.Dispose();
            _workspaceFailedRegistration = null;
            workspace?.Dispose();
            return null;
        }
    }

    /// <summary>
    /// Builds an <see cref="AdhocWorkspace"/> using the project's compiler inputs.
    /// Used when <see cref="MSBuildWorkspace"/> cannot load the project (e.g., preview SDK
    /// versions such as net11.0).  Document changes are written to disk manually inside
    /// <see cref="TryApplyChanges"/> before the in-memory workspace state is updated.
    /// </summary>
    private async Task<AdhocWorkspace?> BuildFallbackWorkspaceAsync()
    {
        var projectDirectory = Path.GetDirectoryName(Path.GetFullPath(_projectPath));
        if (string.IsNullOrEmpty(projectDirectory) || !Directory.Exists(projectDirectory))
        {
            return null;
        }

        if (!Path.GetExtension(_projectPath).Equals(".csproj", StringComparison.OrdinalIgnoreCase))
        {
            throw new NotSupportedException("The fallback workspace supports C# projects only.");
        }

        // Use the SDK's reference resolution and compiler command line, not assemblies loaded
        // by the scaffolding tool. This preserves targeting-pack/package references, aliases,
        // language options, conditional symbols, and generated implicit global usings.
        using var properties = await RunFallbackMsBuildAsync(["-getProperty:TargetFramework,TargetFrameworks"]);
        var evaluatedProperties = properties.RootElement.GetProperty("Properties");
        var targetFramework = evaluatedProperties.GetProperty("TargetFramework").GetString();
        if (string.IsNullOrEmpty(targetFramework))
        {
            targetFramework = evaluatedProperties.GetProperty("TargetFrameworks").GetString()?
                .Split(';', StringSplitOptions.RemoveEmptyEntries)
                .OrderBy(MSBuildProjectServiceHelper.ParseFrameworkVersion).FirstOrDefault();
        }

        var arguments = new List<string>
        {
            "-target:Compile",
            "-property:DesignTimeBuild=true",
            "-property:BuildProjectReferences=false",
            "-property:SkipCompilerExecution=true",
            "-property:ProvideCommandLineArgs=true",
            "-getItem:CscCommandLineArgs"
        };
        if (!string.IsNullOrEmpty(targetFramework))
        {
            arguments.Add($"-property:TargetFramework={targetFramework}");
        }
        using var inputs = await RunFallbackMsBuildAsync(arguments);
        var compilerArguments = inputs.RootElement.GetProperty("Items").GetProperty("CscCommandLineArgs")
            .EnumerateArray().Select(item => item.GetProperty("Identity").GetString()!).ToArray();
        if (compilerArguments.Length == 0)
        {
            throw new InvalidOperationException($"The project '{_projectPath}' did not provide C# compiler inputs.");
        }

        var commandLine = CSharpCommandLineParser.Default.Parse(compilerArguments, projectDirectory, sdkDirectory: null);
        var diagnostics = commandLine.Errors.Where(diagnostic => diagnostic.Severity == DiagnosticSeverity.Error).ToArray();
        if (diagnostics.Length > 0)
        {
            throw new InvalidOperationException($"Invalid compiler inputs for '{_projectPath}': {string.Join(Environment.NewLine, diagnostics.Select(diagnostic => diagnostic.ToString()))}");
        }

        var references = commandLine.MetadataReferences.Select(reference =>
            MetadataReference.CreateFromFile(Path.GetFullPath(reference.Reference, projectDirectory), reference.Properties)).ToArray();
        var projectInfo = ProjectInfo.Create(
            ProjectId.CreateNewId(),
            VersionStamp.Create(),
            name: Path.GetFileNameWithoutExtension(_projectPath),
            assemblyName: commandLine.CompilationName ?? Path.GetFileNameWithoutExtension(_projectPath),
            language: LanguageNames.CSharp,
            filePath: _projectPath,
            compilationOptions: commandLine.CompilationOptions,
            parseOptions: commandLine.ParseOptions,
            metadataReferences: references);

        var documents = new List<DocumentInfo>();
        foreach (var source in commandLine.SourceFiles)
        {
            var file = source.Path;
            var text = await File.ReadAllTextAsync(file);
            documents.Add(DocumentInfo.Create(
                DocumentId.CreateNewId(projectInfo.Id),
                Path.GetFileName(file),
                filePath: file,
                loader: TextLoader.From(TextAndVersion.Create(
                    SourceText.From(text, Encoding.UTF8),
                    VersionStamp.Create(),
                    file))));
        }

        var workspace = new AdhocWorkspace();
        workspace.AddProject(projectInfo.WithDocuments(documents));
        return workspace;
    }

    private async Task<JsonDocument> RunFallbackMsBuildAsync(IEnumerable<string> arguments)
    {
        // Run under the project's SDK host: the in-process SDK resolver may be precisely
        // why MSBuildWorkspace failed. Match DotnetCliRunner's environment isolation.
        var host = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH");
        if (string.IsNullOrEmpty(host))
        {
            var root = Environment.GetEnvironmentVariable("DOTNET_ROOT");
            host = string.IsNullOrEmpty(root) ? "dotnet" :
                Path.Combine(root, OperatingSystem.IsWindows() ? "dotnet.exe" : "dotnet");
        }
        var startInfo = new ProcessStartInfo(host)
        {
            WorkingDirectory = Path.GetDirectoryName(Path.GetFullPath(_projectPath))!,
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        startInfo.Environment.Remove("MSBuildSDKsPath");
        startInfo.Environment.Remove("MSBuildExtensionsPath");
        startInfo.Environment.Remove("MSBUILD_EXE_PATH");
        startInfo.ArgumentList.Add("msbuild");
        startInfo.ArgumentList.Add(Path.GetFullPath(_projectPath));
        startInfo.ArgumentList.Add("-nologo");
        foreach (var argument in arguments)
        {
            startInfo.ArgumentList.Add(argument);
        }
        using var process = Process.Start(startInfo)
            ?? throw new InvalidOperationException("Unable to start the .NET SDK host.");
        var outputTask = process.StandardOutput.ReadToEndAsync();
        var errorTask = process.StandardError.ReadToEndAsync();
        await process.WaitForExitAsync();
        var output = await outputTask;
        var error = await errorTask;
        if (process.ExitCode != 0)
        {
            throw new InvalidOperationException($"Unable to resolve compiler inputs for '{_projectPath}'.{Environment.NewLine}{output}{error}");
        }
        return JsonDocument.Parse(output);
    }

    public async Task OpenProjectAsync()
    {
        EnsureInitialized();
        if (string.IsNullOrEmpty(_projectPath))
        {
            return;
        }

        var msBuildWorkspace = await GetMsBuildWorkspaceAsync();
        if (msBuildWorkspace is null)
        {
            return;
        }

        Project? project = msBuildWorkspace.CurrentSolution.GetProject(_projectPath);
        if (project is not null)
        {
            return;
        }

        try
        {
            await msBuildWorkspace.OpenProjectAsync(_projectPath).ConfigureAwait(false);
        }
        catch (Exception ex)
        {
            _logger.LogError(ex.ToString());
        }
    }

    private void UnloadWorkspace()
    {
        var msBuildWorkspace = _msBuildWorkspace;
        _msBuildWorkspace = null;
        _compilation = null;
        if (msBuildWorkspace is not null)
        {
            _workspaceFailedRegistration?.Dispose();
            _workspaceFailedRegistration = null;
            msBuildWorkspace.CloseSolution();
            msBuildWorkspace.Dispose();
        }

        _fallbackWorkspace?.Dispose();
        _fallbackWorkspace = null;
    }

    public async Task ReloadWorkspaceAsync()
    {
        EnsureInitialized();
        UnloadWorkspace();

        await GetMsBuildWorkspaceAsync(refresh: true);
    }

    //TODO add a debug option to logging.
    private void OnWorkspaceFailed(WorkspaceDiagnosticEventArgs e)
    {
        var diagnostic = e.Diagnostic!;
    }

    public void Dispose()
    {
        UnloadWorkspace();
    }

    public Task<List<ISymbol>> GetAllClassSymbolsAsync() => GetAllClassSymbolsAsync(includeReferencedProjects: false);

    /// <summary>
    /// Gets source class symbols, optionally including referenced projects but not package or framework types.
    /// </summary>
    public async Task<List<ISymbol>> GetAllClassSymbolsAsync(bool includeReferencedProjects)
    {
        EnsureInitialized();
        if (includeReferencedProjects && !_loadReferencedProjectSources)
        {
            // Reopen metadata-backed references as source so their symbols retain file paths.
            UnloadWorkspace();
            _loadReferencedProjectSources = true;
        }

        if (_compilation is null)
        {
            // Discovery and validation must use the same compilation, including in fallback mode.
            var workspace = await GetWorkspaceAsync();
            var project = workspace?.CurrentSolution.GetProject(_projectPath);
            if (project is not null)
            {
                _compilation = await project.GetCompilationAsync();
            }
        }

        return _compilation is null ? [] : GetClassSymbols(_compilation, includeReferencedProjects);
    }

    internal static List<ISymbol> GetClassSymbols(Compilation compilation, bool includeReferencedProjects)
    {
        List<ISymbol> classSymbols = [];
        var pending = new Queue<Compilation>();
        var visited = new HashSet<Compilation>();
        var symbols = new HashSet<ISymbol>(SymbolEqualityComparer.Default);
        pending.Enqueue(compilation);
        while (pending.Count > 0)
        {
            var current = pending.Dequeue();
            if (!visited.Add(current))
            {
                continue;
            }

            foreach (var tree in current.SyntaxTrees)
            {
                var model = current.GetSemanticModel(tree);
                foreach (var declaration in tree.GetRoot().DescendantNodes().OfType<ClassDeclarationSyntax>())
                {
                    var symbol = model.GetDeclaredSymbol(declaration);
                    if (symbol is not null && !symbol.MetadataName.StartsWith("<") && symbols.Add(symbol))
                    {
                        classSymbols.Add(symbol);
                    }
                }
            }

            if (current == compilation && current.GetEntryPoint(CancellationToken.None)?.ContainingType is ISymbol entryPoint &&
                symbols.Add(entryPoint))
            {
                classSymbols.Add(entryPoint);
            }

            if (includeReferencedProjects)
            {
                foreach (var reference in current.References.OfType<CompilationReference>())
                {
                    pending.Enqueue(reference.Compilation);
                }
            }
        }
        return classSymbols;
    }

    /// <summary>
    /// Gets restored package compile assets and loaded framework assemblies without
    /// requiring MSBuild project evaluation.
    /// </summary>
    private IEnumerable<MetadataReference> GetFallbackMetadataReferences(string projectDirectory)
    {
        var paths = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var assetsPath = Path.Combine(projectDirectory, "obj", "project.assets.json");
        if (File.Exists(assetsPath))
        {
            using var stream = File.OpenRead(assetsPath);
            using var assets = JsonDocument.Parse(stream);
            var root = assets.RootElement;
            if (root.TryGetProperty("targets", out var targets) &&
                root.TryGetProperty("libraries", out var libraries) &&
                root.TryGetProperty("packageFolders", out var packageFolders))
            {
                // RID-specific targets repeat the compile assets of their framework target.
                var target = targets.EnumerateObject()
                    .Where(candidate => !candidate.Name.Contains('/'))
                    .OrderBy(candidate => MSBuildProjectServiceHelper.ParseFrameworkVersion(candidate.Name.Split('-')[0]))
                    .FirstOrDefault();
                if (target.Value.ValueKind == JsonValueKind.Object)
                {
                    foreach (var package in target.Value.EnumerateObject())
                    {
                        if (!libraries.TryGetProperty(package.Name, out var library) ||
                            !library.TryGetProperty("type", out var libraryType) || libraryType.GetString() != "package" ||
                            !library.TryGetProperty("path", out var packagePath) ||
                            !package.Value.TryGetProperty("compile", out var compile))
                        {
                            continue;
                        }

                        foreach (var asset in compile.EnumerateObject())
                        {
                            if (!asset.Name.EndsWith(".dll", StringComparison.OrdinalIgnoreCase))
                            {
                                continue;
                            }

                            var path = packageFolders.EnumerateObject()
                                .Select(folder => Path.Combine(folder.Name, packagePath.GetString()!, asset.Name))
                                .FirstOrDefault(File.Exists);
                            if (path is not null)
                            {
                                paths.TryAdd(Path.GetFileName(path), path);
                            }
                            else
                            {
                                _logger.LogWarning("Fallback compilation reference '{Asset}' for '{ProjectPath}' was not found. Restore the project before scaffolding.",
                                    asset.Name, _projectPath);
                            }
                        }
                    }
                }
                else
                {
                    throw new InvalidDataException($"No framework compile target was found in '{assetsPath}'. Restore the project before scaffolding.");
                }
            }
            else
            {
                throw new InvalidDataException($"Package compile references could not be read from '{assetsPath}'. Restore the project before scaffolding.");
            }
        }
        else
        {
            _logger.LogWarning("No restored package assets were found for fallback compilation of '{ProjectPath}'. Package types may not resolve. Restore the project before scaffolding.",
                _projectPath);
        }

        foreach (var assembly in AppDomain.CurrentDomain.GetAssemblies())
        {
            if (!assembly.IsDynamic && !string.IsNullOrEmpty(assembly.Location))
            {
                paths.TryAdd(Path.GetFileName(assembly.Location), assembly.Location);
            }
        }

        return paths.Values.Select(path => MetadataReference.CreateFromFile(path));
    }

    private static IEnumerable<string> GetSourceFiles(string projectDirectory) =>
        Directory.GetFiles(projectDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(file =>
            {
                var relativePath = Path.GetRelativePath(projectDirectory, file);
                return !relativePath.StartsWith("obj" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase)
                    && !relativePath.StartsWith("bin" + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase);
            });

    public async Task<List<Document>> GetAllDocumentsAsync()
    {
        EnsureInitialized();
        var workspace = await GetWorkspaceAsync();
        var project = workspace?.CurrentSolution?.GetProject(_projectPath);
        if (project is not null)
        {
            return project.Documents.ToList();
        }

        return [];
    }

    public async Task<Document?> GetDocumentAsync(string? documentName)
    {
        EnsureInitialized();
        if (string.IsNullOrWhiteSpace(documentName))
        {
            return null;
        }

        var workspace = await GetWorkspaceAsync();
        var project = workspace?.CurrentSolution?.GetProject(_projectPath);
        if (project is not null)
        {
            return project.Documents.FirstOrDefault(x => x.Name.EndsWith(documentName));
        }

        return null;
    }
}
