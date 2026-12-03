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

            Assert.Contains("Multiple directly referenced projects", exception.Message);
            Assert.Contains(shared.FilePath, exception.Message);
            Assert.Contains(theme.FilePath, exception.Message);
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
