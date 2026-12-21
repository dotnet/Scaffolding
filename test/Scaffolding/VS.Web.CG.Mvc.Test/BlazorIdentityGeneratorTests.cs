// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.IO;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Blazor;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class BlazorIdentityGeneratorTests
    {
        [Fact]
        public void GetTemplateDestinationPath_UsesProjectDirectoryRegardlessOfRootNamespace()
        {
            // Project folder "app" with root namespace "BlazorIdentitySmoke" (issue #4031).
            var projectDirectory = Path.Combine(Path.GetTempPath(), "app");

            var result = BlazorIdentityGenerator.GetTemplateDestinationPath(projectDirectory, "Pages.Login", ".razor");

            Assert.Equal(Path.Combine(projectDirectory, "Components", "Account", "Pages", "Login.razor"), result);
            Assert.DoesNotContain("BlazorIdentitySmoke", result);
        }
    }
}
