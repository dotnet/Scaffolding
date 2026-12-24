// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.IO;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Xunit;

namespace Microsoft.DotNet.Scaffolding.Shared.Tests
{
    public class BlazorProjectHelperTests
    {
        [Theory]
        [InlineData("builder.Services.AddServerSideBlazor(); app.MapBlazorHub();", true)]
        [InlineData("MapBlazorHub();", true)]
        [InlineData("// app.MapBlazorHub();\nvar text = \"AddServerSideBlazor()\";", false)]
        [InlineData("#if false\napp.MapBlazorHub();\n#endif", false)]
        [InlineData("builder.Services.AddRazorComponents(); app.MapRazorComponents<App>();", false)]
        [InlineData("builder.Services.AddServerSideBlazor(); app.MapRazorComponents<App>();", false)]
        public void IsClassicBlazorServer_InspectsInvocations(string source, bool expected)
        {
            var directory = Path.GetFullPath("Blazor.Identity");
            var path = Path.Combine(directory, "Hosting", "HostingExtensions.cs");

            Assert.Equal(expected, BlazorProjectHelper.IsClassicBlazorServer(new[] { path }, CSharpParseOptions.Default, _ => source));
        }

        [Theory]
        [InlineData(false)]
        [InlineData(true)]
        public void IsClassicBlazorServer_CombinesHostingAcrossFiles(bool reverseOrder)
        {
            var directory = Path.GetFullPath("Blazor.Identity");
            var files = new Dictionary<string, string>
            {
                [Path.Combine(directory, "Program.cs")] = "builder.Services.AddServerSideBlazor();",
                [Path.Combine(directory, "Hosting", "Endpoints.cs")] = "app.MapRazorComponents<App>();"
            };
            var paths = new List<string>(files.Keys);
            if (reverseOrder)
            {
                paths.Reverse();
            }

            Assert.False(BlazorProjectHelper.IsClassicBlazorServer(paths, CSharpParseOptions.Default, path => files[path]));
        }

        [Theory]
        [InlineData(false, true)]
        [InlineData(true, false)]
        public void IsClassicBlazorServer_UsesProjectPreprocessorSymbols(bool useModernHosting, bool expected)
        {
            var options = useModernHosting ? CSharpParseOptions.Default.WithPreprocessorSymbols("MODERN_HOSTING") : CSharpParseOptions.Default;
            const string source = """
                builder.Services.AddServerSideBlazor();
                #if MODERN_HOSTING
                app.MapRazorComponents<App>();
                #endif
                """;

            Assert.Equal(expected, BlazorProjectHelper.IsClassicBlazorServer(new[] { "Hosting.cs" }, options, _ => source));
        }

        [Theory]
        [InlineData(null, null, null, "Blazor.Identity.Shared.MainLayout")]
        [InlineData("@namespace Custom.Layouts\n", null, null, "Custom.Layouts.MainLayout")]
        [InlineData(null, "@namespace Custom.Shared\n", null, "Custom.Shared.MainLayout")]
        [InlineData(null, null, "@namespace Custom\n", "Custom.Shared.MainLayout")]
        [InlineData("@namespace Explicit\n", "@namespace Ignored\n", "@namespace IgnoredRoot\n", "Explicit.MainLayout")]
        [InlineData("@*\n@namespace Ignored\n*@\n", null, null, "Blazor.Identity.Shared.MainLayout")]
        [InlineData(null, "@*\n@namespace Ignored\n*@\n", "@namespace Actual\n", "Actual.Shared.MainLayout")]
        [InlineData("@* comment *@ @namespace Actual @* trailing comment *@\n", null, null, "Actual.MainLayout")]
        [InlineData("@* comment\n*@ @namespace Actual\n", null, null, "Actual.MainLayout")]
        public void GetServerLayoutNamespace_ResolvesSharedLayoutAndImports(
            string layoutDirective, string sharedImports, string rootImports, string expected)
        {
            var directory = Path.GetFullPath("Blazor.Identity");
            var files = new Dictionary<string, string>
            {
                [Path.Combine(directory, "Shared", "MainLayout.razor")] = layoutDirective + "@inherits LayoutComponentBase\n@Body"
            };
            if (sharedImports is not null)
            {
                files[Path.Combine(directory, "Shared", "_Imports.razor")] = sharedImports;
            }
            if (rootImports is not null)
            {
                files[Path.Combine(directory, "_Imports.razor")] = rootImports;
            }

            Assert.Equal(expected, BlazorProjectHelper.GetServerLayoutNamespace(
                directory, "Blazor.Identity", files.ContainsKey, path => files[path]));
        }
    }
}
