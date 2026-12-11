// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Xunit;

namespace Microsoft.DotNet.Scaffolding.Shared.Tests
{
    public class ProjectContextExtensionsTests
    {
        [Fact]
        public void AddPackageDependencies_PreservesSourceGeneratorInputs()
        {
            var context = new CommonProjectContext
            {
                CompilationAssemblies = Array.Empty<ResolvedReference>(),
                TargetFramework = "net9.0",
                Analyzers = new[] { @"C:\analyzers\Generator.dll" },
                AdditionalFiles = new[] { @"C:\project\template.typedid" },
                AnalyzerConfigFiles = new[] { @"C:\project\obj\Project.GeneratedMSBuildEditorConfig.editorconfig" },
                DefineConstants = "TRACE;DEBUG;NET9_0_OR_GREATER",
                LangVersion = "13.0"
            };

            var result = Assert.IsType<CommonProjectContext>(context.AddPackageDependencies(projectAssetsFile: null));

            Assert.Equal(context.Analyzers, result.Analyzers);
            Assert.Equal(context.AdditionalFiles, result.AdditionalFiles);
            Assert.Equal(context.AnalyzerConfigFiles, result.AnalyzerConfigFiles);
            Assert.Equal(context.DefineConstants, result.DefineConstants);
            Assert.Equal(context.LangVersion, result.LangVersion);
        }
    }
}
