// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection.Metadata;
using System.Reflection.PortableExecutable;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.Extensions.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Blazor;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class BlazorIdentityGeneratorTests
    {
        private readonly ITestOutputHelper _output;

        public BlazorIdentityGeneratorTests(ITestOutputHelper output)
        {
            _output = output;
        }

        [Fact]
        public void ResolveLayoutNamespaceUsesMsBuildProjectReferenceMetadata()
        {
            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupReferencedCodeGenerationProject(fileProvider, _output);
                var projectDirectory = Path.Combine(fileProvider.Root, MsBuildProjectStrings.RootProjectFolder);
                var projectPath = Path.Combine(projectDirectory, MsBuildProjectStrings.RootProjectName);
                var projectContext = new MsBuildProjectContextBuilder(projectPath, "Dummy").Build();
                var directProjectReference = Assert.Single(projectContext.ProjectReferences);
                var directProjectReferencePath = Path.GetFullPath(
                    Path.IsPathRooted(directProjectReference)
                        ? directProjectReference
                        : Path.Combine(projectDirectory, directProjectReference));
                var projectReference = Assert.Single(
                    projectContext.ProjectReferenceInformation,
                    reference => string.Equals(
                        Path.GetFullPath(reference.FullPath),
                        directProjectReferencePath,
                        StringComparison.OrdinalIgnoreCase));

                var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                    projectContext.ProjectName,
                    projectContext.RootNamespace,
                    projectDirectory,
                    new DefaultFileSystem(),
                    projectContext.ProjectReferenceInformation,
                    projectContext.ProjectReferences);

                Assert.Equal("Custom.Library.Root", projectReference.RootNamespace);
                Assert.Equal("Custom.Library.Root.Layout.MainLayout", result);
                var referencedAssemblyPath = Path.Combine(
                    fileProvider.Root,
                    MsBuildProjectStrings.LibraryProjectFolder,
                    "bin",
                    "Debug",
                    "net8.0",
                    Path.ChangeExtension(MsBuildProjectStrings.Library2ProjectName, ".dll"));
                using (var assemblyStream = File.OpenRead(referencedAssemblyPath))
                using (var peReader = new PEReader(assemblyStream))
                {
                    var metadataReader = peReader.GetMetadataReader();
                    var typeNames = metadataReader.TypeDefinitions
                        .Select(handle => metadataReader.GetTypeDefinition(handle))
                        .Select(type => $"{metadataReader.GetString(type.Namespace)}.{metadataReader.GetString(type.Name)}");
                    Assert.Contains(result, typeNames);
                }
            }
        }

        [Fact]
        public void ResolveLayoutNamespaceUsesLayoutFromReferencedProject()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = Path.Combine(sharedProjectDirectory, "Layout", "MainLayout.razor");
            fileSystem
                .Setup(fs => fs.DirectoryExists(sharedProjectDirectory))
                .Returns(true);
            fileSystem
                .Setup(fs => fs.FileExists(mainLayoutPath))
                .Returns(true);
            var projectReferences = new List<ProjectReferenceInformation>
            {
                CreateProjectReference(sharedProjectDirectory, "MyApp.Shared")
            };

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                projectReferences,
                projectReferences.Select(reference => reference.FullPath));

            Assert.Equal("MyApp.Shared.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespacePrefersLayoutInServerProject()
        {
            var fileSystem = new Mock<IFileSystem>();
            var applicationBasePath = Path.Combine("src", "MyApp.Web");
            fileSystem
                .Setup(fs => fs.FileExists(Path.Combine(applicationBasePath, "Components", "Layout", "MainLayout.razor")))
                .Returns(true);
            fileSystem
                .Setup(fs => fs.ReadAllText(Path.Combine(applicationBasePath, "Components", "Layout", "MainLayout.razor")))
                .Returns(string.Empty);

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                applicationBasePath,
                fileSystem.Object,
                new List<ProjectReferenceInformation>(),
                Array.Empty<string>());

            Assert.Equal("MyApp.Web.Components.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceFallsBackToClientProjectConvention()
        {
            var fileSystem = new Mock<IFileSystem>();

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp",
                "MyApp",
                Path.Combine("src", "MyApp"),
                fileSystem.Object,
                new List<ProjectReferenceInformation>(),
                Array.Empty<string>());

            Assert.Equal("MyApp.Client.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespacePrefersClientProjectOverOtherReferences()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var clientProjectDirectory = Path.Combine("src", "MyApp.Client");
            SetupLayout(fileSystem, sharedProjectDirectory);
            SetupLayout(fileSystem, clientProjectDirectory);
            var projectReferences = new List<ProjectReferenceInformation>
            {
                CreateProjectReference(sharedProjectDirectory, "MyApp.Shared"),
                CreateProjectReference(clientProjectDirectory, "MyApp.Client")
            };

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp",
                "MyApp",
                Path.Combine("src", "MyApp"),
                fileSystem.Object,
                projectReferences,
                projectReferences.Select(reference => reference.FullPath));

            Assert.Equal("MyApp.Client.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceRejectsAmbiguousSharedLayouts()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var themeProjectDirectory = Path.Combine("src", "Company.Theme");
            SetupLayout(fileSystem, sharedProjectDirectory);
            SetupLayout(fileSystem, themeProjectDirectory);
            var projectReferences = new List<ProjectReferenceInformation>
            {
                CreateProjectReference(sharedProjectDirectory, "MyApp.Shared"),
                CreateProjectReference(themeProjectDirectory, "Company.Theme")
            };

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveLayoutNamespace(
                    "MyApp",
                    "MyApp",
                    Path.Combine("src", "MyApp"),
                    fileSystem.Object,
                    projectReferences,
                    projectReferences.Select(reference => reference.FullPath)));

            Assert.Contains("Multiple MainLayout components were found", exception.Message);
            Assert.Contains("MyApp.Shared.Layout.MainLayout", exception.Message);
            Assert.Contains("Company.Theme.Layout.MainLayout", exception.Message);
        }

        [Fact]
        public void ResolveLayoutNamespaceDoesNotPreferUnrelatedClientProject()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var unrelatedClientDirectory = Path.Combine("src", "Company.Client");
            SetupLayout(fileSystem, sharedProjectDirectory);
            SetupLayout(fileSystem, unrelatedClientDirectory);
            var projectReferences = new List<ProjectReferenceInformation>
            {
                CreateProjectReference(sharedProjectDirectory, "MyApp.Shared"),
                CreateProjectReference(unrelatedClientDirectory, "Company.Client")
            };

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveLayoutNamespace(
                    "MyApp",
                    "MyApp",
                    Path.Combine("src", "MyApp"),
                    fileSystem.Object,
                    projectReferences,
                    projectReferences.Select(reference => reference.FullPath)));

            Assert.Contains("Multiple MainLayout components were found", exception.Message);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresTransitiveProjectLayouts()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var transitiveProjectDirectory = Path.Combine("src", "Company.Theme");
            SetupLayout(fileSystem, sharedProjectDirectory);
            SetupLayout(fileSystem, transitiveProjectDirectory);
            var directReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");
            var projectReferences = new List<ProjectReferenceInformation>
            {
                directReference,
                CreateProjectReference(transitiveProjectDirectory, "Company.Theme")
            };

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                projectReferences,
                new[] { directReference.FullPath });

            Assert.Equal("MyApp.Shared.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceUsesNamespaceDirectiveFromImports()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            var importsPath = Path.Combine(sharedProjectDirectory, "Layout", "_Imports.razor");
            fileSystem.Setup(fs => fs.FileExists(importsPath)).Returns(true);
            fileSystem.Setup(fs => fs.ReadAllText(mainLayoutPath)).Returns("<main>@Body</main>");
            fileSystem.Setup(fs => fs.ReadAllText(importsPath)).Returns("@namespace Custom.Shared.Layout");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Custom.Shared.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceAppendsDirectoryToInheritedNamespaceDirective()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            var importsPath = Path.Combine(sharedProjectDirectory, "_Imports.razor");
            fileSystem.Setup(fs => fs.FileExists(importsPath)).Returns(true);
            fileSystem.Setup(fs => fs.ReadAllText(mainLayoutPath)).Returns("<main>@Body</main>");
            fileSystem.Setup(fs => fs.ReadAllText(importsPath)).Returns("@namespace Custom.Shared");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Custom.Shared.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceUsesActiveComponentNamespaceAfterCommentedDirective()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@*" + Environment.NewLine +
                    "@namespace Phantom.Layout" + Environment.NewLine +
                    "*@" + Environment.NewLine +
                    "@namespace Active.Layout" + Environment.NewLine +
                    "<main>@Body</main>");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Active.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresCommentMarkerInCodeBlockString()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@code {" + Environment.NewLine +
                    "    private const string CommentMarker = \"@*\";" + Environment.NewLine +
                    "}" + Environment.NewLine +
                    Environment.NewLine +
                    "@namespace Active.Strings" + Environment.NewLine +
                    "<main />");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Active.Strings.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceUsesFirstCommentTerminator()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@* Documentation: write @* to begin a Razor comment. *@" + Environment.NewLine +
                    Environment.NewLine +
                    "@namespace Active.Nested" + Environment.NewLine +
                    "<main />");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Active.Nested.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresCommentMarkerInExplicitCodeBlockString()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@{" + Environment.NewLine +
                    "    var commentMarker = \"@*\";" + Environment.NewLine +
                    "}" + Environment.NewLine +
                    "@namespace Active.Block" + Environment.NewLine +
                    "<main />");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Active.Block.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresCommentMarkerInExplicitExpressionString()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@(\"@*\")" + Environment.NewLine +
                    "@namespace Active.Expression" + Environment.NewLine +
                    "<main />");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Active.Expression.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresNamespaceTextInCodeBlockRawString()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@code {" + Environment.NewLine +
                    "    private const string Documentation = \"\"\"" + Environment.NewLine +
                    "@namespace Phantom.RawString" + Environment.NewLine +
                    "@*" + Environment.NewLine +
                    "\"\"\";" + Environment.NewLine +
                    "}" + Environment.NewLine +
                    "@namespace Active.RawString" + Environment.NewLine +
                    "<main />");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Active.RawString.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresCommentMarkerInImplicitExpressionString()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@GetDocumentation(\"@*\")" + Environment.NewLine +
                    "@namespace Active.ImplicitExpression" + Environment.NewLine +
                    "<main />");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Active.ImplicitExpression.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresCommentMarkerInControlBlockString()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@if (GetDocumentation() == \"@*\")" + Environment.NewLine +
                    "{" + Environment.NewLine +
                    "    <main />" + Environment.NewLine +
                    "}" + Environment.NewLine +
                    "@namespace Active.ControlBlock");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Active.ControlBlock.MainLayout", result);
        }

        [Theory]
        [InlineData("@if (true) { <p>{</p> }")]
        [InlineData("@if (true) { <a href=\"https://example.com\">Link</a> }")]
        [InlineData("@code { private bool IsLess(int a, int b) => a<b; }")]
        [InlineData("@code { private bool IsLess(int a, int b) => a < b; }")]
        [InlineData("@if (true) { <p>{<br></p> }")]
        [InlineData("@if (true) {\n@: {\n}")]
        [InlineData("@try { var marker = \"@*\"; } catch { }")]
        [InlineData("@try { } catch { var marker = \"@*\"; } finally { }")]
        [InlineData("@try { } @* branch *@ catch { var marker = \"@*\"; }")]
        [InlineData("@do { var marker = \"@*\"; } while (false);")]
        [InlineData("@code { @* unmatched markup brace: { *@ }")]
        [InlineData("@if (true) { } else { var marker = \"@*\"; }")]
        [InlineData("@if (true) { } @* branch *@ else { var marker = \"@*\"; }")]
        [InlineData("@{ <p>{</p> }")]
        [InlineData("@if (true) @* comment *@ { var marker = \"@*\"; }")]
        [InlineData("@code @* comment *@ { private string marker = \"@*\"; }")]
        [InlineData("@if (true) @* comment *@ {\n    var marker = \"\"\"\n@namespace Bogus.Layout\n\"\"\";\n}")]
        [InlineData("<main>@Body</main>")]
        [InlineData("<article>\n    @Body\n</article>")]
        public void ResolveLayoutNamespacePreservesDirectiveAfterMixedRazorAndCSharp(string razorCode)
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns(razorCode + Environment.NewLine +
                    "@namespace Active.MixedContent" + Environment.NewLine +
                    "<main />");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Active.MixedContent.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceStopsMarkupScanAfterStandaloneHtmlComment()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@if (true) { <!-- doc --> }" + Environment.NewLine +
                    "@namespace Custom.Layout" + Environment.NewLine +
                    "<main />");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Custom.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresCommentMarkerInAttributeDirectiveArguments()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@attribute [System.Obsolete(\"Documentation: @* starts a Razor comment\")]" + Environment.NewLine +
                    "@namespace Custom.Layout");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Custom.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresNamespaceTextInServerLayoutRawString()
        {
            var fileSystem = new Mock<IFileSystem>();
            var applicationBasePath = Path.Combine("src", "MyApp.Web");
            var mainLayoutPath = Path.Combine(applicationBasePath, "Components", "Layout", "MainLayout.razor");
            fileSystem.Setup(fs => fs.FileExists(mainLayoutPath)).Returns(true);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@if (true) @* comment *@ {" + Environment.NewLine +
                    "    var marker = \"\"\"" + Environment.NewLine +
                    "@namespace Bogus.Layout" + Environment.NewLine +
                    "\"\"\";" + Environment.NewLine +
                    "}" + Environment.NewLine +
                    "<main>@Body</main>");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                applicationBasePath,
                fileSystem.Object,
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>());

            Assert.Equal("MyApp.Web.Components.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceUsesNamespaceAfterExplicitBlockWithMarkupBrace()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@{ <p>{</p> }" + Environment.NewLine +
                    "@namespace Actual.ExplicitBlock" + Environment.NewLine +
                    "<main />");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Actual.ExplicitBlock.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresCommentedImportsNamespaceDirective()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            var importsPath = Path.Combine(sharedProjectDirectory, "_Imports.razor");
            fileSystem.Setup(fs => fs.FileExists(importsPath)).Returns(true);
            fileSystem.Setup(fs => fs.ReadAllText(mainLayoutPath)).Returns("<main>@Body</main>");
            fileSystem
                .Setup(fs => fs.ReadAllText(importsPath))
                .Returns("@*" + Environment.NewLine +
                    "@namespace Phantom.Layout" + Environment.NewLine +
                    "*@");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("MyApp.Shared.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresLayoutInNonRazorProject()
        {
            var fileSystem = new Mock<IFileSystem>();
            var libraryProjectDirectory = Path.Combine("src", "Company.Library");
            SetupLayout(fileSystem, libraryProjectDirectory);
            var projectReference = CreateProjectReference(libraryProjectDirectory, "Company.Library");
            projectReference.IsRazorProject = false;

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("MyApp.Web.Client.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceIgnoresLayoutExcludedFromRazorComponents()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            SetupLayout(fileSystem, sharedProjectDirectory);
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");
            projectReference.RazorComponentItems.Clear();

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("MyApp.Web.Client.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceRejectsPhysicalLayoutsWithSameNamespace()
        {
            var fileSystem = new Mock<IFileSystem>();
            var firstProjectDirectory = Path.Combine("src", "First.Shared");
            var secondProjectDirectory = Path.Combine("src", "Second.Shared");
            SetupLayout(fileSystem, firstProjectDirectory);
            SetupLayout(fileSystem, secondProjectDirectory);
            var firstReference = CreateProjectReference(firstProjectDirectory, "First.Shared");
            firstReference.RootNamespace = "Company.Shared";
            var secondReference = CreateProjectReference(secondProjectDirectory, "Second.Shared");
            secondReference.RootNamespace = "Company.Shared";
            var projectReferences = new[] { firstReference, secondReference };

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveLayoutNamespace(
                    "MyApp.Web",
                    "MyApp.Web",
                    Path.Combine("src", "MyApp.Web"),
                    fileSystem.Object,
                    projectReferences,
                    projectReferences.Select(reference => reference.FullPath)));

            Assert.Contains("Multiple MainLayout components were found", exception.Message);
            Assert.Contains(firstProjectDirectory, exception.Message);
            Assert.Contains(secondProjectDirectory, exception.Message);
        }

        [Fact]
        public void ResolveLayoutNamespaceRejectsProjectsSharingPhysicalLayout()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "SharedSource");
            SetupLayout(fileSystem, sharedProjectDirectory);
            var firstReference = CreateProjectReference(sharedProjectDirectory, "First.Shared");
            var secondReference = CreateProjectReference(sharedProjectDirectory, "Second.Shared");
            var projectReferences = new[] { firstReference, secondReference };

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveLayoutNamespace(
                    "MyApp.Web",
                    "MyApp.Web",
                    Path.Combine("src", "MyApp.Web"),
                    fileSystem.Object,
                    projectReferences,
                    projectReferences.Select(reference => reference.FullPath)));

            Assert.Contains("Multiple MainLayout components were found", exception.Message);
            Assert.Contains(firstReference.FullPath, exception.Message);
            Assert.Contains(secondReference.FullPath, exception.Message);
        }

        [Fact]
        public void ResolveLayoutNamespaceRejectsClientProjectsSharingPhysicalLayout()
        {
            var fileSystem = new Mock<IFileSystem>();
            var clientProjectDirectory = Path.Combine("src", "ClientSource");
            SetupLayout(fileSystem, clientProjectDirectory);
            var firstReference = CreateProjectReference(clientProjectDirectory, "MyApp.Client");
            var secondReference = CreateProjectReference(clientProjectDirectory, "MyApp.Client");
            secondReference.FullPath = Path.Combine(clientProjectDirectory, "Alternate.Client.csproj");
            var projectReferences = new[] { firstReference, secondReference };

            var exception = Assert.Throws<InvalidOperationException>(() =>
                BlazorIdentityGenerator.ResolveLayoutNamespace(
                    "MyApp.Web",
                    "MyApp.Web",
                    Path.Combine("src", "MyApp.Web"),
                    fileSystem.Object,
                    projectReferences,
                    projectReferences.Select(reference => reference.FullPath)));

            Assert.Contains("Multiple MainLayout components were found in referenced client projects", exception.Message);
            Assert.Contains(firstReference.FullPath, exception.Message);
            Assert.Contains(secondReference.FullPath, exception.Message);
        }

        [Fact]
        public void ResolveLayoutNamespaceUsesProjectNameForClientPriority()
        {
            var fileSystem = new Mock<IFileSystem>();
            var clientProjectDirectory = Path.Combine("src", "MyApp.Client");
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            SetupLayout(fileSystem, clientProjectDirectory);
            SetupLayout(fileSystem, sharedProjectDirectory);
            var clientReference = CreateProjectReference(clientProjectDirectory, "MyApp.Client");
            clientReference.RootNamespace = "Contoso.Product.Client";
            var sharedReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");
            var projectReferences = new[] { clientReference, sharedReference };

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "Contoso.Product.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                projectReferences,
                projectReferences.Select(reference => reference.FullPath));

            Assert.Equal("Contoso.Product.Client.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceUsesComponentNamespaceDirectiveWithTab()
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns("@namespace\tCustom.Component.Layout");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Custom.Component.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceUsesServerNamespaceDirectiveFromImports()
        {
            var fileSystem = new Mock<IFileSystem>();
            var applicationBasePath = Path.Combine("src", "MyApp.Web");
            var layoutDirectory = Path.Combine(applicationBasePath, "Components", "Layout");
            var mainLayoutPath = Path.Combine(layoutDirectory, "MainLayout.razor");
            var importsPath = Path.Combine(layoutDirectory, "_Imports.razor");
            fileSystem.Setup(fs => fs.FileExists(mainLayoutPath)).Returns(true);
            fileSystem.Setup(fs => fs.FileExists(importsPath)).Returns(true);
            fileSystem.Setup(fs => fs.ReadAllText(mainLayoutPath)).Returns("<main>@Body</main>");
            fileSystem.Setup(fs => fs.ReadAllText(importsPath)).Returns("@namespace Custom.Server.Layout");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                applicationBasePath,
                fileSystem.Object,
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>());

            Assert.Equal("Custom.Server.Layout.MainLayout", result);
        }

        [Fact]
        public void ResolveLayoutNamespaceAppendsDirectoryToInheritedServerNamespaceDirective()
        {
            var fileSystem = new Mock<IFileSystem>();
            var applicationBasePath = Path.Combine("src", "MyApp.Web");
            var componentsDirectory = Path.Combine(applicationBasePath, "Components");
            var mainLayoutPath = Path.Combine(componentsDirectory, "Layout", "MainLayout.razor");
            var importsPath = Path.Combine(componentsDirectory, "_Imports.razor");
            fileSystem.Setup(fs => fs.FileExists(mainLayoutPath)).Returns(true);
            fileSystem.Setup(fs => fs.FileExists(importsPath)).Returns(true);
            fileSystem.Setup(fs => fs.ReadAllText(mainLayoutPath)).Returns("<main>@Body</main>");
            fileSystem.Setup(fs => fs.ReadAllText(importsPath)).Returns("@namespace Custom.Server");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                applicationBasePath,
                fileSystem.Object,
                Array.Empty<ProjectReferenceInformation>(),
                Array.Empty<string>());

            Assert.Equal("Custom.Server.Layout.MainLayout", result);
        }

        [Theory]
        [InlineData("@code { private const string Marker = \"@*\" + \"docs\"; }")]
        [InlineData("@code { private const string Marker = \"@*\".Trim() + \"docs\"; }")]
        public void ResolveLayoutNamespaceIgnoresCommentMarkerInConcatenatedStringLiteral(string razorCode)
        {
            var fileSystem = new Mock<IFileSystem>();
            var sharedProjectDirectory = Path.Combine("src", "MyApp.Shared");
            var mainLayoutPath = SetupLayout(fileSystem, sharedProjectDirectory);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns(razorCode + Environment.NewLine +
                    "@namespace Active.MixedContent" + Environment.NewLine +
                    "<main />");
            var projectReference = CreateProjectReference(sharedProjectDirectory, "MyApp.Shared");

            var result = BlazorIdentityGenerator.ResolveLayoutNamespace(
                "MyApp.Web",
                "MyApp.Web",
                Path.Combine("src", "MyApp.Web"),
                fileSystem.Object,
                new[] { projectReference },
                new[] { projectReference.FullPath });

            Assert.Equal("Active.MixedContent.MainLayout", result);
        }

        private static ProjectReferenceInformation CreateProjectReference(string projectDirectory, string projectName)
        {
            return new ProjectReferenceInformation
            {
                FullPath = Path.Combine(projectDirectory, $"{projectName}.csproj"),
                ProjectName = projectName,
                RootNamespace = projectName,
                IsRazorProject = true,
                RazorComponentItems = new List<string>
                {
                    Path.Combine("Layout", "MainLayout.razor")
                }
            };
        }

        private static string SetupLayout(Mock<IFileSystem> fileSystem, string projectDirectory)
        {
            var mainLayoutPath = Path.Combine(projectDirectory, "Layout", "MainLayout.razor");
            fileSystem
                .Setup(fs => fs.DirectoryExists(projectDirectory))
                .Returns(true);
            fileSystem
                .Setup(fs => fs.FileExists(mainLayoutPath))
                .Returns(true);
            fileSystem
                .Setup(fs => fs.ReadAllText(mainLayoutPath))
                .Returns(string.Empty);
            return mainLayoutPath;
        }
    }
}
