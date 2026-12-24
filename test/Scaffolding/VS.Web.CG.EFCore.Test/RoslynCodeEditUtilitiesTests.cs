// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.CodeAnalysis.CSharp;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGeneration.EntityFrameworkCore.Test
{
    public class RoslynCodeEditUtilitiesTests
    {
        [Theory]
        [InlineData("using Microsoft .Extensions .DependencyInjection;")]
        [InlineData("using Microsoft./* comment */Extensions.DependencyInjection;")]
        public void AddUsingDirectiveIfNeeded_DoesNotDuplicateExistingNamespace(string source)
        {
            var root = CSharpSyntaxTree.ParseText(source).GetCompilationUnitRoot();

            var result = RoslynCodeEditUtilities.AddUsingDirectiveIfNeeded("Microsoft.Extensions.DependencyInjection", root);

            Assert.Same(root, result);
        }

        [Fact]
        public void AddUsingDirectiveIfNeeded_AddsNamespaceWhenOnlyAliasExists()
        {
            const string source = "using EF = Microsoft .EntityFrameworkCore;";
            var root = CSharpSyntaxTree.ParseText(source).GetCompilationUnitRoot();

            var result = RoslynCodeEditUtilities.AddUsingDirectiveIfNeeded("Microsoft.EntityFrameworkCore", root);

            Assert.Collection(result.Usings,
                alias => Assert.Equal(source, alias.ToString()),
                import => Assert.Equal("using Microsoft.EntityFrameworkCore;", import.ToString()));
        }
    }
}
