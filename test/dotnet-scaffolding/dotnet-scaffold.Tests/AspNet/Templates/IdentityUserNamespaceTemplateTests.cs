// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Common;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Models;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Templates;

public class IdentityUserNamespaceTemplateTests
{
    [Theory]
    [InlineData("Microsoft.AspNetCore.Identity", new[] { "using Microsoft.AspNetCore.Identity;" })]
    [InlineData("", new[] { "using Microsoft.AspNetCore.Identity;" })]
    [InlineData("MyApp.Data", new[] { "using Microsoft.AspNetCore.Identity;", "using MyApp.Data;" })]
    public void PageModel_ImportsUserNamespaceOnlyWhenNeeded(string userNamespace, string[] expectedIdentityUsings)
    {
        var template = new Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net11.Identity.Pages.Account.LogoutModel
        {
            Session = new Dictionary<string, object> { { "Model", CreateModel(userNamespace) } }
        };
        template.Initialize();

        var usings = template.TransformText().Split('\n')
            .Select(line => line.Trim())
            .Where(line => line.StartsWith("using ") && (line.Contains("Identity;") || line.Contains("MyApp.Data") || line == "using ;"));

        Assert.Equal(expectedIdentityUsings, usings);
    }

    [Theory]
    [InlineData("", false)]
    [InlineData("MyApp.Data", true)]
    public void RazorImports_OmitEmptyUserNamespace(string userNamespace, bool expectUserUsing)
    {
        var template = new Microsoft.DotNet.Tools.Scaffold.AspNet.Templates.net11.BlazorIdentity.Pages._Imports
        {
            Session = new Dictionary<string, object> { { "Model", CreateModel(userNamespace) } }
        };
        template.Initialize();

        var result = template.TransformText();

        Assert.DoesNotContain("@using \r\n", result);
        Assert.Equal(expectUserUsing, result.Contains("@using MyApp.Data\r\n"));
    }

    private static IdentityModel CreateModel(string userNamespace) => new()
    {
        ProjectInfo = new ProjectInfo(Path.Combine("test", "MyApp.csproj")),
        IdentityNamespace = "MyApp.Areas.Identity",
        BaseOutputPath = "output",
        UserClassName = string.IsNullOrEmpty(userNamespace) || userNamespace == "MyApp.Data" ? "AppUser" : "IdentityUser",
        UserClassNamespace = userNamespace,
        DbContextInfo = new DbContextInfo()
    };
}
