// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.DotNet.Scaffolding.TextTemplating;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Common;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Models;
using Xunit;
using IdentityTemplates = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates;

namespace Microsoft.DotNet.Scaffold.Tests.AspNet.Templates;

public class IdentityRegisterTemplateTests
{
    [Theory]
    [InlineData(typeof(IdentityTemplates.net9.Identity.Pages.Account.RegisterModel), false, false)]
    [InlineData(typeof(IdentityTemplates.net9.Identity.Pages.Account.RegisterModel), true, true)]
    [InlineData(typeof(IdentityTemplates.net9.Identity.Pages.Account.RegisterModel), true, false)]
    [InlineData(typeof(IdentityTemplates.net9.Identity.Pages.Account.RegisterModel), false, true)]
    [InlineData(typeof(IdentityTemplates.net10.Identity.Pages.Account.RegisterModel), false, false)]
    [InlineData(typeof(IdentityTemplates.net10.Identity.Pages.Account.RegisterModel), true, true)]
    [InlineData(typeof(IdentityTemplates.net10.Identity.Pages.Account.RegisterModel), true, false)]
    [InlineData(typeof(IdentityTemplates.net10.Identity.Pages.Account.RegisterModel), false, true)]
    [InlineData(typeof(IdentityTemplates.net11.Identity.Pages.Account.RegisterModel), false, false)]
    [InlineData(typeof(IdentityTemplates.net11.Identity.Pages.Account.RegisterModel), true, true)]
    [InlineData(typeof(IdentityTemplates.net11.Identity.Pages.Account.RegisterModel), true, false)]
    [InlineData(typeof(IdentityTemplates.net11.Identity.Pages.Account.RegisterModel), false, true)]
    public void RegisterModelTemplate_UsesConfiguredVarPreferences(
        Type templateType,
        bool preferVarElsewhere,
        bool preferVarWhenTypeIsApparent)
    {
        var model = new IdentityModel
        {
            DbContextInfo = new DbContextInfo { DbContextNamespace = "TestApp.Data" },
            ProjectInfo = new ProjectInfo(Path.Combine("TestApp", "TestApp.csproj")),
            IdentityNamespace = "TestApp.Areas.Identity",
            UserClassName = "IdentityUser",
            UserClassNamespace = "Microsoft.AspNetCore.Identity",
            DbContextNamespace = "TestApp.Data",
            BaseOutputPath = "TestApp",
            PreferVarElsewhere = preferVarElsewhere,
            PreferVarWhenTypeIsApparent = preferVarWhenTypeIsApparent
        };
        var template = Activator.CreateInstance(templateType);
        var parameters = new Dictionary<string, object> { { "Model", model } };
        string result;
        if (template is ITextTransformation transformation)
        {
            transformation.Session = parameters;
            transformation.Initialize();
            result = transformation.TransformText();
            Assert.False(transformation.Errors.HasErrors);
        }
        else
        {
            var sharedTransformation = Assert.IsAssignableFrom<Microsoft.DotNet.Scaffolding.Shared.T4Templating.ITextTransformation>(template);
            sharedTransformation.Session = parameters;
            sharedTransformation.Initialize();
            result = sharedTransformation.TransformText();
            Assert.False(sharedTransformation.Errors.HasErrors);
        }
        Assert.Contains(
            $"{(preferVarElsewhere ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityResult")} result = await _userManager.CreateAsync(user, Input.Password);",
            result);
        Assert.Contains(
            $"{(preferVarElsewhere ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityUser")} user = CreateUser();",
            result);
        Assert.Contains($"{(preferVarElsewhere ? "var" : "string")} userId = await _userManager.GetUserIdAsync(user);", result);
        Assert.Contains($"{(preferVarElsewhere ? "var" : "string")} code = await _userManager.GenerateEmailConfirmationTokenAsync(user);", result);
        Assert.Contains($"{(preferVarElsewhere ? "var" : "string")} callbackUrl = Url.Page(", result);
        Assert.Contains(
            $"foreach ({(preferVarWhenTypeIsApparent ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityError")} error in result.Errors)",
            result);
    }
}
