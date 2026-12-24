// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.Loader;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGeneration.DotNet;
using Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Blazor;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.BlazorIdentity;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class BlazorIdentityGeneratorTests
    {
        [Fact]
        public void ResolveDocumentToModifyPrefersTargetProject()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "StandardWeb");
            var shared = AddProject(workspace, fileProvider.Root, "StandardWeb.Shared");
            var targetRoutes = AddFile(target, "Components", "Routes.razor");
            var targetNavMenuCss = AddFile(target, "Components", "Layout", "NavMenu.razor.css");
            AddFile(shared, "Routes.razor");
            AddFile(shared, "Layout", "NavMenu.razor.css");
            var projectReferences = CreateProjectReferences(shared);
            target = workspace.CurrentSolution.GetProject(target.Id);

            var routesResult = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "Routes.razor",
                new DefaultFileSystem(),
                projectReferences,
                new[] { shared.FilePath },
                required: true);
            var navMenuCssResult = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "NavMenu.razor.css",
                new DefaultFileSystem(),
                projectReferences,
                new[] { shared.FilePath },
                required: false);

            Assert.Equal(targetRoutes, routesResult.Name);
            Assert.Equal(targetNavMenuCss, navMenuCssResult.Name);
        }

        [Fact]
        public void ResolveDocumentToModifyRejectsDirectlyReferencedSharedProject()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "MauiApp.Web");
            var shared = AddProject(workspace, fileProvider.Root, "MauiApp.Shared");
            AddFile(shared, "Routes.razor");
            var sharedNavMenuCss = AddFile(shared, "Layout", "NavMenu.razor.css");
            var projectReferences = CreateProjectReferences(shared);
            target = workspace.CurrentSolution.GetProject(target.Id);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    projectReferences,
                    new[] { Path.GetRelativePath(Path.GetDirectoryName(target.FilePath), shared.FilePath) },
                    required: true));
            var navMenuCssResult = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "NavMenu.razor.css",
                new DefaultFileSystem(),
                projectReferences,
                new[] { Path.GetRelativePath(Path.GetDirectoryName(target.FilePath), shared.FilePath) },
                required: false);

            Assert.Contains("not currently supported", exception.Message);
            Assert.Contains(shared.FilePath, exception.Message);
            Assert.Contains(target.FilePath, exception.Message);
            Assert.Contains("No files were generated", exception.Message);
            Assert.Null(navMenuCssResult);
            Assert.True(File.Exists(sharedNavMenuCss));
        }

        [Fact]
        public void ResolveDocumentToModifyRejectsNestedReferencedProject()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "MauiApp.Web");
            var shared = AddProject(workspace, Path.GetDirectoryName(target.FilePath), "MauiApp.Shared");
            var sharedRoutes = AddFile(shared, "Routes.razor");
            var sharedNavMenuCss = AddFile(shared, "Layout", "NavMenu.razor.css");
            var projectReferences = CreateProjectReferences(shared);
            target = workspace.CurrentSolution.GetProject(target.Id);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    projectReferences,
                    new[] { shared.FilePath },
                    required: true));

            Assert.Contains("not currently supported", exception.Message);
            Assert.Contains(shared.FilePath, exception.Message);
            Assert.Contains(target.FilePath, exception.Message);
            Assert.Contains("No files were generated", exception.Message);
            Assert.Null(BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "NavMenu.razor.css",
                new DefaultFileSystem(),
                projectReferences,
                new[] { shared.FilePath },
                required: false));
            Assert.True(File.Exists(sharedRoutes));
            Assert.True(File.Exists(sharedNavMenuCss));
        }

        [Fact]
        public void ResolveDocumentToModifyRejectsNestedRoutesIncludedByTargetAndReference()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "MauiApp.Web");
            var shared = AddProject(workspace, Path.GetDirectoryName(target.FilePath), "MauiApp.Shared");
            var sharedRoutes = AddFile(shared, "Routes.razor");
            var projectReferences = CreateProjectReferences(shared);
            projectReferences[0].RazorComponentItems = new List<string> { "Routes.razor" };
            target = workspace.CurrentSolution.GetProject(target.Id);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    projectReferences,
                    new[] { shared.FilePath },
                    required: true,
                    targetRazorComponentItems: new List<string> { Path.Combine("MauiApp.Shared", "Routes.razor") }));

            Assert.Contains("not currently supported", exception.Message);
            Assert.Contains(shared.FilePath, exception.Message);
            Assert.Contains(target.FilePath, exception.Message);
            Assert.Equal("<Router />", File.ReadAllText(sharedRoutes));
        }

        [Fact]
        public void ResolveDocumentToModifyRejectsLinkedRoutesIncludedByTargetAndReference()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "MauiApp.Web");
            var shared = AddProject(workspace, fileProvider.Root, "MauiApp.Shared");
            var sharedRoutes = AddFile(shared, "Routes.razor");
            var projectReferences = CreateProjectReferences(shared);
            projectReferences[0].RazorComponentItems = new List<string> { "Routes.razor" };
            target = workspace.CurrentSolution.GetProject(target.Id);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    projectReferences,
                    new[] { shared.FilePath },
                    required: true,
                    targetRazorComponentItems: new List<string>
                    {
                        Path.GetRelativePath(Path.GetDirectoryName(target.FilePath), sharedRoutes)
                    }));

            Assert.Contains("not currently supported", exception.Message);
            Assert.Contains(shared.FilePath, exception.Message);
            Assert.Equal("<Router />", File.ReadAllText(sharedRoutes));
        }

        [Fact]
        public void ResolveDocumentToModifySkipsOptionalFileIncludedByTargetAndReference()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "MauiApp.Web");
            var shared = AddProject(workspace, Path.GetDirectoryName(target.FilePath), "MauiApp.Shared");
            var sharedNavMenuCss = AddFile(shared, "Layout", "NavMenu.razor.css");
            var projectReferences = CreateProjectReferences(shared);
            projectReferences[0].ScopedCssItems = new List<string> { Path.Combine("Layout", "NavMenu.razor.css") };
            target = workspace.CurrentSolution.GetProject(target.Id);
            var logger = new Mock<ILogger>();

            var result = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "NavMenu.razor.css",
                new DefaultFileSystem(),
                projectReferences,
                new[] { shared.FilePath },
                required: false,
                targetScopedCssItems: new List<string> { Path.Combine("MauiApp.Shared", "Layout", "NavMenu.razor.css") },
                logger: logger.Object);

            Assert.Null(result);
            logger.Verify(l => l.LogMessage(
                It.Is<string>(message => message.Contains("also included by directly referenced project") &&
                    message.Contains(sharedNavMenuCss) && message.Contains(shared.FilePath)),
                LogMessageLevel.Warning), Times.Once);
        }

        [Fact]
        public void ResolveDocumentToModifySkipsProjectAnchoredFileIncludedByReference()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var reference = AddProject(workspace, fileProvider.Root, "Shared");
            var app = AddFile(target, "Components", "App.razor");
            var projectReferences = CreateProjectReferences(reference);
            projectReferences[0].RazorComponentItems = new List<string>
            {
                Path.GetRelativePath(Path.GetDirectoryName(reference.FilePath), app)
            };
            target = workspace.CurrentSolution.GetProject(target.Id);
            var logger = new Mock<ILogger>();

            var result = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "Components\\App.razor",
                new DefaultFileSystem(),
                projectReferences,
                new[] { reference.FilePath },
                required: false,
                targetRazorComponentItems: new[] { app },
                logger: logger.Object);

            Assert.Null(result);
            logger.Verify(l => l.LogMessage(
                It.Is<string>(message => message.Contains("also included by directly referenced project") &&
                    message.Contains(app) && message.Contains(reference.FilePath)),
                LogMessageLevel.Warning), Times.Once);
        }

        [Fact]
        public void ResolveDocumentToModifyAcceptsTargetRoutesWhenReferenceHasSeparateRoutes()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var shared = AddProject(workspace, Path.GetDirectoryName(target.FilePath), "Shared");
            var targetRoutes = AddFile(target, "Components", "Routes.razor");
            AddFile(shared, "Routes.razor");
            var projectReferences = CreateProjectReferences(shared);
            projectReferences[0].RazorComponentItems = new List<string> { "Routes.razor" };
            target = workspace.CurrentSolution.GetProject(target.Id);

            var result = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "Routes.razor",
                new DefaultFileSystem(),
                projectReferences,
                new[] { shared.FilePath },
                required: true,
                targetRazorComponentItems: new List<string> { Path.Combine("Components", "Routes.razor") });

            Assert.Equal(targetRoutes, result.Name);
        }

        [Fact]
        public void ResolveDocumentToModifyIgnoresNestedProjectThatIsNotDirectlyReferenced()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var nested = AddProject(workspace, Path.GetDirectoryName(target.FilePath), "Nested");
            AddFile(nested, "Routes.razor");
            target = workspace.CurrentSolution.GetProject(target.Id);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    CreateProjectReferences(nested),
                    Array.Empty<string>(),
                    required: true));

            Assert.Contains("Could not find", exception.Message);
            Assert.Contains("No files were generated.", exception.Message);
        }

        [Fact]
        public void ResolveDocumentToModifyDoesNotTreatAppRoutesAsRoutes()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var shared = AddProject(workspace, fileProvider.Root, "Shared");
            AddFile(target, "Components", "AppRoutes.razor");
            AddFile(shared, "Routes.razor");
            target = workspace.CurrentSolution.GetProject(target.Id);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    CreateProjectReferences(shared),
                    new[] { shared.FilePath },
                    required: true));

            Assert.Contains("not currently supported", exception.Message);
            Assert.Contains(shared.FilePath, exception.Message);
        }

        [Fact]
        public void ResolveDocumentToModifySelectsExactRoutesName()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            AddFile(target, "Components", "AppRoutes.razor");
            var routes = AddFile(target, "Components", "Routes.razor");

            var result = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "Routes.razor",
                new DefaultFileSystem(),
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>(),
                required: true);

            Assert.Equal(routes, result.Name);
        }

        [Fact]
        public void ResolveDocumentToModifyMatchesNavMenuCssExactly()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            AddFile(target, "Components", "OtherNavMenu.razor.css");

            Assert.Null(BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "NavMenu.razor.css",
                new DefaultFileSystem(),
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>(),
                required: false));

            var navMenuCss = AddFile(target, "Components", "NavMenu.razor.css");
            var result = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "NavMenu.razor.css",
                new DefaultFileSystem(),
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>(),
                required: false);

            Assert.Equal(navMenuCss, result.Name);
        }

        [Theory]
        [InlineData("obj")]
        [InlineData("bin")]
        [InlineData("OBJ")]
        public void ResolveDocumentToModifyIgnoresBuildDirectories(string directory)
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            AddFile(target, directory, "Routes.razor");
            AddFile(target, "Components", directory, "Routes.razor");
            AddFile(target, directory, "NavMenu.razor.css");

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    Array.Empty<ProjectReferenceInformation>(),
                    Array.Empty<string>(),
                    required: true));

            Assert.Contains("Could not find", exception.Message);
            Assert.Contains("No files were generated.", exception.Message);
            Assert.Null(BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "NavMenu.razor.css",
                new DefaultFileSystem(),
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>(),
                required: false));
        }

        [Fact]
        public void ResolveDocumentToModifyRejectsDuplicateTargetFiles()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var first = AddFile(target, "Components", "Routes.razor");
            var second = AddFile(target, "Other", "Routes.razor");

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    Array.Empty<ProjectReferenceInformation>(),
                    Array.Empty<string>(),
                    required: true));

            Assert.Contains("Multiple files", exception.Message);
            Assert.Contains(first, exception.Message);
            Assert.Contains(second, exception.Message);
            Assert.Contains(target.FilePath, exception.Message);
            Assert.Contains("No files were generated.", exception.Message);
        }

        [Fact]
        public void ResolveDocumentToModifySkipsDuplicateOptionalFilesWithWarning()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var first = AddFile(target, "Components", "NavMenu.razor.css");
            var second = AddFile(target, "Other", "NavMenu.razor.css");
            var logger = new Mock<ILogger>();

            var result = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "NavMenu.razor.css",
                new DefaultFileSystem(),
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>(),
                required: false,
                targetScopedCssItems: new[] { first, second },
                logger: logger.Object);

            Assert.Null(result);
            logger.Verify(l => l.LogMessage(
                It.Is<string>(message => message.Contains("Skipping the optional") &&
                    message.Contains(first) && message.Contains(second)),
                LogMessageLevel.Warning), Times.Once);
        }

        [Fact]
        public void ResolveDocumentToModifyIgnoresExcludedScopedCssDuplicate()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var included = AddFile(target, "Components", "Layout", "NavMenu.razor.css");
            AddFile(target, "Samples", "NavMenu.razor.css");

            var result = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "NavMenu.razor.css",
                new DefaultFileSystem(),
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>(),
                required: false,
                targetScopedCssItems: new[] { Path.Combine("Components", "Layout", "NavMenu.razor.css") });

            Assert.Equal(included, result.Name);
        }

        [Fact]
        public void ResolveDocumentToModifyReportsMissingWhenOnlyRoutesIsExcluded()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var excluded = AddFile(target, "Samples", "Routes.razor");

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    Array.Empty<ProjectReferenceInformation>(),
                    Array.Empty<string>(),
                    required: true,
                    targetRazorComponentItems: new List<string>()));

            Assert.Contains("Could not find", exception.Message);
            Assert.Contains("No files were generated.", exception.Message);
            Assert.Equal("<Router />", File.ReadAllText(excluded));
        }

        [Fact]
        public void ResolveDocumentToModifyFallsBackToFolderLookupWhenMetadataIsMissing()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var routes = AddFile(target, "Components", "Routes.razor");
            var logger = new Mock<ILogger>();

            var result = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "Routes.razor",
                new DefaultFileSystem(),
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>(),
                required: true,
                logger: logger.Object);

            Assert.Equal(routes, result.Name);
            logger.Verify(l => l.LogMessage(
                It.Is<string>(message => message.Contains("metadata is unavailable") &&
                    message.Contains(target.FilePath) && message.Contains("Routes.razor")),
                LogMessageLevel.Warning), Times.Once);
        }

        [Fact]
        public void ResolveDocumentToModifyUsesEvaluatedItemsForDirectReference()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var shared = AddProject(workspace, fileProvider.Root, "Shared");
            AddFile(shared, "Samples", "Routes.razor");
            var projectReferences = CreateProjectReferences(shared);
            projectReferences[0].RazorComponentItems = new List<string>();
            target = workspace.CurrentSolution.GetProject(target.Id);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    projectReferences,
                    new[] { shared.FilePath },
                    required: true,
                    targetRazorComponentItems: new List<string>()));

            Assert.Contains("Could not find", exception.Message);
            Assert.DoesNotContain(shared.FilePath, exception.Message);
        }

        [Theory]
        [InlineData("Components\\_Imports.razor", "_Imports.razor", false)]
        [InlineData("Components\\_Imports.razor", "_Imports.razor", true)]
        [InlineData("Components\\App.razor", "App.razor", false)]
        [InlineData("Components\\App.razor", "App.razor", true)]
        public void ResolveDocumentToModifyPreservesConfiguredRelativePath(
            string fileName, string baseName, bool useEvaluatedItems)
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var nested = AddFile(target, "Samples", "Components", baseName);
            var expected = AddFile(target, "Components", baseName);
            var logger = new Mock<ILogger>();

            var result = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                fileName,
                new DefaultFileSystem(),
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>(),
                required: false,
                targetRazorComponentItems: useEvaluatedItems ? new[] { nested, expected } : null,
                logger: logger.Object);

            Assert.Equal(expected, result.Name);
            logger.Verify(l => l.LogMessage(It.IsAny<string>(), LogMessageLevel.Warning),
                useEvaluatedItems ? Times.Never() : Times.Once());
        }

        [Fact]
        public void ResolveDocumentToModifyMatchesNamesIgnoringCase()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var routes = AddFile(target, "Components", "rOuTeS.razor");

            var result = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "Routes.razor",
                new DefaultFileSystem(),
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>(),
                required: true);

            Assert.Equal(routes, result.Name);
        }

        [Fact]
        public async Task GenerateCodeFailsBeforeWritingFilesWhenRoutesIsInSharedProject()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "MauiApp.Web");
            var shared = AddProject(workspace, fileProvider.Root, "MauiApp.Shared");
            Assert.True(workspace.TryApplyChanges(workspace.CurrentSolution
                .WithProjectCompilationOptions(target.Id, new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary))
                .AddMetadataReference(target.Id, MetadataReference.CreateFromFile(typeof(object).Assembly.Location))));
            var webDirectory = Path.GetDirectoryName(target.FilePath);
            AddFileWithContents(target, "var builder = WebApplication.CreateBuilder(args);", "Program.cs");
            AddFileWithContents(target, "{ \"AllowedHosts\": \"*\" }", "appsettings.json");
            // Marker templates in the user-override folder let ValidateAndBuild render the precompiled
            // ApplicationUser and DbContext templates, so the old order would write files here.
            AddFileWithContents(target, string.Empty, "Templates", "General", "IdentityApplicationUser.tt");
            AddFileWithContents(target, string.Empty, "Templates", "General", "IdentityDbContext.tt");
            AddFile(shared, "Routes.razor");
            AddFile(shared, "Layout", "NavMenu.razor.css");
            var filesBefore = SnapshotFiles(fileProvider.Root);

            var projectContext = new Mock<IProjectContext>();
            projectContext.SetupGet(p => p.AssemblyName).Returns(target.AssemblyName);
            projectContext.SetupGet(p => p.ProjectName).Returns(target.Name);
            projectContext.SetupGet(p => p.RootNamespace).Returns(target.Name);
            projectContext.SetupGet(p => p.ProjectFullPath).Returns(target.FilePath);
            projectContext.SetupGet(p => p.ProjectReferences).Returns(new[] { shared.FilePath });
            projectContext.SetupGet(p => p.ProjectReferenceInformation).Returns(CreateProjectReferences(shared));
            projectContext.SetupGet(p => p.PackageDependencies).Returns(new[]
            {
                CreatePackage(EfConstants.AspnetNetCoreIdentityEfPackageName),
                CreatePackage(EfConstants.EfToolsPackageName),
                CreatePackage(EfConstants.SqlitePackageName),
            });
            var applicationInfo = new Mock<IApplicationInfo>();
            applicationInfo.SetupGet(a => a.ApplicationBasePath).Returns(webDirectory);

            var loadContext = new AssemblyLoadContext(nameof(GenerateCodeFailsBeforeWritingFilesWhenRoutesIsInSharedProject), isCollectible: true);
            var loader = new Mock<ICodeGenAssemblyLoadContext>();
            loader.Setup(l => l.LoadStream(It.IsAny<Stream>(), It.IsAny<Stream>()))
                .Returns((Stream assembly, Stream _) => loadContext.LoadFromStream(assembly));

            var generator = new BlazorIdentityGenerator(
                applicationInfo.Object,
                Mock.Of<IModelTypesLocator>(),
                Mock.Of<ILogger>(),
                new DefaultFileSystem(),
                Mock.Of<IFilesLocator>(),
                projectContext.Object,
                Mock.Of<IEntityFrameworkService>(),
                loader.Object,
                workspace);

            try
            {
                var exception = await Record.ExceptionAsync(() => generator.GenerateCode(new BlazorIdentityCommandLineModel
                {
                    DatabaseProviderString = "sqlite",
                    UserClass = "ApplicationUser",
                }));

                // Check the file system first so a regression fails here, whatever exception ends the run.
                Assert.Empty(DiffSnapshots(filesBefore, SnapshotFiles(fileProvider.Root)));
                var invalidOperation = Assert.IsType<InvalidOperationException>(exception);
                Assert.Contains("not currently supported", invalidOperation.Message);
            }
            finally
            {
                loadContext.Unload();
            }
        }

        [Fact]
        public void ResolveDocumentToModifyIgnoresTransitiveProject()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var direct = AddProject(workspace, fileProvider.Root, "Features");
            var transitive = AddProject(workspace, fileProvider.Root, "SharedUi");
            AddFile(transitive, "Routes.razor");
            var projectReferences = CreateProjectReferences(direct, transitive);
            target = workspace.CurrentSolution.GetProject(target.Id);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    projectReferences,
                    new[] { direct.FilePath },
                    required: true));

            Assert.Contains("Could not find", exception.Message);
            Assert.Contains("Routes.razor", exception.Message);
            Assert.Contains("No files were generated.", exception.Message);
        }

        [Fact]
        public void ResolveDocumentToModifySkipsUnloadedDirectReference()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var unloaded = AddProject(workspace, fileProvider.Root, "Unloaded");
            var shared = AddProject(workspace, fileProvider.Root, "Shared");
            AddFile(unloaded, "Routes.razor");
            AddFile(shared, "Routes.razor");
            var projectReferences = CreateProjectReferences(unloaded, shared);
            Assert.True(workspace.TryApplyChanges(workspace.CurrentSolution.RemoveProject(unloaded.Id)));
            target = workspace.CurrentSolution.GetProject(target.Id);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    projectReferences,
                    new[] { unloaded.FilePath, shared.FilePath },
                    required: true));

            Assert.Contains("not currently supported", exception.Message);
            Assert.Contains(shared.FilePath, exception.Message);
            Assert.DoesNotContain(unloaded.FilePath, exception.Message);
        }

        [Fact]
        public void ResolveDocumentToModifyRejectsAmbiguousDirectReferences()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "Web");
            var shared = AddProject(workspace, fileProvider.Root, "SharedUi");
            var theme = AddProject(workspace, fileProvider.Root, "ThemeUi");
            AddFile(shared, "Routes.razor");
            AddFile(theme, "Routes.razor");
            var projectReferences = CreateProjectReferences(shared, theme);
            target = workspace.CurrentSolution.GetProject(target.Id);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveDocumentToModify(
                    target,
                    "Routes.razor",
                    new DefaultFileSystem(),
                    projectReferences,
                    new[] { shared.FilePath, theme.FilePath },
                    required: true));

            Assert.Contains("found only in directly referenced projects", exception.Message);
            Assert.Contains(shared.FilePath, exception.Message);
            Assert.Contains(theme.FilePath, exception.Message);
            Assert.Contains("not currently supported", exception.Message);
            Assert.Contains("requires 'Routes.razor' in the target project", exception.Message);
            Assert.Contains("No files were generated.", exception.Message);
            Assert.DoesNotContain("only one directly referenced project", exception.Message);
        }

        [Fact]
        public async Task GenerateCodeReportsMissingTargetProjectBeforeWritingFiles()
        {
            using var workspace = new AdhocWorkspace();
            var projectContext = new Mock<IProjectContext>();
            projectContext.SetupGet(p => p.AssemblyName).Returns("MissingWeb");
            var generator = new BlazorIdentityGenerator(
                Mock.Of<IApplicationInfo>(),
                Mock.Of<IModelTypesLocator>(),
                Mock.Of<ILogger>(),
                new DefaultFileSystem(),
                Mock.Of<IFilesLocator>(),
                projectContext.Object,
                Mock.Of<IEntityFrameworkService>(),
                Mock.Of<ICodeGenAssemblyLoadContext>(),
                workspace);

            var exception = await Assert.ThrowsAsync<InvalidOperationException>(
                () => generator.GenerateCode(new BlazorIdentityCommandLineModel()));

            Assert.Contains("Could not find the target project 'MissingWeb'", exception.Message);
            Assert.Contains("No files were generated.", exception.Message);
        }

        [Fact]
        public void ResolveDocumentToModifyAllowsMissingOptionalFile()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "EmptyWeb");

            var result = BlazorIdentityGenerator.ResolveDocumentToModify(
                target,
                "NavMenu.razor.css",
                new DefaultFileSystem(),
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>(),
                required: false);

            Assert.Null(result);
        }

        [Fact]
        public async Task ModifyFilesAsyncUsesEvaluatedItemsForStandardWebProject()
        {
            using var fileProvider = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var target = AddProject(workspace, fileProvider.Root, "StandardWeb");
            var programPath = AddFileWithContents(
                target,
                "using Microsoft.AspNetCore.Builder;\n" +
                "public class Program\n" +
                "{\n" +
                "    public static void Main(string[] args)\n" +
                "    {\n" +
                "        var builder = WebApplication.CreateBuilder(args);\n" +
                "        var app = builder.Build();\n" +
                "        app.Run();\n" +
                "    }\n" +
                "}\n",
                "Program.cs");
            var routesContents = "<Router AppAssembly=\"typeof(Program).Assembly\">\n" +
                "    <Found Context=\"routeData\">\n" +
                "        <RouteView RouteData=\"routeData\" DefaultLayout=\"typeof(Layout.MainLayout)\" />\n" +
                "    </Found>\n" +
                "</Router>\n";
            var routesPath = AddFileWithContents(target, routesContents, "Components", "Routes.razor");
            var excludedRoutesPath = AddFileWithContents(target, routesContents, "Samples", "Routes.razor");
            AddFileWithContents(target, string.Empty, "Components", "Layout", "NavMenu.razor.css");
            var programDocument = workspace.AddDocument(DocumentInfo.Create(
                DocumentId.CreateNewId(target.Id),
                "Program.cs",
                loader: TextLoader.From(TextAndVersion.Create(
                    Microsoft.CodeAnalysis.Text.SourceText.From(File.ReadAllText(programPath)),
                    VersionStamp.Create())),
                filePath: programPath));
            var compilation = await programDocument.Project.GetCompilationAsync();
            var programType = ModelType.FromITypeSymbol(compilation.GetTypeByMetadataName("Program"));
            var modelTypesLocator = new Mock<IModelTypesLocator>();
            modelTypesLocator.Setup(m => m.GetType("<Program>$")).Returns(Array.Empty<ModelType>());
            modelTypesLocator.Setup(m => m.GetType("Program")).Returns(new[] { programType });

            var projectContext = new CommonProjectContext
            {
                AssemblyName = target.AssemblyName,
                ProjectFullPath = target.FilePath,
                ProjectReferenceInformation = Array.Empty<ProjectReferenceInformation>(),
                ProjectReferences = Array.Empty<string>(),
                RazorComponentItems = new List<string> { Path.Combine("Components", "Routes.razor") },
                ScopedCssItems = new List<string> { Path.Combine("Components", "Layout", "NavMenu.razor.css") },
            };
            var generator = CreateGenerator(workspace, projectContext, modelTypesLocator.Object);

            await generator.ModifyFilesAsync(new BlazorIdentityModel
            {
                BlazorIdentityNamespace = "StandardWeb.Components.Account",
                DbContextName = "ApplicationDbContext",
                UserClassName = "ApplicationUser",
                DatabaseProvider = DbProvider.SQLite,
                DbContextNamespace = "StandardWeb.Data",
            });

            var programText = File.ReadAllText(programPath);
            Assert.Contains("AddIdentityCore<ApplicationUser>", programText);
            Assert.Contains("AddDbContext<ApplicationDbContext>", programText);
            Assert.Contains("app.MapAdditionalIdentityEndpoints();", programText);
            var routesText = File.ReadAllText(routesPath);
            Assert.Contains("@using StandardWeb.Components.Account.Shared", routesText);
            Assert.Contains("<AuthorizeRouteView", routesText);
            Assert.Contains("<RedirectToLogin />", routesText);
            Assert.Equal(routesContents, File.ReadAllText(excludedRoutesPath));
        }

        private static BlazorIdentityGenerator CreateGenerator(
            AdhocWorkspace workspace,
            IProjectContext projectContext,
            IModelTypesLocator modelTypesLocator = null,
            ILogger logger = null)
        {
            return new BlazorIdentityGenerator(
                Mock.Of<IApplicationInfo>(),
                modelTypesLocator ?? Mock.Of<IModelTypesLocator>(),
                logger ?? Mock.Of<ILogger>(),
                new DefaultFileSystem(),
                Mock.Of<IFilesLocator>(),
                projectContext,
                Mock.Of<IEntityFrameworkService>(),
                Mock.Of<ICodeGenAssemblyLoadContext>(),
                workspace);
        }

        private static Project AddProject(AdhocWorkspace workspace, string root, string name)
        {
            var projectDirectory = Path.Combine(root, name);
            Directory.CreateDirectory(projectDirectory);
            var projectPath = Path.Combine(projectDirectory, $"{name}.csproj");
            File.WriteAllText(projectPath, "<Project Sdk=\"Microsoft.NET.Sdk.Razor\" />");
            return workspace.AddProject(ProjectInfo.Create(
                ProjectId.CreateNewId(),
                VersionStamp.Default,
                name,
                name,
                LanguageNames.CSharp,
                filePath: projectPath));
        }

        private static string AddFile(Project project, params string[] relativePath)
        {
            return AddFileWithContents(project, "<Router />", relativePath);
        }

        private static string AddFileWithContents(Project project, string contents, params string[] relativePath)
        {
            var filePath = Path.Combine(
                Path.GetDirectoryName(project.FilePath),
                Path.Combine(relativePath));
            Directory.CreateDirectory(Path.GetDirectoryName(filePath));
            File.WriteAllText(filePath, contents);
            return filePath;
        }

        private static DependencyDescription CreatePackage(string name)
        {
            return new DependencyDescription(name, "9.0.0", path: string.Empty, "net9.0", DependencyType.Package, resolved: true);
        }

        private static Dictionary<string, string> SnapshotFiles(string root)
        {
            var snapshot = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (var file in Directory.GetFiles(root, "*", SearchOption.AllDirectories))
            {
                snapshot[Path.GetRelativePath(root, file)] = File.ReadAllText(file);
            }

            return snapshot;
        }

        private static List<string> DiffSnapshots(IReadOnlyDictionary<string, string> before, IReadOnlyDictionary<string, string> after)
        {
            var differences = new List<string>();
            foreach (var (path, contents) in after)
            {
                if (!before.TryGetValue(path, out var previous))
                {
                    differences.Add($"added: {path}");
                }
                else if (!string.Equals(previous, contents, StringComparison.Ordinal))
                {
                    differences.Add($"changed: {path}");
                }
            }

            foreach (var path in before.Keys)
            {
                if (!after.ContainsKey(path))
                {
                    differences.Add($"removed: {path}");
                }
            }

            differences.Sort(StringComparer.OrdinalIgnoreCase);
            return differences;
        }

        private static IReadOnlyList<ProjectReferenceInformation> CreateProjectReferences(params Project[] projects)
        {
            var references = new List<ProjectReferenceInformation>();
            foreach (var project in projects)
            {
                references.Add(new ProjectReferenceInformation
                {
                    ProjectName = project.Name,
                    AssemblyName = project.AssemblyName,
                    FullPath = project.FilePath,
                    CompilationItems = new List<string>()
                });
            }

            return references;
        }
    }
}
