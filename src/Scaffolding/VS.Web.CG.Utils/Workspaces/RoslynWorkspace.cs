// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.PortableExecutable;
using System.Text;
using System.Threading;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Diagnostics;
using Microsoft.CodeAnalysis.Host.Mef;
using Microsoft.CodeAnalysis.Text;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using PInfo = Microsoft.CodeAnalysis.ProjectInfo;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Utils
{
    public class RoslynWorkspace : Workspace
    {
        private static List<string> ValidExtensions = new List<string>()
        {
            ".dll",
            ".exe"
        };

        private Dictionary<string, AssemblyMetadata> _cache = new Dictionary<string, AssemblyMetadata>();
        private readonly ILogger _logger;
        private readonly AnalyzerAssemblyLoader _analyzerLoader;
        private readonly List<string> _sourceGeneratorFailures = new();

        public RoslynWorkspace(IProjectContext projectInformation,
            string configuration = "debug")
            : this(projectInformation, configuration, logger: null)
        {
        }

        // The logger receives source generator load failures, which Roslyn otherwise hides.
        public RoslynWorkspace(IProjectContext projectInformation,
            string configuration,
            ILogger logger)
            : base(MefHostServices.DefaultHost, "Custom")
        {
            Requires.NotNull(projectInformation, nameof(projectInformation));
            _logger = logger;
            _analyzerLoader = new AnalyzerAssemblyLoader(ReportSourceGeneratorFailure);
            var id = AddProject(projectInformation, configuration);
            // Since we have resolved all references, we can directly use them as MetadataReferences.
            // Trying to get ProjectReferences manually might lead to problems when the projects have circular dependency.
            var projReferenceInformation = projectInformation.ProjectReferenceInformation;

            if (projReferenceInformation != null && projReferenceInformation.Any())
            {
                foreach (var projectReference in projReferenceInformation)
                {
                    AddProject(projectReference, configuration);
                }
            }

            AddMetadataReferences(projectInformation, id);
            AddSourceGeneratorInputs(projectInformation as CommonProjectContext, id);
        }

        // Preprocessor symbols and language version affect both parsing and source generator output.
        private static CSharpParseOptions GetParseOptions(IProjectContext context)
        {
            if (context is not CommonProjectContext commonContext)
            {
                return null;
            }

            var symbols = commonContext.DefineConstants?
                .Split(new[] { ';', ',' }, StringSplitOptions.RemoveEmptyEntries)
                .Select(s => s.Trim())
                .Where(s => s.Length > 0)
                .ToArray();
            var parsed = LanguageVersionFacts.TryParse(commonContext.LangVersion, out var languageVersion);

            if ((symbols is null || symbols.Length == 0) && !parsed)
            {
                return null;
            }

            return new CSharpParseOptions(parsed ? languageVersion : LanguageVersion.Default, preprocessorSymbols: symbols);
        }

        // Run source generators once and add their output to the workspace compilation so generator
        // diagnostics correspond to the same run that produced the scaffolding symbols.
        private void AddSourceGeneratorInputs(CommonProjectContext context, ProjectId id)
        {
            if (context is null)
            {
                return;
            }

            var analyzerReferences = new List<AnalyzerFileReference>();
            if (context.Analyzers != null)
            {
                foreach (var analyzerPath in context.Analyzers.Where(File.Exists))
                {
                    var reference = new AnalyzerFileReference(analyzerPath, _analyzerLoader);
                    reference.AnalyzerLoadFailed += OnAnalyzerLoadFailed;
                    analyzerReferences.Add(reference);
                }
            }

            if (context.AdditionalFiles != null)
            {
                foreach (var file in context.AdditionalFiles.Where(File.Exists))
                {
                    OnAdditionalDocumentAdded(CreateDocumentInfo(id, file));
                }
            }

            if (context.AnalyzerConfigFiles != null)
            {
                foreach (var file in context.AnalyzerConfigFiles.Where(File.Exists))
                {
                    OnAnalyzerConfigDocumentAdded(CreateDocumentInfo(id, file));
                }
            }

            if (analyzerReferences.Count > 0)
            {
                RunSourceGenerators(id, analyzerReferences);
            }
        }

        private void RunSourceGenerators(ProjectId id, IEnumerable<AnalyzerFileReference> analyzerReferences)
        {
            var project = CurrentSolution.GetProject(id);
            var generators = analyzerReferences.SelectMany(r => r.GetGenerators(project.Language)).ToArray();
            ThrowIfSourceGeneratorsFailed();
            if (generators.Length == 0)
            {
                return;
            }

            var compilation = project
                .GetCompilationAsync(CancellationToken.None)
                .GetAwaiter()
                .GetResult();
            var driver = CSharpGeneratorDriver.Create(
                    generators,
                    project.AnalyzerOptions.AdditionalFiles,
                    project.ParseOptions as CSharpParseOptions,
                    project.AnalyzerOptions.AnalyzerConfigOptionsProvider)
                .RunGenerators(compilation);
            var runResult = driver.GetRunResult();

            foreach (var diagnostic in runResult.Diagnostics.Where(d =>
                d.Id == "CS8784" || d.Id == "CS8785" || d.Severity == DiagnosticSeverity.Error))
            {
                ReportSourceGeneratorFailure(diagnostic.ToString());
            }

            ThrowIfSourceGeneratorsFailed();

            foreach (var generatedSource in runResult.Results.SelectMany(result => result.GeneratedSources))
            {
                var loader = TextLoader.From(TextAndVersion.Create(
                    generatedSource.SourceText,
                    VersionStamp.Create(),
                    generatedSource.HintName));
                var document = DocumentInfo.Create(
                    DocumentId.CreateNewId(id),
                    generatedSource.HintName,
                    filePath: generatedSource.HintName,
                    loader: loader);
                OnDocumentAdded(document);
            }
        }

        private void OnAnalyzerLoadFailed(object sender, AnalyzerLoadFailureEventArgs e)
        {
            // Analyzer-only assemblies legitimately contain no generators.
            if (e.ErrorCode == AnalyzerLoadFailureEventArgs.FailureErrorCode.NoAnalyzers)
            {
                return;
            }

            var analyzerPath = (sender as AnalyzerFileReference)?.FullPath;
            var typeName = string.IsNullOrEmpty(e.TypeName) ? string.Empty : $" (type '{e.TypeName}')";
            var detail = e.ErrorCode == AnalyzerLoadFailureEventArgs.FailureErrorCode.ReferencesNewerCompiler
                ? $"It references Roslyn {e.ReferencedCompilerVersion}, but scaffolding uses {typeof(Compilation).Assembly.GetName().Version}."
                : e.Exception?.Message ?? e.Message;
            ReportSourceGeneratorFailure(
                $"Unable to load source generator '{analyzerPath}'{typeName}: {detail}");
        }

        private void ReportSourceGeneratorFailure(string message)
        {
            _sourceGeneratorFailures.Add(message);
            _logger?.LogMessage(message, LogMessageLevel.Error);
        }

        private void ThrowIfSourceGeneratorsFailed()
        {
            if (_sourceGeneratorFailures.Count > 0)
            {
                throw new InvalidOperationException(
                    "Unable to compile the project in memory because source generation failed." + Environment.NewLine +
                    string.Join(Environment.NewLine, _sourceGeneratorFailures.Distinct()));
            }
        }

        private static DocumentInfo CreateDocumentInfo(ProjectId projectId, string file)
        {
            var sourceText = SourceText.From(File.ReadAllText(file), Encoding.UTF8);
            var loader = TextLoader.From(TextAndVersion.Create(sourceText, VersionStamp.Create(), file));
            return DocumentInfo.Create(DocumentId.CreateNewId(projectId), Path.GetFileName(file), filePath: file, loader: loader);
        }

        private ProjectId AddProject(ProjectReferenceInformation referenceInfo, string configuration)
        {
            var fullPath = referenceInfo.FullPath;

            var projectInfo = PInfo.Create(
                ProjectId.CreateNewId(),
                VersionStamp.Create(),
                referenceInfo.ProjectName,
                referenceInfo.AssemblyName,
                LanguageNames.CSharp,
                fullPath);

            OnProjectAdded(projectInfo);
            foreach (var file in referenceInfo.CompilationItems)
            {
                var filePath = Path.IsPathRooted(file)
                    ? file
                    : Path.Combine(Path.GetDirectoryName(fullPath), file);
                AddSourceFile(projectInfo, filePath);
            }

            return projectInfo.Id;
        }

        private ProjectId AddProject(IProjectContext context, string configuration)
        {
            var fullPath = context.ProjectFullPath;

            var projectInfo = PInfo.Create(
                ProjectId.CreateNewId(),
                VersionStamp.Create(),
                context.ProjectName,
                context.AssemblyName,
                LanguageNames.CSharp,
                fullPath,
                parseOptions: GetParseOptions(context));

            OnProjectAdded(projectInfo);
            foreach (var file in context.CompilationItems)
            {
                var filePath = Path.IsPathRooted(file)
                    ? file
                    : Path.Combine(Path.GetDirectoryName(fullPath), file);
                AddSourceFile(projectInfo, filePath);
            }

            if (context.CompilationItems.FirstOrDefault(x => x.EndsWith("GlobalUsings.g.cs")) is null)
            {
                if (!string.IsNullOrEmpty(context.GeneratedImplicitNamespaceImportFile) && !string.IsNullOrEmpty(fullPath))
                {
                    var namespaceImportsFilePath = Path.Combine(Path.GetDirectoryName(fullPath), context.GeneratedImplicitNamespaceImportFile);
                    AddSourceFile(projectInfo, namespaceImportsFilePath);
                }
                // manually add the ImplicitImports.cs file.
                else
                {
                    var binSep = Path.DirectorySeparatorChar + "bin" + Path.DirectorySeparatorChar;
                    var objSep = Path.DirectorySeparatorChar + "obj" + Path.DirectorySeparatorChar;
                    var targetDirectory = context?.TargetDirectory?.Replace(binSep, objSep);
                    var namespaceImportsFilePath = !string.IsNullOrEmpty(targetDirectory) && !string.IsNullOrEmpty(context?.ProjectName)
                        ? Path.Combine(targetDirectory, $"{context.ProjectName}.GlobalUsings.g.cs")
                        : string.Empty;
                    if (!string.IsNullOrEmpty(namespaceImportsFilePath))
                    {
                        AddSourceFile(projectInfo, namespaceImportsFilePath);
                    }
                }
            }

            return projectInfo.Id;
        }

        private void AddSourceFile(PInfo projectInfo, string file)
        {
            if (!File.Exists(file))
            {
                return;
            }

            using (var stream = File.OpenRead(file))
            {
                var sourceText = SourceText.From(stream, Encoding.UTF8);
                var id = DocumentId.CreateNewId(projectInfo.Id);
                var version = VersionStamp.Create();

                var loader = TextLoader.From(TextAndVersion.Create(sourceText, version));
                OnDocumentAdded(DocumentInfo.Create(id, file, filePath: file, loader: loader));
            }
        }

        private void AddMetadataReferences(IProjectContext projectContext, ProjectId id)
        {
            var resolvedReferences = projectContext.CompilationAssemblies;
            //project main itself might have types defined (broke Blazor Web App scenarios)
            if ((projectContext.ProjectCapabilities != null && projectContext.ProjectCapabilities.Contains("DotNetCoreRazor")) ||
                (projectContext.ProjectCapabilities is null && projectContext.IsBlazorWebProject()))
            {
                resolvedReferences = resolvedReferences.Append(new ResolvedReference(projectContext.AssemblyName, projectContext.AssemblyFullPath));
            }

            foreach (var reference in resolvedReferences)
            {
                var metadataRef = GetMetadataReference(reference.ResolvedPath);
                if (metadataRef != null)
                {
                    OnMetadataReferenceAdded(id, metadataRef);
                }
            }
        }

        private MetadataReference GetMetadataReference(string assetPath)
        {
            var extension = Path.GetExtension(assetPath);

            string path = assetPath;
            if (string.IsNullOrEmpty(extension) || !ValidExtensions.Any(e => e.Equals(extension, StringComparison.OrdinalIgnoreCase)))
            {
                foreach (var ext in ValidExtensions)
                {
                    path = assetPath + ext;
                    if (File.Exists(path))
                    {
                        break;
                    }
                }
            }

            AssemblyMetadata assemblyMetadata = null;
            if (!_cache.TryGetValue(path, out assemblyMetadata))
            {
                if (File.Exists(path))
                {
                    using (var stream = File.OpenRead(path))
                    {
                        var moduleMetadata = ModuleMetadata.CreateFromStream(stream, PEStreamOptions.PrefetchMetadata);
                        assemblyMetadata = AssemblyMetadata.Create(moduleMetadata);
                        _cache[path] = assemblyMetadata;
                    }
                }
            }

            return assemblyMetadata?.GetReference();
        }
    }
}
