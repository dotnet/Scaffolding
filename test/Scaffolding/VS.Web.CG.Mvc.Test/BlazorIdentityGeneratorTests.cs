// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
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
        // Template names are the keys produced by BlazorIdentityHelper.GetFormattedRelativeIdentityFile.
        // The destination must depend only on the output path, never on the project's root namespace (issue #4031).
        [Theory]
        [InlineData("Pages.Login", ".razor", "Pages/Login.razor")]
        [InlineData("Pages.Manage.Index", ".razor", "Pages/Manage/Index.razor")]
        [InlineData("Shared.ManageLayout", ".razor", "Shared/ManageLayout.razor")]
        [InlineData("IdentityRedirectManager", ".cs", "IdentityRedirectManager.cs")]
        public void GetTemplateDestinationPath_PlacesTemplatesUnderComponentsAccountOfOutputPath(string templateName, string extension, string expectedRelativePath)
        {
            var projectDirectory = Path.Combine(Path.GetTempPath(), "my app");

            var result = BlazorIdentityGenerator.GetTemplateDestinationPath(projectDirectory, templateName, extension);

            var expected = Path.Combine(projectDirectory, "Components", "Account", expectedRelativePath.Replace('/', Path.DirectorySeparatorChar));
            Assert.Equal(expected, result);
        }

        // Runs the real ExecuteTemplates with the repository's templates. The project folder name differs from
        // the root namespace in the first case; the second case is the matching control (issue #4031).
        [Theory]
        [InlineData("app", "BlazorIdentitySmoke", "")]
        [InlineData("BlazorIdentitySmoke", "BlazorIdentitySmoke", "")]
        [InlineData("app", "BlazorIdentitySmoke", "Foo")]
        public void ExecuteTemplates_WritesFilesUnderComponentsAccountOfOutputFolder(string projectFolderName, string rootNamespace, string outputSubfolder)
        {
            var repoRoot = new DirectoryInfo(AppContext.BaseDirectory);
            while (!File.Exists(Path.Combine(repoRoot.FullName, "All.sln")))
            {
                repoRoot = repoRoot.Parent ?? throw new DirectoryNotFoundException("Could not locate All.sln.");
            }

            var mvcProjectPath = Path.Combine(repoRoot.FullName, "src", "Scaffolding", "VS.Web.CG.Mvc", "VS.Web.CG.Mvc.csproj");
            Assert.True(Directory.Exists(Path.Combine(Path.GetDirectoryName(mvcProjectPath), "Templates", "BlazorIdentity")));

            var tempRoot = Path.Combine(Path.GetTempPath(), "blazor-identity-" + Guid.NewGuid().ToString("N"));
            var projectDirectory = Path.Combine(tempRoot, projectFolderName);
            // An empty subfolder is the default output (the project folder); "Foo" mirrors --relativeFolderPath Foo.
            var outputDirectory = Path.Combine(projectDirectory, outputSubfolder);
            Directory.CreateDirectory(projectDirectory);

            try
            {
                var appInfo = new Mock<IApplicationInfo>();
                appInfo.SetupGet(a => a.ApplicationBasePath).Returns(projectDirectory);

                var projectContext = new Mock<IProjectContext>();
                projectContext.SetupGet(p => p.RootNamespace).Returns(rootNamespace);
                projectContext.SetupGet(p => p.PackageDependencies).Returns(new[]
                {
                    new DependencyDescription(Constants.ThisAssemblyName, "1.0.0", mvcProjectPath, "net8.0", DependencyType.Project, true)
                });

                var generator = new BlazorIdentityGenerator(
                    appInfo.Object,
                    new Mock<IModelTypesLocator>().Object,
                    new Mock<ILogger>().Object,
                    new DefaultFileSystem(),
                    new Mock<IFilesLocator>().Object,
                    projectContext.Object,
                    new Mock<IEntityFrameworkService>().Object,
                    new Mock<ICodeGenAssemblyLoadContext>().Object,
                    new AdhocWorkspace());

                var model = new BlazorIdentityModel
                {
                    BlazorIdentityNamespace = $"{rootNamespace}.Components.Account",
                    BlazorLayoutNamespace = $"{rootNamespace}.Components.Layout",
                    UserClassName = "ApplicationUser",
                    UserClassNamespace = $"{rootNamespace}.Data",
                    DbContextNamespace = $"{rootNamespace}.Data",
                    DbContextName = "ApplicationDbContext",
                    BaseOutputPath = outputDirectory,
                    FilesToGenerate = new List<string> { "Pages.Login", "Pages.Manage.Index", "IdentityRedirectManager" }
                };

                generator.ExecuteTemplates(model);

                var accountFolder = Path.Combine(outputDirectory, "Components", "Account");
                var expectedFiles = new[]
                {
                    Path.Combine(accountFolder, "Pages", "Login.razor"),
                    Path.Combine(accountFolder, "Pages", "Manage", "Index.razor"),
                    Path.Combine(accountFolder, "IdentityRedirectManager.cs")
                };

                foreach (var file in expectedFiles)
                {
                    Assert.True(File.Exists(file), $"Expected generated file: {file}");
                    Assert.Contains("ApplicationUser", File.ReadAllText(file));
                }

                Assert.Contains($"namespace {rootNamespace}.Components.Account;", File.ReadAllText(expectedFiles[2]));
                Assert.False(Directory.Exists(Path.Combine(outputDirectory, rootNamespace)));
                Assert.False(Directory.Exists(Path.Combine(projectDirectory, rootNamespace)));
                Assert.Equal(
                    expectedFiles.OrderBy(f => f, StringComparer.OrdinalIgnoreCase),
                    Directory.GetFiles(tempRoot, "*", SearchOption.AllDirectories).OrderBy(f => f, StringComparer.OrdinalIgnoreCase));
            }
            finally
            {
                Directory.Delete(tempRoot, recursive: true);
            }
        }
    }
}
