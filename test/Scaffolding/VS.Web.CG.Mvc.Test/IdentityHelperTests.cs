// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Reflection;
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
        [InlineData(false, 1)]
        [InlineData(true, 0)]
        public void CodeGenCommand_ReportsLayoutOverwriteFailure(bool force, int expectedExitCode)
        {
            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            fileSystem.Setup(f => f.FileExists("layout.cshtml")).Returns(true);
            fileSystem.Setup(f => f.ReadAllText("layout.cshtml")).Returns("<div class=\"navbar-collapse\">\n</div>");
            var generator = new LayoutGenerator(fileSystem.Object);
            var descriptor = new Mock<CodeGeneratorDescriptor>(typeof(LayoutGenerator).GetTypeInfo(), new Mock<IServiceProvider>().Object);
            descriptor.SetupGet(d => d.CodeGeneratorInstance).Returns(generator);
            descriptor.SetupGet(d => d.Name).Returns("identity");
            descriptor.SetupGet(d => d.CodeGeneratorAction).Returns(
                new ActionDescriptor(descriptor.Object, typeof(LayoutGenerator).GetMethod(nameof(LayoutGenerator.GenerateCode))));
            var locator = new Mock<ICodeGeneratorLocator>();
            locator.Setup(l => l.GetCodeGenerator("identity")).Returns(descriptor.Object);
            var logger = new Mock<ILogger>();
            var command = new CodeGenCommand(logger.Object, locator.Object);

            int exitCode = command.Execute(force ? new[] { "identity", "--force" } : new[] { "identity" });

            Assert.Equal(expectedExitCode, exitCode);
            logger.Verify(l => l.LogMessage(It.Is<string>(m => m.Contains("--force")), LogMessageLevel.Error),
                force ? Times.Never() : Times.Once());
        }

        private sealed class LayoutGenerator
        {
            private readonly IFileSystem _fileSystem;

            public LayoutGenerator(IFileSystem fileSystem)
            {
                _fileSystem = fileSystem;
            }

            public Task GenerateCode(IdentityGeneratorCommandLineModel model)
            {
                IdentityHelper.GetLayoutWithLoginPartial(_fileSystem, "layout.cshtml", model.Force);
                return Task.CompletedTask;
            }
        }

        [Theory]
        [InlineData("\n", "\"", "navbar-collapse collapse d-sm-inline-flex flex-sm-row-reverse", true)]
        [InlineData("\r\n", "\"", "navbar-collapse collapse d-sm-inline-flex flex-sm-row-reverse", true)]
        [InlineData("\n", "'", "collapse navbar-collapse", false)]
        [InlineData("\n", "\"", "navbar-collapse collapse d-sm-inline-flex justify-content-between", false)]
        [InlineData("\r\n", "\"", "navbar-collapse collapse d-sm-inline-flex justify-content-between", false)]
        public void GetLayoutWithLoginPartial_InsertsInsideNavbarAndIsIdempotent(string newline, string quote, string classes, bool reversed)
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
            const string layoutPath = "custom-layout.cshtml";
            fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
            fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(() => layout);

            string updatedLayout = IdentityHelper.GetLayoutWithLoginPartial(fileSystem.Object, layoutPath, force: true);

            Assert.Equal(expected, updatedLayout);
            layout = updatedLayout;
            Assert.Null(IdentityHelper.GetLayoutWithLoginPartial(fileSystem.Object, layoutPath, force: false));
            fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData("<partial name=\"_LoginPartial\" />")]
        [InlineData("<partial name='_LoginPartial' />")]
        [InlineData("<PARTIAL NAME=\"_LoginPartial\" />")]
        [InlineData("<partial id=\"login\" name=\"_LoginPartial.cshtml\" />")]
        [InlineData("<partial name=\"~/Views/Shared/_LoginPartial.cshtml\" />")]
        [InlineData("<div><partial name=\"_LoginPartial\" /></div>")]
        [InlineData("@await Html.PartialAsync(\"_LoginPartial\")")]
        [InlineData("@await Html.PartialAsync(\"/Views/Shared/_LoginPartial.cshtml\")")]
        [InlineData("@(await Html.PartialAsync(\"_LoginPartial\"))")]
        [InlineData("@(Html.Partial(\"_LoginPartial\", Model))")]
        [InlineData("@((await Html.PartialAsync (\"~/Views/Shared/_LoginPartial.cshtml\", Model)))")]
        [InlineData("@if (result.Success) { await Html.RenderPartialAsync(\"_LoginPartial\"); }")]
        [InlineData("@if (result.Success)\n{\n    await Html.RenderPartialAsync(\"_LoginPartial\");\n}\nelse\n{\n    throw new InvalidOperationException(\"Missing partial\");\n}")]
        [InlineData("@if (result.Success) { Html.RenderPartial(\"_LoginPartial\"); }")]
        [InlineData("@if (result.Success) { var values = new List<string>(); await Html.RenderPartialAsync (\"_LoginPartial\"); }")]
        [InlineData("@if (!result.Success) { <span>No user</span> } /* fallback */ else { await Html.RenderPartialAsync(\"_LoginPartial\"); }")]
        [InlineData("@if (result.Success) { <div>@if (User != null) { await Html.RenderPartialAsync(\"_LoginPartial\"); }</div> }")]
        [InlineData("@{ await Html.RenderPartialAsync(\"_LoginPartial\"); }")]
        [InlineData("@Html.Partial(\"_LoginPartial\", Model)")]
        [InlineData("@{ Html.RenderPartial(\"_LoginPartial\"); }")]
        public void GetLayoutWithLoginPartial_PreservesExistingReference(string reference)
        {
            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            const string layoutPath = "layout.cshtml";
            fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
            fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(
                "<div class=\"navbar-collapse collapse\">\n" + reference + "\n</div>");

            Assert.Null(IdentityHelper.GetLayoutWithLoginPartial(fileSystem.Object, layoutPath, force: false));
            Assert.Null(IdentityHelper.GetLayoutWithLoginPartial(fileSystem.Object, layoutPath, force: true));

            fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData("<p>It's our site.</p>", "<footer>Here's the footer.</footer>", false)]
        [InlineData("<p>It's our site.</p>", "<footer>Here's the footer.</footer>", true)]
        [InlineData("<p>Our \"site</p>", "<footer>footer\" text.</footer>", false)]
        [InlineData("<p>Our \"site</p>", "<footer>footer\" text.</footer>", true)]
        [InlineData("@using System\n@if (true) {\n<p>It's our site.</p>", "<footer>Here's the footer.</footer>\n}", false)]
        [InlineData("@using System\n@if (true) {\n<p>It's our site.</p>", "<footer>Here's the footer.</footer>\n}", true)]
        public void GetLayoutWithLoginPartial_PreservesQuotedMarkupAroundNavbar(
            string before, string after, bool existingPartial)
        {
            const string partial = "    <partial name=\"_LoginPartial\" />\n";
            string layout = before + "\n<div class=\"navbar-collapse\">\n" +
                (existingPartial ? partial : "") + "</div>\n" + after;
            string expected = before + "\n<div class=\"navbar-collapse\">\n" + partial + "</div>\n" + after;
            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            const string layoutPath = "layout.cshtml";
            fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
            fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(() => layout);

            string updatedLayout = IdentityHelper.GetLayoutWithLoginPartial(fileSystem.Object, layoutPath, force: true);

            if (existingPartial)
            {
                Assert.Null(updatedLayout);
            }
            else
            {
                Assert.Equal(expected, updatedLayout);
                layout = updatedLayout;
            }

            Assert.Null(IdentityHelper.GetLayoutWithLoginPartial(fileSystem.Object, layoutPath, force: false));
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
        [InlineData(true, "<div class=\"navbar-collapse flex-sm-row-reverse\">\n<ul></ul>")]
        public void GetLayoutWithLoginPartial_RejectsLayoutsThatCannotBeSafelyUpdated(bool exists, string layout)
        {
            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            const string layoutPath = "layout.cshtml";
            fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(exists);
            fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(layout);
            string message = string.Format(MessageStrings.AddLoginPartialToLayout, layoutPath);

            var exception = Assert.Throws<InvalidOperationException>(() =>
                IdentityHelper.GetLayoutWithLoginPartial(fileSystem.Object, layoutPath, force: true));

            Assert.Equal(message, exception.Message);
            fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Fact]
        public void GetLayoutWithLoginPartial_RequiresForceBeforeChangingAnExistingLayout()
        {
            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            const string layoutPath = "layout.cshtml";
            fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
            fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns("<div class=\"navbar-collapse\">\n</div>");

            var exception = Assert.Throws<InvalidOperationException>(() =>
                IdentityHelper.GetLayoutWithLoginPartial(fileSystem.Object, layoutPath, force: false));

            Assert.Equal(string.Format(MessageStrings.UseForceOption, layoutPath), exception.Message);
            fileSystem.Verify(f => f.WriteAllText(It.IsAny<string>(), It.IsAny<string>()), Times.Never);
        }

        [Theory]
        [InlineData("<p>_LoginPartial</p>")]
        [InlineData("@{ var name = \"_LoginPartial\"; }")]
        [InlineData("<partial name=\"_LoginPartialOther\" />")]
        [InlineData("<partial data-name=\"_LoginPartial\" name=\"Other\" />")]
        [InlineData("@{ var example = \"@await Html.PartialAsync(\\\"_LoginPartial\\\")\"; }")]
        [InlineData("@{ var example = \"@(await Html.PartialAsync(\\\"_LoginPartial\\\"))\"; }")]
        [InlineData("@* @(await Html.PartialAsync(\"_LoginPartial\")) *@")]
        [InlineData("@if (true) { /* await Html.RenderPartialAsync(\"_LoginPartial\"); */ }")]
        [InlineData("@if (true) { var example = \"await Html.RenderPartialAsync(\\\"_LoginPartial\\\");\"; }")]
        [InlineData("@if (true) { <div>@if (true) { <span>It's ours.</span> }</div> var example = \"<partial name='_LoginPartial' />\"; }")]
        [InlineData("@if (true) { } /* fallback */ else { var example = \"<partial name='_LoginPartial' />\"; }")]
        [InlineData("@if (true) { } // fallback\nelse { var example = \"<partial name='_LoginPartial' />\"; }")]
        [InlineData("@Html.Raw(\"<partial name='_LoginPartial' />\")")]
        [InlineData("@await ExampleAsync(\"<partial name='_LoginPartial' />\")")]
        [InlineData("@functions { private string Example() => \"<partial name='_LoginPartial' />\"; }")]
        [InlineData("@{ var example = @\"await Html.RenderPartialAsync(\"\"_LoginPartial\"\");\"; }")]
        [InlineData("@{ var example = \"\"\"\n@if (true) { await Html.RenderPartialAsync(\"_LoginPartial\"); }\n\"\"\"; }")]
        [InlineData("@{ await Html.PartialAsync(\"_LoginPartial\"); }")]
        [InlineData("@@await Html.PartialAsync(\"_LoginPartial\")")]
        [InlineData("@{ var example = \"<partial name='_LoginPartial' />\"; }")]
        [InlineData("@{ var example = \"\"\"\n<partial name=\"_LoginPartial\" />\n\"\"\"; }")]
        [InlineData("<div data-example='><partial name=\"_LoginPartial\" />'></div>")]
        [InlineData("@{\n/*\n<partial name=\"_LoginPartial\" />\n*/\n}")]
        [InlineData("<script>const example = '<partial name=\"_LoginPartial\" />';</script>")]
        public void GetLayoutWithLoginPartial_DoesNotMistakeTextForRendering(string text)
        {
            var fileSystem = new Mock<IFileSystem>(MockBehavior.Strict);
            const string layoutPath = "layout.cshtml";
            string layout = text + "\n<div class=\"navbar-collapse\">\n</div>";
            fileSystem.Setup(f => f.FileExists(layoutPath)).Returns(true);
            fileSystem.Setup(f => f.ReadAllText(layoutPath)).Returns(layout);

            string updatedLayout = IdentityHelper.GetLayoutWithLoginPartial(fileSystem.Object, layoutPath, force: true);

            Assert.Equal(layout.Replace("\n</div>", "\n    <partial name=\"_LoginPartial\" />\n</div>"), updatedLayout);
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
