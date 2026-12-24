// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGeneration.Utils;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore.Test
{
    // https://github.com/dotnet/Scaffolding/issues/3164
    public class RoslynWorkspaceTests : IDisposable
    {
        private const string AdditionalFileGeneratorSource = @"
using System.IO;
using Microsoft.CodeAnalysis;

[Generator]
public class AdditionalFileTypeGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterSourceOutput(context.AdditionalTextsProvider, (spc, file) =>
        {
            var name = Path.GetFileNameWithoutExtension(file.Path);
            spc.AddSource(name + "".g.cs"", ""namespace Generated { public partial class "" + name + "" { public static int Value => 42; } }"");
        });
    }
}";

        // Emits a type only when both the compiler-visible property and the additional file are available.
        private const string PropertyGeneratorSource = @"
using System.IO;
using Microsoft.CodeAnalysis;

[Generator]
public class PropertyTypeGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        var ns = context.AnalyzerConfigOptionsProvider.Select((options, _) =>
            options.GlobalOptions.TryGetValue(""build_property.GeneratedNamespace"", out var value) ? value : null);

        context.RegisterSourceOutput(context.AdditionalTextsProvider.Combine(ns), (spc, pair) =>
        {
            if (string.IsNullOrEmpty(pair.Right))
            {
                return;
            }

            var name = Path.GetFileNameWithoutExtension(pair.Left.Path);
            spc.AddSource(name + "".g.cs"", ""namespace "" + pair.Right + "" { public partial class "" + name + "" { public static int Value => 42; } }"");
        });
    }
}";

        private const string DependencySource = @"
public static class GeneratorDependency
{
    public static string Namespace => ""FromDependency"";
}";

        private const string DependentGeneratorSource = @"
using System.IO;
using Microsoft.CodeAnalysis;

[Generator]
public class DependentTypeGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterSourceOutput(context.AdditionalTextsProvider, (spc, file) => Emit(spc, file));
    }

    private static void Emit(SourceProductionContext spc, AdditionalText file)
    {
        var name = Path.GetFileNameWithoutExtension(file.Path);
        spc.AddSource(name + "".g.cs"", ""namespace "" + GeneratorDependency.Namespace + "" { public partial class "" + name + "" { public static int Value => 42; } }"");
    }
}";

        // Emits a type only when the project defines the NET9_0_OR_GREATER preprocessor symbol.
        private const string SymbolGeneratorSource = @"
using System.Linq;
using Microsoft.CodeAnalysis;

[Generator]
public class SymbolTypeGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterSourceOutput(context.ParseOptionsProvider, (spc, options) =>
        {
            if (options.PreprocessorSymbolNames.Contains(""NET9_0_OR_GREATER""))
            {
                spc.AddSource(""Symbol.g.cs"", ""namespace Symbols { public class GroupId { } }"");
            }
        });
    }
}";

        private const string ThrowingGeneratorSource = @"
using System;
using Microsoft.CodeAnalysis;

[Generator]
public class ThrowingGenerator : IIncrementalGenerator
{
    public void Initialize(IncrementalGeneratorInitializationContext context)
    {
        context.RegisterSourceOutput(context.AdditionalTextsProvider, (spc, file) => throw new InvalidOperationException(""generator exploded""));
    }
}";

        private const string InitializationFailureGeneratorSource = @"
using System;
using Microsoft.CodeAnalysis;

[Generator]
public class InitializationFailureGenerator : ISourceGenerator
{
    public void Initialize(GeneratorInitializationContext context)
    {
        throw new InvalidOperationException(""initialization exploded"");
    }

    public void Execute(GeneratorExecutionContext context) { }
}";

        private const string SequencedGeneratorSource = @"
using System.Threading;
using Microsoft.CodeAnalysis;

[Generator]
public class SequencedGenerator : ISourceGenerator
{
    private static int _run;
    private static readonly DiagnosticDescriptor Warning = new DiagnosticDescriptor(
        ""GEN001"", ""Run marker"", ""Generator run {0}"", ""Test"", DiagnosticSeverity.Warning, true);

