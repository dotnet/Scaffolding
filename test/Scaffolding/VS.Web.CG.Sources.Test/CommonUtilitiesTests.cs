// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGeneration.DotNet;
using Microsoft.VisualStudio.Web.CodeGeneration.Sources.Test;
using Microsoft.VisualStudio.Web.CodeGeneration.Utils;
using Xunit;
using Xunit.Abstractions;

namespace Microsoft.VisualStudio.Web.CodeGeneration
{
    public class CommonUtilitiesTests : TestBase
    {
        static string testAppPath = Path.Combine("..", "TestApps", "ModelTypesLocatorTestClassLibrary");
        ICodeGenAssemblyLoadContext loadContext;
        private ITestOutputHelper _outputHelper;

        public CommonUtilitiesTests(ITestOutputHelper outputHelper)
        {
            loadContext = new DefaultAssemblyLoadContext();
            _outputHelper = outputHelper;
        }

        [Fact(Skip = "Rewrite this for msbuild")]
        public void CommonUtilities_TestGetAssemblyFromCompilation()
        {
            // TODO Use Msbuild Project here.
            var projectContext = GetProjectContext(testAppPath, false);
            IEnumerable<MetadataReference> references = projectContext.CompilationAssemblies.SelectMany(c => c.GetMetadataReference());
            string code = @"using System;
                            namespace Sample {
                                public class SampleClass
                                {
                                }
                            }";

            Compilation compilation = GetCompilation(code, Path.GetRandomFileName(), references);
            CompilationResult result = CommonUtilities.GetAssemblyFromCompilation(loadContext, compilation);

            Assert.True(result.Success);
            Assert.True(result.Assembly.DefinedTypes.Where(_ => _.Name == "SampleClass").Any());
        }

        [Theory]
        [InlineData(null, true)]
        [InlineData(new string[0], true)]
        [InlineData(new[] { "DotNetCoreRazor" }, false)]
        [InlineData(new[] { "OtherCapability" }, false)]
        public void RoslynWorkspace_IncludesBlazorProjectAssembly(string[] capabilities, bool useBlazorFallback)
        {
            using (var files = new TemporaryFileProvider())
            {
                var program = Path.Combine(files.Root, "Program.cs");
                File.WriteAllText(program, "builder.Services.AddRazorComponents();");
                var assembly = typeof(CommonUtilitiesTests).Assembly.Location;
                var context = new CommonProjectContext
                {
                    ProjectName = "BlazorApp",
                    AssemblyName = "BlazorApp",
                    ProjectFullPath = Path.Combine(files.Root, "BlazorApp.csproj"),
                    AssemblyFullPath = assembly,
                    ProjectCapabilities = capabilities,
                    CompilationItems = new[] { program },
                    CompilationAssemblies = System.Array.Empty<ResolvedReference>()
                };

                using (var workspace = new RoslynWorkspace(context))
                {
                    var references = workspace.CurrentSolution.Projects.Single().MetadataReferences;
                    if (useBlazorFallback || capabilities.Contains("DotNetCoreRazor"))
                    {
                        var reference = Assert.IsAssignableFrom<PortableExecutableReference>(Assert.Single(references));
                        var metadata = Assert.IsType<AssemblyMetadata>(reference.GetMetadata());
                        Assert.Equal(Path.GetFileName(assembly), Assert.Single(metadata.GetModules()).Name);
                    }
                    else
                    {
                        Assert.Empty(references);
                    }
                }
            }
        }

        [Fact]
        public void CommonUtilities_TestGetAssemblyFromCompilation_Failure()
        {

            string code = @"using System;
                            namespace Sample {
                                public class SampleClass
                                {
                                }
                            }";

            Compilation compilation = GetCompilation(code, Path.GetRandomFileName(), null);
            CompilationResult result = CommonUtilities.GetAssemblyFromCompilation(loadContext, compilation);

            Assert.False(result.Success);
            Assert.True(result.ErrorMessages.Any());
        }

        [Fact(Skip = "test fail")]
        public void CommonUtilities_TestGetAssemblyFromCompilation_MsBuild()
        {
            using (var fileProvider = new TemporaryFileProvider())
            {

                new MsBuildProjectSetupHelper().SetupProjects(fileProvider, _outputHelper);
                var path = Path.Combine(fileProvider.Root, "Root", MsBuildProjectStrings.RootProjectName);

                var projectContext = GetProjectContext(path, true);

                var references = projectContext.CompilationAssemblies.SelectMany(c => c.GetMetadataReference());
                var code = @"using System;
                            namespace Sample {
                                public class SampleClass
                                {
                                }
                            }";

                var compilation = GetCompilation(code, Path.GetRandomFileName(), references);
                var result = CommonUtilities.GetAssemblyFromCompilation(loadContext, compilation);

                Assert.True(result.Success);
                Assert.True(result.Assembly.DefinedTypes.Where(_ => _.Name == "SampleClass").Any());
            }
        }


        private Compilation GetCompilation(string content, string assemblyName, IEnumerable<MetadataReference> references, OutputKind outputKind = OutputKind.DynamicallyLinkedLibrary)
        {
            return CSharpCompilation.Create(assemblyName,
                            new[] { CSharpSyntaxTree.ParseText(content) },
                            references,
                            new CSharpCompilationOptions(outputKind));
        }
    }
}
