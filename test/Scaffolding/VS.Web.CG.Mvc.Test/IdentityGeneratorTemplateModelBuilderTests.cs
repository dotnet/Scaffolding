// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.Extensions.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGeneration.DotNet;
using Microsoft.VisualStudio.Web.CodeGeneration.Test.Sources;
using Microsoft.VisualStudio.Web.CodeGeneration.Utils;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Identity;
using Moq;
using Xunit;
using Xunit.Abstractions;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class IdentityGeneratorTemplateModelBuilderTests
    {
        private IProjectContext _projectContext;
        private ICodeGenAssemblyLoadContext _loader;
        private Mock<ILogger> _logger;
        private ITestOutputHelper _output;

        public IdentityGeneratorTemplateModelBuilderTests(ITestOutputHelper output)
        {
            _output = output;
            _loader = new DefaultAssemblyLoadContext();
            _logger = new Mock<ILogger>(MockBehavior.Strict);

            _logger.Setup(l => l.LogMessage(It.IsAny<string>()));
        }

        [Fact(Skip = "test fail")]
        public async Task TestValidateAndBuild()
        {
            using (var fileProvider = new TemporaryFileProvider())
            {
                SetupProjects(fileProvider);

                var workspace = GetWorkspace(Path.Combine(fileProvider.Root, "Root"));

                var commandLineModel = new IdentityGeneratorCommandLineModel()
                {
                    RootNamespace = "Test.Namespace"
                };

                var applicationInfo = new ApplicationInfo("TestApp", "Sample");

                var builder = new IdentityGeneratorTemplateModelBuilder(
                    commandLineModel,
                    applicationInfo,
                    _projectContext,
                    workspace,
                    _loader,
                    new DefaultFileSystem(),
                    _logger.Object);

                var templateModel = await builder.ValidateAndBuild();

                Assert.Equal(commandLineModel.RootNamespace, templateModel.Namespace);
                Assert.Equal("TestAppIdentityDbContext", templateModel.DbContextClass);
                Assert.Equal("Test.Namespace.Areas.Identity.Data", templateModel.DbContextNamespace);
                Assert.False(templateModel.IsUsingExistingDbContext);

                Assert.Equal("IdentityUser", templateModel.UserClass);
                Assert.False(templateModel.IsGenerateCustomUser);
            }
        }

        [Theory]
        [InlineData("TestContext", false, true)]
        [InlineData("TestContext", true, false)]
        [InlineData("TestContext", false, false)]
        [InlineData("LibraryOne.TestContext", false, false)]
        public async Task FindExistingTypeUsesOnlyResolvedProjectReferences(string typeName, bool hasLocalType, bool hasOnlyOneResolvedReference)
        {
            var assemblyName = "IdentityLookup" + Guid.NewGuid().ToString("N");
            using var workspace = new AdhocWorkspace();
            var project = workspace.AddProject(assemblyName, LanguageNames.CSharp);
            project = project.AddMetadataReference(MetadataReference.CreateFromFile(typeof(object).Assembly.Location));
            project = project.AddDocument("Program.cs", SourceText.From(
                "class Program { static void Main() {} }" + (hasLocalType ? " class TestContext {}" : ""))).Project;
            Assert.True(workspace.TryApplyChanges(project.Solution));

            var references = new List<ResolvedReference> { new("LibraryOne.dll", "LibraryOne.dll") };
            if (!hasOnlyOneResolvedReference)
            {
                references.Add(new ResolvedReference("LibraryTwo.dll", "LibraryTwo.dll"));
            }

            var context = new CommonProjectContext
            {
                AssemblyName = assemblyName,
                CompilationAssemblies = references,
                ProjectReferenceInformation = new[]
                {
                    new ProjectReferenceInformation { AssemblyName = "BuildOnly" },
                    new ProjectReferenceInformation { AssemblyName = "LibraryTwo" },
                    new ProjectReferenceInformation { AssemblyName = "LibraryOne" }
                }
            };

            var loader = new Mock<ICodeGenAssemblyLoadContext>(MockBehavior.Strict);
            loader.Setup(l => l.LoadStream(It.IsAny<Stream>(), It.IsAny<Stream>()))
                .Returns((Stream assembly, Stream symbols) => _loader.LoadStream(assembly, symbols));
            var firstType = typeof(LibraryOne.TestContext);
            var secondType = typeof(LibraryTwo.TestContext);
            SetupReference("LibraryOne", firstType);
            SetupReference("LibraryTwo", secondType);

            var builder = new IdentityGeneratorTemplateModelBuilder(
                new IdentityGeneratorCommandLineModel(), new ApplicationInfo("TestApp", "Sample"),
                context, workspace, loader.Object, new DefaultFileSystem(), _logger.Object);

            if (!hasLocalType && !hasOnlyOneResolvedReference && typeName == "TestContext")
            {
                var exception = await Assert.ThrowsAsync<ArgumentException>(() => builder.FindExistingType(typeName));
                Assert.Contains(firstType.FullName, exception.Message);
                Assert.Contains(secondType.FullName, exception.Message);
                Assert.Contains("use a fully qualified name", exception.Message);
            }
            else
            {
                var result = await builder.FindExistingType(
                    typeName == "LibraryOne.TestContext" ? firstType.FullName : typeName);
                if (hasLocalType)
                {
                    Assert.Equal(assemblyName, result.Assembly.GetName().Name);
                }
                else
                {
                    Assert.Equal(firstType, result);
                }
            }

            loader.Verify(l => l.LoadFromName(It.Is<AssemblyName>(n => n.Name == "BuildOnly")), Times.Never);
            if (hasLocalType || hasOnlyOneResolvedReference)
            {
                loader.Verify(l => l.LoadFromName(It.Is<AssemblyName>(n => n.Name == "LibraryTwo")), Times.Never);
            }

            void SetupReference(string name, Type type)
            {
                var assembly = new Mock<Assembly>();
                assembly.Setup(a => a.GetExportedTypes()).Returns(new[] { type });
                loader.Setup(l => l.LoadFromName(It.Is<AssemblyName>(n => n.Name == name))).Returns(assembly.Object);
            }
        }

        public static class LibraryOne
        {
            public class TestContext { }
        }

        public static class LibraryTwo
        {
            public class TestContext { }
        }

        private static readonly string LayoutFileLocationTestProjectBasePath = "c:\\users\\test\\source\\repos\\Test1\\";

        // Tests for determining the support file location when an existing layout path is specified.
        // The input layout file path is relative to the project root.
        //
        // tests for layout file in a standard location
        [Theory]
        [InlineData(false, false, new[] { "Views", "Shared", "Layout.cshtml" }, new[] { "Views", "Shared" }, new[] { "Views", "Shared", "Layout.cshtml" })]
        [InlineData(true, false, new[] { "Views", "Shared", "Layout.cshtml" }, new[] { "Views", "Shared" }, new[] { "Views", "Shared", "Layout.cshtml" })]
        [InlineData(false, true, new[] { "Views", "Shared", "Layout.cshtml" }, new[] { "Views", "Shared" }, new[] { "Views", "Shared", "Layout.cshtml" })]
        [InlineData(true, true, new[] { "Views", "Shared", "Layout.cshtml" }, new[] { "Views", "Shared" }, new[] { "Views", "Shared", "Layout.cshtml" })]

        // test for no layout file / improper specification
        [InlineData(false, false, new string[0], new string[0], new string[0])]
        [InlineData(true, false, new string[0], new string[0], new string[0])]
        [InlineData(false, true, new string[0], new string[0], new string[0])]
        [InlineData(true, true, new string[0], new string[0], new string[0])]

        // tests for layout file in custom locations.
        [InlineData(false, false, new[] { "Custom", "Location", "Layout.cshtml" }, new[] { "Custom", "Location" }, new[] { "Custom", "Location", "Layout.cshtml" })]
        [InlineData(true, true, new[] { "My", "Files", "Layout.cshtml" }, new[] { "My", "Files" }, new[] { "My", "Files", "Layout.cshtml" })]
        [InlineData(false, true, new[] { "My", "Files", "Layout.cshtml" }, new[] { "My", "Files" }, new[] { "My", "Files", "Layout.cshtml" })]
        [InlineData(true, true, new[] { "Some", "Location", "Layout.cshtml" }, new[] { "Some", "Location" }, new[] { "Some", "Location", "Layout.cshtml" })]
        public void SupportFileLocationForExistingLayoutFileTest(bool leadTilde, bool leadSeparator, string[] existingLayoutFileParts, string[] expectedSupportFileLocationParts, string[] expectedLayoutFileParts)
        {
            string expectedSupportFileLocation;
            string expectedLayoutFile;

            if (expectedSupportFileLocationParts.Length > 0)
            {
                expectedSupportFileLocation = Path.Combine(expectedSupportFileLocationParts);
            }
            else
            {
                expectedSupportFileLocation = IdentityGeneratorTemplateModelBuilder._DefaultSupportLocation;
            }

            if (expectedLayoutFileParts.Length > 0)
            {
                expectedLayoutFile = Path.Combine(expectedLayoutFileParts);
            }
            else
            {
                expectedLayoutFile = Path.Combine(IdentityGeneratorTemplateModelBuilder._DefaultSupportLocation, IdentityGeneratorTemplateModelBuilder._LayoutFileName);
            }
            expectedLayoutFile = expectedLayoutFile.Replace("\\", "/");

            string existingLayoutFile = string.Empty;
            if (leadTilde)
            {
                existingLayoutFile += "~";
            }

            if (leadSeparator)
            {
                existingLayoutFile += Path.DirectorySeparatorChar;
            }

            if (existingLayoutFileParts.Length > 0)
            {
                existingLayoutFile = existingLayoutFile + Path.Combine(existingLayoutFileParts);
            }

            IdentityGeneratorCommandLineModel commandLineModel = new IdentityGeneratorCommandLineModel();
            commandLineModel.Layout = existingLayoutFile;

            IApplicationInfo applicationInfo = new ApplicationInfo("test", LayoutFileLocationTestProjectBasePath);
            CommonProjectContext context = new CommonProjectContext();
            context.ProjectFullPath = LayoutFileLocationTestProjectBasePath;
            context.ProjectName = "TestProject";
            context.AssemblyName = "TestAssembly";
            context.CompilationItems = new List<string>();
            context.CompilationAssemblies = new List<ResolvedReference>();

            Workspace workspace = new RoslynWorkspace(context);
            ICodeGenAssemblyLoadContext assemblyLoadContext = new DefaultAssemblyLoadContext();
            IFileSystem mockFileSystem = new MockFileSystem();
            ILogger logger = new ConsoleLogger();

            IdentityGeneratorTemplateModelBuilder modelBuilder = new IdentityGeneratorTemplateModelBuilder(commandLineModel, applicationInfo, context, workspace, assemblyLoadContext, mockFileSystem, logger);

            modelBuilder.DetermineSupportFileLocation(out string supportFileLocation, out string layoutFile);
            Assert.Equal(expectedSupportFileLocation, supportFileLocation);
            Assert.Equal(expectedLayoutFile, layoutFile);
        }

        private Workspace GetWorkspace(string path)
        {
            _projectContext = new MsBuildProjectContextBuilder(path, "Dummy")
                .Build();

            return new RoslynWorkspace(_projectContext);
        }

        private void SetupProjects(TemporaryFileProvider fileProvider)
        {
            new MsBuildProjectSetupHelper().SetupProjectsForIdentityScaffolder(fileProvider, _output);
        }
    }
}
