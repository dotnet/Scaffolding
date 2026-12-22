// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.IO;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Blazor;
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
    }
}