    public void Initialize(GeneratorInitializationContext context) { }

    public void Execute(GeneratorExecutionContext context)
    {
        var run = Interlocked.Increment(ref _run);
        context.ReportDiagnostic(Diagnostic.Create(Warning, Location.None, run));
        context.AddSource(""Run.g.cs"", ""namespace Runs { public class Run"" + run + "" { } }"");
    }
}";

        private readonly string _root;
        private readonly List<string> _platformReferences;

        public RoslynWorkspaceTests()
        {
            _root = Path.Combine(Path.GetTempPath(), "RoslynWorkspaceTests", Path.GetRandomFileName());
            Directory.CreateDirectory(_root);
            _platformReferences = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES"))
                .Split(Path.PathSeparator)
                .ToList();
        }

        public void Dispose()
        {
            try
            {
                Directory.Delete(_root, recursive: true);
            }
            catch (UnauthorizedAccessException)
            {
                // Generator assemblies stay loaded for the lifetime of the test process.
            }
        }

        [Fact]
        public async Task CompilationIncludesSourceGeneratorOutput()
        {
            var generatorPath = EmitAssembly("AdditionalFileGenerator", AdditionalFileGeneratorSource, "generator");

            var compilation = await CreateCompilationAsync("Generated.GroupId", new[] { generatorPath });

            Assert.NotNull(compilation.GetTypeByMetadataName("Generated.GroupId"));
            AssertNoErrors(compilation);
        }

        [Fact]
        public async Task CompilationRunsRazorSdkGeneratorsWithoutProjectAssembly()
        {
            var generatorPath = EmitAssembly("RazorGenerator", AdditionalFileGeneratorSource,
                Path.Combine("Sdks", "Microsoft.NET.Sdk.Razor", "source-generators"));

            var compilation = await CreateCompilationAsync("Generated.GroupId", new[] { generatorPath });

            Assert.NotNull(compilation.GetTypeByMetadataName("Generated.GroupId"));
            AssertNoErrors(compilation);
        }

        [Fact]
        public async Task CompilationUsesCompilerVisiblePropertiesFromAnalyzerConfig()
        {
            var generatorPath = EmitAssembly("PropertyGenerator", PropertyGeneratorSource, "generator");
            var globalConfigPath = Path.Combine(_root, "TestProject.GeneratedMSBuildEditorConfig.editorconfig");
            File.WriteAllText(globalConfigPath, "is_global = true" + Environment.NewLine + "build_property.GeneratedNamespace = Contoso.Generated" + Environment.NewLine);

            var withConfig = await CreateCompilationAsync("Contoso.Generated.GroupId", new[] { generatorPath }, new[] { globalConfigPath });
            var withoutConfig = await CreateCompilationAsync("Contoso.Generated.GroupId", new[] { generatorPath });

            Assert.NotNull(withConfig.GetTypeByMetadataName("Contoso.Generated.GroupId"));
            AssertNoErrors(withConfig);
            Assert.Null(withoutConfig.GetTypeByMetadataName("Contoso.Generated.GroupId"));
        }

        [Fact]
        public async Task GeneratorLoadsDependencyRegisteredFromAnotherDirectory()
        {
            var dependencyPath = EmitAssembly("GeneratorDependency", DependencySource, "dependency");
            var generatorPath = EmitAssembly("DependentGenerator", DependentGeneratorSource, "generator", dependencyPath);
            var logger = new RecordingLogger();

            var compilation = await CreateCompilationAsync("FromDependency.GroupId", new[] { generatorPath, dependencyPath }, logger: logger);

            Assert.NotNull(compilation.GetTypeByMetadataName("FromDependency.GroupId"));
            AssertNoErrors(compilation);
            Assert.Empty(logger.Messages);
        }

        [Fact]
        public async Task GeneratorPrefersColocatedDependencyWithSameIdentity()
        {
            var registeredPath = EmitAssembly("GeneratorDependency",
                DependencySource.Replace("FromDependency", "FromAnotherPackage"), "a-other-package");
            var localPath = EmitAssembly("GeneratorDependency", DependencySource, "z-generator");
            Assert.Equal(AssemblyName.GetAssemblyName(localPath).FullName, AssemblyName.GetAssemblyName(registeredPath).FullName);
            var generatorPath = EmitAssembly("DependentGenerator", DependentGeneratorSource, "z-generator", localPath);
            var logger = new RecordingLogger();

            var compilation = await CreateCompilationAsync("FromDependency.GroupId", new[] { registeredPath, generatorPath }, logger: logger);

            Assert.NotNull(compilation.GetTypeByMetadataName("FromDependency.GroupId"));
            Assert.Null(compilation.GetTypeByMetadataName("FromAnotherPackage.GroupId"));
            AssertNoErrors(compilation);
            Assert.Empty(logger.Messages);
        }

        [Fact]
        public async Task GeneratorLoadsColocatedCompilerExtension()
        {
            var dependencyPath = EmitAssembly("Microsoft.CodeAnalysis.OptionalExtension", DependencySource, "generator");
            var generatorPath = EmitAssembly("DependentGenerator", DependentGeneratorSource, "generator", dependencyPath);

            var compilation = await CreateCompilationAsync("FromDependency.GroupId", new[] { generatorPath });

            Assert.NotNull(compilation.GetTypeByMetadataName("FromDependency.GroupId"));
            AssertNoErrors(compilation);
        }

        [Fact]
        public async Task MissingGeneratorDependencyStopsCompilation()
        {
            var dependencyPath = EmitAssembly("GeneratorDependency", DependencySource, "dependency");
            var generatorPath = EmitAssembly("DependentGenerator", DependentGeneratorSource, "generator", dependencyPath);
            File.Delete(dependencyPath);
            var logger = new RecordingLogger();

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateCompilationAsync("FromDependency.GroupId", new[] { generatorPath }, logger: logger));

            Assert.Contains("GeneratorDependency", exception.Message);
            Assert.Contains(logger.Messages, m => m.Level == LogMessageLevel.Error
                && m.Text.Contains(generatorPath)
                && m.Text.Contains("GeneratorDependency"));
        }

        [Fact]
        public async Task CompilationUsesProjectPreprocessorSymbols()
        {
            var generatorPath = EmitAssembly("SymbolGenerator", SymbolGeneratorSource, "generator");

            var withSymbols = await CreateCompilationAsync("Symbols.GroupId", new[] { generatorPath }, defineConstants: "TRACE;DEBUG;NET9_0_OR_GREATER", langVersion: "13.0");
            var withoutSymbols = await CreateCompilationAsync("Symbols.GroupId", new[] { generatorPath });

            Assert.NotNull(withSymbols.GetTypeByMetadataName("Symbols.GroupId"));
            Assert.Equal(LanguageVersion.CSharp13, ((CSharpParseOptions)withSymbols.SyntaxTrees.First().Options).LanguageVersion);
            Assert.Null(withoutSymbols.GetTypeByMetadataName("Symbols.GroupId"));
        }

        [Fact]
        public async Task GeneratorExecutionFailureStopsCompilation()
        {
            var generatorPath = EmitAssembly("ThrowingGenerator", ThrowingGeneratorSource, "generator");
            var logger = new RecordingLogger();

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateCompilationAsync("Unused", new[] { generatorPath }, logger: logger));

            Assert.Contains("CS8785", exception.Message);
            var message = Assert.Single(logger.Messages, m => m.Level == LogMessageLevel.Error);
            Assert.Contains("CS8785", message.Text);
            Assert.Contains("ThrowingGenerator", message.Text);
            Assert.Contains("generator exploded", message.Text);
        }

        [Fact]
        public async Task GeneratorInitializationFailureStopsCompilation()
        {
            var generatorPath = EmitAssembly("InitializationFailureGenerator", InitializationFailureGeneratorSource, "generator");
            var logger = new RecordingLogger();

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateCompilationAsync("Unused", new[] { generatorPath }, logger: logger));

            Assert.Contains("CS8784", exception.Message);
            var message = Assert.Single(logger.Messages, m => m.Level == LogMessageLevel.Error);
            Assert.Contains("CS8784", message.Text);
            Assert.Contains("InitializationFailureGenerator", message.Text);
            Assert.Contains("initialization exploded", message.Text);
        }

        [Fact]
        public async Task GeneratorWarningDoesNotDiscardOutputOrRerunGenerator()
        {
            var generatorPath = EmitAssembly("SequencedGenerator", SequencedGeneratorSource, "generator");

            var compilation = await CreateCompilationAsync("Unused", new[] { generatorPath });

            Assert.NotNull(compilation.GetTypeByMetadataName("Runs.Run1"));
            Assert.Null(compilation.GetTypeByMetadataName("Runs.Run2"));
        }

        [Fact]
        public async Task GeneratorErrorStopsCompilationEvenWhenItEmitsSource()
        {
            var generatorPath = EmitAssembly("SequencedGenerator",
                SequencedGeneratorSource.Replace("DiagnosticSeverity.Warning", "DiagnosticSeverity.Error"), "generator");

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(() =>
                CreateCompilationAsync("Unused", new[] { generatorPath }));

            Assert.Contains("GEN001", exception.Message);
            Assert.Contains("Generator run 1", exception.Message);
        }

        private async Task<Compilation> CreateCompilationAsync(
            string generatedTypeName,
            string[] analyzers,
            string[] analyzerConfigFiles = null,
            ILogger logger = null,
            string defineConstants = null,
            string langVersion = null)
        {
            var projectDirectory = Path.Combine(_root, "project-" + Path.GetRandomFileName());
            Directory.CreateDirectory(projectDirectory);
            var sourcePath = Path.Combine(projectDirectory, "Usage.cs");
            File.WriteAllText(sourcePath, "public class Usage { public static void Main() { } }");
            var additionalFilePath = Path.Combine(projectDirectory, "GroupId.txt");
            File.WriteAllText(additionalFilePath, string.Empty);

            var context = new CommonProjectContext
            {
                ProjectName = "TestProject",
                AssemblyName = "TestProject",
                ProjectFullPath = Path.Combine(projectDirectory, "TestProject.csproj"),
                CompilationItems = new[] { sourcePath },
                CompilationAssemblies = _platformReferences.Select(p => new ResolvedReference(Path.GetFileName(p), p)).ToList(),
                ProjectCapabilities = Array.Empty<string>(),
                Analyzers = analyzers,
                AdditionalFiles = new[] { additionalFilePath },
                AnalyzerConfigFiles = analyzerConfigFiles,
                DefineConstants = defineConstants,
                LangVersion = langVersion,
            };

            var workspace = new RoslynWorkspace(context, "debug", logger);
            return await workspace.CurrentSolution.Projects.Single().GetCompilationAsync();
        }

        private string EmitAssembly(string assemblyName, string source, string directoryName, params string[] additionalReferences)
        {
            var directory = Path.Combine(_root, directoryName);
            Directory.CreateDirectory(directory);
            var outputPath = Path.Combine(directory, assemblyName + ".dll");
            var compilation = CSharpCompilation.Create(
                assemblyName,
                new[] { CSharpSyntaxTree.ParseText(source) },
                _platformReferences
                    .Append(typeof(IIncrementalGenerator).Assembly.Location)
                    .Concat(additionalReferences)
                    .Distinct(StringComparer.OrdinalIgnoreCase)
                    .Select(p => MetadataReference.CreateFromFile(p)),
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            var emitResult = compilation.Emit(outputPath);
            Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
            return outputPath;
        }

        private static void AssertNoErrors(Compilation compilation)
        {
            Assert.Empty(compilation.GetDiagnostics().Where(d => d.Severity == DiagnosticSeverity.Error));
        }

        private sealed class RecordingLogger : ILogger
        {
            public List<(string Text, LogMessageLevel Level)> Messages { get; } = new List<(string Text, LogMessageLevel Level)>();

            public void LogMessage(string message, LogMessageLevel level)
            {
                lock (Messages)
                {
                    Messages.Add((message, level));
                }
            }

            public void LogMessage(string message) => LogMessage(message, LogMessageLevel.Information);
        }
    }
}
