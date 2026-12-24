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
        [InlineData("Shared", "Custom.Layouts.MainLayout")]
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
        [InlineData("Hosting/HostingExtensions.cs", "static class HostingExtensions { static void Configure(dynamic services) { services.AddServerSideBlazor(); } }")]
        public async Task GenerateCode_RejectsClassicHostingBeforeWritingFiles(string fileName, string source)
        {
            var generator = CreateGenerator();
            var hostingPath = Path.Combine(_projectDirectory, fileName.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(hostingPath));
            File.WriteAllText(hostingPath, source);
            var project = _workspace.CurrentSolution.Projects.Single();
            var document = project.AddDocument(fileName, SourceText.From(source), filePath: hostingPath);
            Assert.True(_workspace.TryApplyChanges(document.Project.Solution));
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
        public async Task GenerateCode_ExcludedModernHostingDoesNotBypassClassicHostingGuard()
        {
            var generator = CreateGenerator();
            var programPath = Path.Combine(_projectDirectory, "Program.cs");
            const string source = """
                #if CLASSIC_HOSTING
                builder.Services.AddServerSideBlazor();
                #else
                app.MapRazorComponents<App>();
                #endif
                """;
            File.WriteAllText(programPath, source);
            var project = _workspace.CurrentSolution.Projects.Single()
                .WithParseOptions(CSharpParseOptions.Default.WithPreprocessorSymbols("CLASSIC_HOSTING"));
            var document = project.AddDocument("Program.cs", SourceText.From(source), filePath: programPath);
            Assert.True(_workspace.TryApplyChanges(document.Project.Solution));
            var sampleDirectory = Directory.CreateDirectory(Path.Combine(_projectDirectory, "Samples")).FullName;
            File.WriteAllText(Path.Combine(sampleDirectory, "Excluded.cs"), "app.MapRazorComponents<App>();");
            var otherProject = _workspace.AddProject("Sample", LanguageNames.CSharp);
            Assert.True(_workspace.TryApplyChanges(otherProject.AddDocument("Program.cs",
                SourceText.From("app.MapRazorComponents<App>();")).Project.Solution));

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => generator.GenerateCode(new BlazorIdentityCommandLineModel
            {
                DatabaseProviderString = "sqlite"
            }));

            Assert.Contains("Classic Blazor Server", error.Message);
            Assert.False(Directory.Exists(Path.Combine(_projectDirectory, "Data")));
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

        [Theory]
        [InlineData("CustomRouter.razor")]
        [InlineData("CustomRoutes.razor")]
        [InlineData("obj/Routes.razor")]
        [InlineData("bin/Routes.razor")]
        public async Task GenerateCode_RejectsMissingRoutesBeforeWritingFiles(string routerPath)
        {
            var generator = CreateGenerator();
            var routesPath = Path.Combine(_projectDirectory, "Components", "Routes.razor");
            var customRouterPath = Path.Combine(_projectDirectory, "Components", routerPath.Replace('/', Path.DirectorySeparatorChar));
            Directory.CreateDirectory(Path.GetDirectoryName(customRouterPath));
            File.Move(routesPath, customRouterPath);
            var originalFiles = Directory.GetFiles(_projectDirectory, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllText);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => generator.GenerateCode(new BlazorIdentityCommandLineModel
            {
                DatabaseProviderString = "sqlite"
            }));

            Assert.Contains("Unable to locate Routes.razor", error.Message);
            Assert.Contains("AuthorizeRouteView", error.Message);
            Assert.Equal(originalFiles.Keys.OrderBy(path => path),
                Directory.GetFiles(_projectDirectory, "*", SearchOption.AllDirectories).OrderBy(path => path));
            foreach (var file in originalFiles)
            {
                Assert.Equal(file.Value, File.ReadAllText(file.Key));
            }
        }

        [Fact]
        public async Task ValidateAndBuild_AcceptsAlreadyAuthorizedRouterWithoutChangingIt()
        {
            var generator = CreateGenerator();
            var routesPath = Path.Combine(_projectDirectory, "Components", "Routes.razor");
            const string routes = """
                @* <RouteView RouteData="routeData" /> *@
                <Router AppAssembly="typeof(Program).Assembly">
                    <Found Context="routeData">
                        <AuthorizeRouteView RouteData="routeData" />
                        <RouteViewModel />
                    </Found>
                </Router>
                """;
            File.WriteAllText(routesPath, routes);

            await generator.ValidateAndBuild(new BlazorIdentityCommandLineModel
            {
                DatabaseProviderString = "sqlite",
                Files = "Shared.ManageLayout"
            });

            Assert.Equal(routes, File.ReadAllText(routesPath));
        }

        [Theory]
        [InlineData("")]
        [InlineData("<Router><RouteView RouteData=\"routeData\" /></Router>")]
        [InlineData("<Router><RouteView RouteData=\"routeData\" DefaultLayout=\"typeof(CustomLayout)\" /></Router>")]
        [InlineData("@* <AuthorizeRouteView /> *@\n<Router><RouteView RouteData=\"routeData\" /></Router>")]
        public async Task GenerateCode_RejectsUnmodifiableRouterBeforeWritingFiles(string routes)
        {
            var generator = CreateGenerator();
            var routesPath = Path.Combine(_projectDirectory, "Components", "Routes.razor");
            File.WriteAllText(routesPath, routes);
            var originalFiles = Directory.GetFiles(_projectDirectory, "*", SearchOption.AllDirectories)
                .ToDictionary(path => path, File.ReadAllText);

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => generator.GenerateCode(new BlazorIdentityCommandLineModel
            {
                DatabaseProviderString = "sqlite"
            }));

            Assert.Contains("Unable to configure AuthorizeRouteView", error.Message);
            Assert.Equal(originalFiles.Keys.OrderBy(path => path),
                Directory.GetFiles(_projectDirectory, "*", SearchOption.AllDirectories).OrderBy(path => path));
            foreach (var file in originalFiles)
            {
                Assert.Equal(file.Value, File.ReadAllText(file.Key));
            }
        }

        [Fact]
        public async Task GenerateCode_RejectsAmbiguousRoutersBeforeWritingFiles()
        {
            var generator = CreateGenerator();
            var routesPath = Path.Combine(_projectDirectory, "Components", "Routes.razor");
            var routes = File.ReadAllText(routesPath);
            var alternatePath = Path.Combine(_projectDirectory, "Alternate", "Routes.razor");
            Directory.CreateDirectory(Path.GetDirectoryName(alternatePath));
            File.WriteAllText(alternatePath, routes);
            var originalFiles = Directory.GetFiles(_projectDirectory, "*", SearchOption.AllDirectories).OrderBy(path => path).ToArray();

            var error = await Assert.ThrowsAsync<InvalidOperationException>(() => generator.GenerateCode(new BlazorIdentityCommandLineModel
            {
                DatabaseProviderString = "sqlite"
            }));

            Assert.Contains("Multiple Routes.razor files", error.Message);
            Assert.Equal(originalFiles, Directory.GetFiles(_projectDirectory, "*", SearchOption.AllDirectories).OrderBy(path => path).ToArray());
            Assert.Equal(routes, File.ReadAllText(routesPath));
            Assert.Equal(routes, File.ReadAllText(alternatePath));
        }

        [Fact]
        public async Task ModifyFilesAsync_RejectsMissingRoutesBeforeModifyingProgram()
        {
            var generator = CreateGenerator();
            File.Delete(Path.Combine(_projectDirectory, "Components", "Routes.razor"));
            var programPath = Path.Combine(_projectDirectory, "Program.cs");
            const string programText = "class Program { static void Main() { } }";
            File.WriteAllText(programPath, programText);
            var project = _workspace.CurrentSolution.Projects.Single();
            var document = project.AddDocument("Program.cs", SourceText.From(programText), filePath: programPath);
            Assert.True(_workspace.TryApplyChanges(document.Project.Solution));

            await Assert.ThrowsAsync<InvalidOperationException>(() => generator.ModifyFilesAsync(new BlazorIdentityModel
            {
                DbContextNamespace = "Blazor.Identity.Data",
                BlazorIdentityNamespace = "Blazor.Identity.Components.Account"
            }));

            Assert.False(File.Exists(Path.Combine(_projectDirectory, "Components", "Routes.razor")));
            Assert.Equal(programText, File.ReadAllText(programPath));
        }

        [Theory]
        [InlineData(null, false)]
        [InlineData("Generated", false)]
        [InlineData("Generated.Identity", false)]
        [InlineData("Generated", true)]
        [InlineData("Components", false)]
        [InlineData("Components/Generated", false)]
        public async Task GenerateCode_KeepsIdentityFilesInsideOutputDirectory(string relativeFolderPath, bool hasExistingImports)
        {
            relativeFolderPath = relativeFolderPath?.Replace('/', Path.DirectorySeparatorChar);
            var generator = CreateGenerator();
            var templateFolder = Path.Combine(_projectDirectory, "Templates", "BlazorIdentity");
            Directory.CreateDirectory(Path.Combine(templateFolder, "Shared"));
            File.WriteAllText(Path.Combine(templateFolder, "Shared", "ManageLayout.tt"), string.Empty);
            File.WriteAllText(Path.Combine(templateFolder, "IdentityRedirectManager.tt"), string.Empty);
            Directory.CreateDirectory(Path.Combine(templateFolder, "Pages", "Manage"));
            File.WriteAllText(Path.Combine(templateFolder, "Pages", "_Imports.tt"), string.Empty);
            File.WriteAllText(Path.Combine(templateFolder, "Pages", "Manage", "_Imports.tt"), string.Empty);
            File.WriteAllText(Path.Combine(templateFolder, "Shared", "ManageLayout.razor.js"), "export {}; ");
            var programPath = Path.Combine(_projectDirectory, "Program.cs");
            const string programText = "class Program { static void Main() { } }";
            File.WriteAllText(programPath, programText);
            var project = _workspace.CurrentSolution.Projects.Single();
            var document = project.AddDocument("Program.cs", SourceText.From(programText), filePath: programPath);
            Assert.True(_workspace.TryApplyChanges(document.Project.Solution));
            var outputDirectory = Path.Combine(_projectDirectory, relativeFolderPath ?? string.Empty);
            var outputImportsPath = Path.Combine(outputDirectory, "Components", "_Imports.razor");
            const string existingImports = "@using System.Globalization\n";
            if (hasExistingImports)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(outputImportsPath));
                File.WriteAllText(outputImportsPath, existingImports);
            }

            await generator.GenerateCode(new BlazorIdentityCommandLineModel
            {
                DatabaseProviderString = "sqlite",
                RelativeFolderPath = relativeFolderPath,
                Files = "Shared.ManageLayout;IdentityRedirectManager;Pages._Imports;Pages.Manage._Imports"
            });

            var accountDirectory = Path.Combine(outputDirectory, "Components", "Account");
            Assert.True(File.Exists(Path.Combine(accountDirectory, "Shared", "ManageLayout.razor")));
            Assert.True(File.Exists(Path.Combine(accountDirectory, "IdentityRedirectManager.cs")));
            Assert.True(File.Exists(Path.Combine(accountDirectory, "Shared", "ManageLayout.razor.js")));
            Assert.True(File.Exists(Path.Combine(outputDirectory, "Scaffolding-README.md")));
            var inheritsComponentImports = relativeFolderPath == "Components" ||
                relativeFolderPath == Path.Combine("Components", "Generated");
            var componentImports = File.ReadAllText(inheritsComponentImports
                ? Path.Combine(_projectDirectory, "Components", "_Imports.razor")
                : outputImportsPath);
            if (inheritsComponentImports)
            {
                Assert.False(File.Exists(outputImportsPath));
            }
            if (hasExistingImports)
            {
                Assert.Equal(existingImports, componentImports);
            }
            else
            {
                Assert.Contains("@using Microsoft.AspNetCore.Components.Forms", componentImports);
                Assert.Contains("@using Microsoft.AspNetCore.Components.Authorization", componentImports);
            }
            Assert.StartsWith("@namespace Blazor.Identity.Components.Account.Shared" + Environment.NewLine,
                File.ReadAllText(Path.Combine(accountDirectory, "Shared", "ManageLayout.razor")));
            Assert.Contains("namespace Blazor.Identity.Components.Account;",
                File.ReadAllText(Path.Combine(accountDirectory, "IdentityRedirectManager.cs")));
            Assert.StartsWith("@namespace Blazor.Identity.Components.Account.Pages" + Environment.NewLine,
                File.ReadAllText(Path.Combine(accountDirectory, "Pages", "_Imports.razor")));
            Assert.StartsWith("@namespace Blazor.Identity.Components.Account.Pages.Manage" + Environment.NewLine,
                File.ReadAllText(Path.Combine(accountDirectory, "Pages", "Manage", "_Imports.razor")));
            var routes = File.ReadAllText(Path.Combine(_projectDirectory, "Components", "Routes.razor"));
            Assert.Contains("<AuthorizeRouteView", routes);
            Assert.DoesNotContain("<RouteView ", routes);
        }

        private BlazorIdentityGenerator CreateGenerator()
        {
            var generalTemplates = Path.Combine(_projectDirectory, "Templates", "General");
            Directory.CreateDirectory(generalTemplates);
            File.WriteAllText(Path.Combine(generalTemplates, "IdentityDbContext.tt"), string.Empty);
            var componentsDirectory = Directory.CreateDirectory(Path.Combine(_projectDirectory, "Components")).FullName;
            File.WriteAllText(Path.Combine(componentsDirectory, "_Imports.razor"),
                "@using Microsoft.AspNetCore.Components.Forms\n");
            File.WriteAllText(Path.Combine(componentsDirectory, "Routes.razor"), """
                <Router AppAssembly="typeof(Program).Assembly">
                    <Found Context="routeData">
                        <RouteView RouteData="routeData" DefaultLayout="typeof(Layout.MainLayout)" />
                    </Found>
                </Router>
                """);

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
