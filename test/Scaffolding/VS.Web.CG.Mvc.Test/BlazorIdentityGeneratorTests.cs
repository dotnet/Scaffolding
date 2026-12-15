// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.DotNet.Scaffolding.Shared.T4Templating;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGeneration.DotNet;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Blazor;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.BlazorIdentity;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class BlazorIdentityGeneratorTests : IDisposable
    {
        private readonly string _projectDirectory = Path.Combine(Path.GetTempPath(), Guid.NewGuid().ToString(), "Blazor.Identity");
        private readonly AdhocWorkspace _workspace = new AdhocWorkspace();

        [Theory]
        [InlineData(null)]
        [InlineData("")]
        [InlineData("Generated")]
        public async Task ValidateAndBuild_UsesProjectDirectoryWhenOutputFolderIsOmitted(string relativeFolderPath)
        {
            var generator = CreateGenerator();

            var model = await generator.ValidateAndBuild(new BlazorIdentityCommandLineModel
            {
                DatabaseProviderString = "sqlite",
                RelativeFolderPath = relativeFolderPath,
                Files = "Shared.ManageLayout"
            });

            Assert.Equal(Path.Combine(_projectDirectory, relativeFolderPath ?? string.Empty), model.BaseOutputPath);
            Assert.True(File.Exists(Path.Combine(_projectDirectory, "Data", $"{model.DbContextName}.cs")));
        }

        [Theory]
        [InlineData("Components/Layout", "Blazor.Identity.Components.Layout.MainLayout")]
        [InlineData("Shared", "Blazor.Identity.Client.Layout.MainLayout")]
        [InlineData(null, "Blazor.Identity.Client.Layout.MainLayout")]
        public async Task ValidateAndBuild_PreservesLayoutSelection(string layoutFolder, string expectedLayout)
        {
            var generator = CreateGenerator();
            if (layoutFolder != null)
            {
                var directory = Path.Combine(_projectDirectory, layoutFolder.Replace('/', Path.DirectorySeparatorChar));
                Directory.CreateDirectory(directory);
                File.WriteAllText(Path.Combine(directory, "MainLayout.razor"),
                    (layoutFolder == "Shared" ? "@namespace Custom.Layouts\n" : string.Empty) +
                    "@inherits LayoutComponentBase\n@Body");
            }

            var clientLayout = Path.Combine(_projectDirectory, "..", "Blazor.Identity.Client", "Layout");
            Directory.CreateDirectory(clientLayout);
            File.WriteAllText(Path.Combine(clientLayout, "MainLayout.razor"), "@inherits LayoutComponentBase\n@Body");

            var model = await generator.ValidateAndBuild(new BlazorIdentityCommandLineModel
            {
                DatabaseProviderString = "sqlite",
                Files = "Shared.ManageLayout"
            });

            Assert.Equal(expectedLayout, model.BlazorLayoutNamespace);
            var output = new TemplateInvoker().InvokeTemplate(new Templates.BlazorIdentity.Shared.ManageLayout { Session = new Dictionary<string, object>() },
                new Dictionary<string, object> { { "Model", model } });
            Assert.Contains($"@layout {expectedLayout}", output);
        }

        [Theory]
        [InlineData("Program.cs", "builder.Services.AddServerSideBlazor();")]
        [InlineData("Startup.cs", "class Startup { void Configure(dynamic app) { app.MapBlazorHub(); } }")]
        public async Task GenerateCode_RejectsClassicHostingBeforeWritingFiles(string fileName, string source)
        {
            var generator = CreateGenerator();
            File.WriteAllText(Path.Combine(_projectDirectory, fileName), source);
            File.WriteAllText(Path.Combine(_projectDirectory, "App.razor"), "<Router />");
            var originalFiles = Directory.GetFiles(_projectDirectory, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllText);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => generator.GenerateCode(new BlazorIdentityCommandLineModel
            {
                DatabaseProviderString = "sqlite"
            }));

            Assert.Contains("Classic Blazor Server", error.Message);
            Assert.Contains("AddRazorComponents and MapRazorComponents", error.Message);
            Assert.Equal(originalFiles.Keys.OrderBy(path => path),
                Directory.GetFiles(_projectDirectory, "*", SearchOption.AllDirectories).OrderBy(path => path));
            foreach (var file in originalFiles)
            {
                Assert.Equal(file.Value, File.ReadAllText(file.Key));
            }
        }

        [Fact]
        public void CodeGenCommand_ReportsFailureWhenGeneratorCannotRun()
        {
            var locator = new Mock<ICodeGeneratorLocator>();
            locator.Setup(value => value.GetCodeGenerator("blazor-identity"))
                .Throws(new InvalidOperationException("Blazor Identity scaffolding requires a Blazor Web App."));
            var logger = new Mock<ILogger>();

            var exitCode = new CodeGenCommand(logger.Object, locator.Object).Execute(new[] { "blazor-identity" });

            Assert.NotEqual(0, exitCode);
            logger.Verify(value => value.LogMessage(
                "Blazor Identity scaffolding requires a Blazor Web App.", LogMessageLevel.Error), Times.Once);
        }

        [Fact]
        public async Task ModifyFilesAsync_SkipsMissingRoutesInOlderBlazorServerProject()
        {
            var generator = CreateGenerator();
            var programPath = Path.Combine(_projectDirectory, "Program.cs");
            const string programText = "class Program { static void Main() { } }";
            File.WriteAllText(programPath, programText);
            var project = _workspace.CurrentSolution.Projects.Single();
            var document = project.AddDocument("Program.cs", SourceText.From(programText), filePath: programPath);
            Assert.True(_workspace.TryApplyChanges(document.Project.Solution));

            await generator.ModifyFilesAsync(new BlazorIdentityModel
            {
                DbContextNamespace = "Blazor.Identity.Data",
                BlazorIdentityNamespace = "Blazor.Identity.Components.Account"
            });

            Assert.False(File.Exists(Path.Combine(_projectDirectory, "Components", "Routes.razor")));
            Assert.Contains("class Program", File.ReadAllText(programPath));
        }

        [Theory]
        [InlineData(null)]
        [InlineData("Generated")]
        [InlineData("Generated.Identity")]
        public async Task GenerateCode_KeepsIdentityFilesInsideOutputDirectory(string relativeFolderPath)
        {
            var generator = CreateGenerator();
            var templateFolder = Path.Combine(_projectDirectory, "Templates", "BlazorIdentity");
            Directory.CreateDirectory(Path.Combine(templateFolder, "Shared"));
            File.WriteAllText(Path.Combine(templateFolder, "Shared", "ManageLayout.tt"), string.Empty);
            File.WriteAllText(Path.Combine(templateFolder, "IdentityRedirectManager.tt"), string.Empty);
            File.WriteAllText(Path.Combine(templateFolder, "Shared", "ManageLayout.razor.js"), "export {}; ");
            var programPath = Path.Combine(_projectDirectory, "Program.cs");
            const string programText = "class Program { static void Main() { } }";
            File.WriteAllText(programPath, programText);
            var project = _workspace.CurrentSolution.Projects.Single();
            var document = project.AddDocument("Program.cs", SourceText.From(programText), filePath: programPath);
            Assert.True(_workspace.TryApplyChanges(document.Project.Solution));

            await generator.GenerateCode(new BlazorIdentityCommandLineModel
            {
                DatabaseProviderString = "sqlite",
                RelativeFolderPath = relativeFolderPath,
                Files = "Shared.ManageLayout;IdentityRedirectManager"
            });

            var outputDirectory = Path.Combine(_projectDirectory, relativeFolderPath ?? string.Empty);
            var accountDirectory = Path.Combine(outputDirectory, "Components", "Account");
            Assert.True(File.Exists(Path.Combine(accountDirectory, "Shared", "ManageLayout.razor")));
            Assert.True(File.Exists(Path.Combine(accountDirectory, "IdentityRedirectManager.cs")));
            Assert.True(File.Exists(Path.Combine(accountDirectory, "Shared", "ManageLayout.razor.js")));
            Assert.True(File.Exists(Path.Combine(outputDirectory, "Scaffolding-README.md")));
        }

        private BlazorIdentityGenerator CreateGenerator()
        {
            var generalTemplates = Path.Combine(_projectDirectory, "Templates", "General");
            Directory.CreateDirectory(generalTemplates);
            File.WriteAllText(Path.Combine(generalTemplates, "IdentityDbContext.tt"), string.Empty);

            _workspace.AddProject(ProjectInfo.Create(
                ProjectId.CreateNewId(), VersionStamp.Default, "Blazor.Identity", "Blazor.Identity", LanguageNames.CSharp,
                filePath: Path.Combine(_projectDirectory, "Blazor.Identity.csproj"),
                compilationOptions: new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary),
                metadataReferences: new[] { MetadataReference.CreateFromFile(typeof(object).Assembly.Location) }));

            var appInfo = new Mock<IApplicationInfo>();
            appInfo.Setup(a => a.ApplicationBasePath).Returns(_projectDirectory);
            var projectContext = new Mock<IProjectContext>();
            projectContext.Setup(p => p.AssemblyName).Returns("Blazor.Identity");
            projectContext.Setup(p => p.ProjectName).Returns("Blazor.Identity");
            projectContext.Setup(p => p.ProjectFullPath).Returns(Path.Combine(_projectDirectory, "Blazor.Identity.csproj"));
            projectContext.Setup(p => p.RootNamespace).Returns("Blazor.Identity");
            var packages = new[]
            {
                EfConstants.AspnetNetCoreIdentityEfPackageName,
                EfConstants.EfToolsPackageName,
                EfConstants.EfPackagesDict[DbProvider.SQLite]
            };
            projectContext.Setup(p => p.PackageDependencies).Returns(packages.Select(name =>
                new DependencyDescription(name, "1.0.0", null, "net11.0", DependencyType.Package, true)));
            var loader = new Mock<ICodeGenAssemblyLoadContext>();
            loader.Setup(l => l.LoadStream(It.IsAny<Stream>(), It.IsAny<Stream>())).Returns(typeof(object).Assembly);

            return new BlazorIdentityGenerator(
                appInfo.Object,
                new ModelTypesLocator(_workspace),
                Mock.Of<ILogger>(),
                DefaultFileSystem.Instance,
                Mock.Of<IFilesLocator>(),
                projectContext.Object,
                Mock.Of<IEntityFrameworkService>(),
                loader.Object,
                _workspace);
        }

        public void Dispose()
        {
            _workspace.Dispose();
            if (Directory.Exists(Path.GetDirectoryName(_projectDirectory)))
            {
                Directory.Delete(Path.GetDirectoryName(_projectDirectory), recursive: true);
            }
        }
    }
}
