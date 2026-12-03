// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Identity;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class IdentityHelperTests
    {
        [Theory]
        [InlineData("\n", "\"", "navbar-collapse collapse d-sm-inline-flex flex-sm-row-reverse", true)]
        [InlineData("\r\n", "\"", "navbar-collapse collapse d-sm-inline-flex flex-sm-row-reverse", true)]
        [InlineData("\n", "'", "collapse navbar-collapse", false)]
        [InlineData("\n", "\"", "navbar-collapse collapse d-sm-inline-flex justify-content-between", false)]
        [InlineData("\r\n", "\"", "navbar-collapse collapse d-sm-inline-flex justify-content-between", false)]
        public void AddLoginPartialToLayout_InsertsInsideNavbarAndIsIdempotent(string newline, string quote, string classes, bool reversed)
        {
            string opening = $"        <div class={quote}{classes}{quote}>";
            string navigation = "            <ul class=\"navbar-nav flex-grow-1\"><li>Home</li></ul>";
            string comments = "<!-- <partial name=\"_LoginPartial\" /> -->" + newline
                + "@*" + newline + "<div class=\"navbar-collapse\">" + newline + "</div>" + newline + "*@" + newline;
            string layout = comments + string.Join(newline, "<nav>", opening, navigation, "        </div>", "</nav>");
            string partial = "            <partial name=\"_LoginPartial\" />";
            string expected = comments + string.Join(newline, "<nav>", opening,
                reversed ? partial : navigation, reversed ? navigation : partial, "        </div>", "</nav>");
            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            var logger = new Mock<ILogger>(MockBehavior.Strict);
            const string layoutPath = "custom-layout.cshtml";
            fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
            fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(() => layout);
            fileSystem.Setup(f => f.WriteAllText(layoutPath, expected)).Callback<string, string>((_, content) => layout = content);

            IdentityHelper.AddLoginPartialToLayout(fileSystem.Object, layoutPath, logger.Object);
            IdentityHelper.AddLoginPartialToLayout(fileSystem.Object, layoutPath, logger.Object);

            Assert.Equal(expected, layout);
            fileSystem.Verify(f => f.WriteAllText(layoutPath, expected), Times.Once);
        }

        [Theory]
        [InlineData("<partial name=\"_LoginPartial\" />")]
        [InlineData("<partial name='_LoginPartial' />")]
        [InlineData("@await Html.PartialAsync(\"_LoginPartial\")")]
        [InlineData("@{ await Html.RenderPartialAsync(\"_LoginPartial\"); }")]
        public void AddLoginPartialToLayout_PreservesExistingReference(string reference)
        {
            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            var logger = new Mock<ILogger>(MockBehavior.Strict);
            const string layoutPath = "layout.cshtml";
            fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
            fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(
                "<div class=\"navbar-collapse collapse\">\n" + reference + "\n</div>");

            IdentityHelper.AddLoginPartialToLayout(fileSystem.Object, layoutPath, logger.Object);

            fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData(false, "")]
        [InlineData(true, "<main>@RenderBody()</main>")]
        [InlineData(true, "<div class=\"not-navbar-collapse\">\n</div>")]
        [InlineData(true, "<!--\n<div class=\"navbar-collapse\">\n</div>\n-->")]
        [InlineData(true, "@*\n<div class=\"navbar-collapse\">\n</div>\n*@")]
        [InlineData(true, "<div class=\"navbar-collapse\">\n</div>\n<div class=\"navbar-collapse\">\n</div>")]
        [InlineData(true, "<div class=\"navbar-collapse\">\n    <div>Custom content</div>\n</div>")]
        [InlineData(true, "<div class=\"navbar-collapse\">\n<ul></ul>")]
        public void AddLoginPartialToLayout_ReportsLayoutsThatCannotBeSafelyUpdated(bool exists, string layout)
        {
            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            var logger = new Mock<ILogger>(MockBehavior.Strict);
            const string layoutPath = "layout.cshtml";
            fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(exists);
            fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(layout);
            string message = string.Format(MessageStrings.AddLoginPartialToLayout, layoutPath);
            logger.Setup(l => l.LogMessage(message));

            IdentityHelper.AddLoginPartialToLayout(fileSystem.Object, layoutPath, logger.Object);

            fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
            logger.Verify(l => l.LogMessage(message), Times.Once);
        }

        [Theory]
        [MemberData(nameof(GetClassNameFromTypeNameTestData))]
        public void GetClassNameFromTypeNameTest(string typeName, string expectedClassName)
        {
            Assert.Equal(expectedClassName, IdentityHelper.GetClassNameFromTypeName(typeName));
        }

        public static IEnumerable<object[]> GetClassNameFromTypeNameTestData
        {
            get
            {
                return new[]
                {
                    new object[] { "Project.Namespace.SubNamespace.ClassName", "ClassName"},
                    new object[] { "Project.Namespace.SubNamespace", "SubNamespace"},
                    new object[] { "Project.Namespace", "Namespace"},
                    new object[] { "Project", "Project"},
                    new object[] { "", ""},
                };
            }
        }
    }
}
