// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.Collections.Generic;
using System.IO;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.BlazorIdentity;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class BlazorIdentityHelperTests
    {
        [Theory]
        [InlineData("builder.Services.AddServerSideBlazor(); app.MapBlazorHub();", true)]
        [InlineData("MapBlazorHub();", true)]
        [InlineData("// app.MapBlazorHub();\nvar text = \"AddServerSideBlazor()\";", false)]
        [InlineData("builder.Services.AddRazorComponents(); app.MapRazorComponents<App>();", false)]
        [InlineData("builder.Services.AddServerSideBlazor(); app.MapRazorComponents<App>();", false)]
        public void IsClassicBlazorServer_InspectsInvocations(string source, bool expected)
        {
            Assert.Equal(expected, BlazorIdentityHelper.IsClassicBlazorServer(CSharpSyntaxTree.ParseText(source).GetRoot()));
        }

        [Theory]
        [MemberData(nameof(BlazorIdentityFiles))]
        public void GetFormattedRelativeIdentityFileTest(string fullFileName, string expected)
        {
            // Arrange
            fullFileName = fullFileName.Replace('/', Path.DirectorySeparatorChar);

            // Act
            string result = BlazorIdentityHelper.GetFormattedRelativeIdentityFile(fullFileName);

            // Assert
            Assert.Equal(expected, result);
        }

        [Fact]
        public void GetBlazorIdentityFiles_ReturnsDistinctRelativeIdentifiers()
        {
            // Arrange
            var templateFolder = Path.Combine(Path.GetTempPath(), "Templates", "BlazorIdentity");
            var files = new[]
            {
                Path.Combine(templateFolder, "Pages", "Login.tt"),
                Path.Combine(templateFolder, "Pages", "Manage", "Login.tt"),
                Path.Combine(templateFolder, "Shared", "RedirectToLogin.tt"),
                Path.Combine(templateFolder, "IdentityRedirectManager.tt")
            };
            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            fileSystem.Setup(f => f.DirectoryExists(templateFolder)).Returns(true);
            fileSystem.Setup(f => f.EnumerateFiles(templateFolder, "*.tt", SearchOption.AllDirectories)).Returns(files);

            // Act
            var result = BlazorIdentityHelper.GetBlazorIdentityFiles(fileSystem.Object, new[] { templateFolder });

            // Assert
            Assert.Equal(files.Length, result.Count);
            Assert.Equal(files[0], result["Pages.Login"]);
            Assert.Equal(files[1], result["Pages.Manage.Login"]);
            Assert.Equal(files[2], result["Shared.RedirectToLogin"]);
            Assert.Equal(files[3], result["IdentityRedirectManager"]);
        }

        public static IEnumerable<object[]> BlazorIdentityFiles
        {
            get
            {
                return new[]
                {
                    new object[] { "Some/Path/Templates/BlazorIdentity/file.tt", "file" },
                    new object[] { "Some/Path/Templates/BlazorIdentity/Pages/file.tt", "Pages.file" },
                    new object[] { "Some/Path/Templates/BlazorIdentity/Pages/Manage/file.tt", "Pages.Manage.file" },
                    new object[] { "Some/Path/Templates/BlazorIdentity/Pages/Manage/Passkeys.tt", "Pages.Manage.Passkeys" },
                    new object[] { "Some/Path/Templates/BlazorIdentity/Pages/Manage/RenamePasskey.tt", "Pages.Manage.RenamePasskey" },
                    new object[] { "Some/Path/Templates/BlazorIdentity/Shared/PasskeySubmit.tt", "Shared.PasskeySubmit" },
                    new object[] { "Some/Path/Templates/BlazorIdentity/PasskeyInputModel.tt", "PasskeyInputModel" },
                    new object[] { "Some/Path/Templates/BlazorIdentity/PasskeyOperation.tt", "PasskeyOperation" },
                    new object[] { "Some/Path/Templates/BlazorIdentity/Thing/file.tt", "Thing.file" },
                    new object[] { "Some/Path/Templates/Thing/file.tt", "" },
                };
            }
        }
    }
}
