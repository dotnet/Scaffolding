// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.TextTemplating;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Common;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Models;
using Xunit;
using IdentityTemplates = Microsoft.DotNet.Tools.Scaffold.AspNet.Templates;

namespace Microsoft.DotNet.Scaffold.Tests.AspNet.Templates;

public class IdentityRegisterTemplateTests
{
    [Theory]
    [InlineData(typeof(IdentityTemplates.net9.Identity.Pages.Account.RegisterModel), false, false, false)]
    [InlineData(typeof(IdentityTemplates.net9.Identity.Pages.Account.RegisterModel), true, true, true)]
    [InlineData(typeof(IdentityTemplates.net9.Identity.Pages.Account.RegisterModel), true, false, false)]
    [InlineData(typeof(IdentityTemplates.net9.Identity.Pages.Account.RegisterModel), false, true, false)]
    [InlineData(typeof(IdentityTemplates.net9.Identity.Pages.Account.RegisterModel), false, false, true)]
    [InlineData(typeof(IdentityTemplates.net10.Identity.Pages.Account.RegisterModel), false, false, false)]
    [InlineData(typeof(IdentityTemplates.net10.Identity.Pages.Account.RegisterModel), true, true, true)]
    [InlineData(typeof(IdentityTemplates.net10.Identity.Pages.Account.RegisterModel), true, false, false)]
    [InlineData(typeof(IdentityTemplates.net10.Identity.Pages.Account.RegisterModel), false, true, false)]
    [InlineData(typeof(IdentityTemplates.net10.Identity.Pages.Account.RegisterModel), false, false, true)]
    [InlineData(typeof(IdentityTemplates.net11.Identity.Pages.Account.RegisterModel), false, false, false)]
    [InlineData(typeof(IdentityTemplates.net11.Identity.Pages.Account.RegisterModel), true, true, true)]
    [InlineData(typeof(IdentityTemplates.net11.Identity.Pages.Account.RegisterModel), true, false, false)]
    [InlineData(typeof(IdentityTemplates.net11.Identity.Pages.Account.RegisterModel), false, true, false)]
    [InlineData(typeof(IdentityTemplates.net11.Identity.Pages.Account.RegisterModel), false, false, true)]
    public void RegisterModelTemplate_UsesConfiguredVarPreferences(
        Type templateType,
        bool preferVarElsewhere,
        bool preferVarWhenTypeIsApparent,
        bool preferVarForBuiltInTypes)
    {
        var model = new IdentityModel
        {
            DbContextInfo = new DbContextInfo { DbContextNamespace = "TestApp.Data" },
            ProjectInfo = new Microsoft.DotNet.Tools.Scaffold.AspNet.Common.ProjectInfo(Path.Combine("TestApp", "TestApp.csproj")),
            IdentityNamespace = "TestApp.Areas.Identity",
            UserClassName = "IdentityUser",
            UserClassNamespace = "Microsoft.AspNetCore.Identity",
            DbContextNamespace = "TestApp.Data",
            BaseOutputPath = "TestApp",
            PreferVarElsewhere = preferVarElsewhere,
            PreferVarWhenTypeIsApparent = preferVarWhenTypeIsApparent,
            PreferVarForBuiltInTypes = preferVarForBuiltInTypes
        };
        string result = TransformTemplate(templateType, model);

        Assert.Contains(
            $"{(preferVarElsewhere ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityResult")} result = await _userManager.CreateAsync(user, Input.Password);",
            result);
        Assert.Contains(
            $"{(preferVarElsewhere ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityUser")} user = CreateUser();",
            result);
        Assert.Contains($"{(preferVarForBuiltInTypes ? "var" : "string")} userId = await _userManager.GetUserIdAsync(user);", result);
        Assert.Contains($"{(preferVarForBuiltInTypes ? "var" : "string")} code = await _userManager.GenerateEmailConfirmationTokenAsync(user);", result);
        Assert.Contains($"{(preferVarForBuiltInTypes ? "var" : "string")} callbackUrl = Url.Page(", result);
        Assert.Contains(
            $"foreach ({(preferVarElsewhere ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityError")} error in result.Errors)",
            result);
    }

    [Fact]
    public void RegisterModelTemplate_CompilesWithConflictingIdentityResultType()
    {
        var model = new IdentityModel
        {
            DbContextInfo = new DbContextInfo { DbContextNamespace = "TestApp.Data" },
            ProjectInfo = new Microsoft.DotNet.Tools.Scaffold.AspNet.Common.ProjectInfo(Path.Combine("TestApp", "TestApp.csproj")),
            IdentityNamespace = "TestApp.Areas.Identity",
            UserClassName = "IdentityUser",
            UserClassNamespace = "Microsoft.AspNetCore.Identity",
            DbContextNamespace = "TestApp.Data",
            BaseOutputPath = "TestApp",
            PreferVarElsewhere = false,
            PreferVarWhenTypeIsApparent = false,
            PreferVarForBuiltInTypes = false
        };
        string generatedSource = TransformTemplate(typeof(IdentityTemplates.net11.Identity.Pages.Account.RegisterModel), model);
        string collisionSource = """
            namespace TestApp.Areas.Identity.Pages.Account
            {
                public class IdentityResult
                {
                }
            }
            """;
        string trustedPlatformAssemblies = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string
            ?? throw new InvalidOperationException("The trusted platform assembly list is unavailable.");
        var references = trustedPlatformAssemblies
            .Split(Path.PathSeparator)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Select(path => MetadataReference.CreateFromFile(path));
        var compilation = CSharpCompilation.Create(
            "IdentityRegisterCollision",
            new[] { CSharpSyntaxTree.ParseText(generatedSource), CSharpSyntaxTree.ParseText(collisionSource) },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));

        using var assembly = new MemoryStream();
        var emitResult = compilation.Emit(assembly);

        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
    }

    private static string TransformTemplate(Type templateType, IdentityModel model)
    {
        var template = Activator.CreateInstance(templateType);
        var parameters = new Dictionary<string, object> { { "Model", model } };
        if (template is ITextTransformation transformation)
        {
            transformation.Session = parameters;
            transformation.Initialize();
            string result = transformation.TransformText();
            Assert.False(transformation.Errors.HasErrors);
            return result;
        }

        var sharedTransformation = Assert.IsAssignableFrom<Microsoft.DotNet.Scaffolding.Shared.T4Templating.ITextTransformation>(template);
        sharedTransformation.Session = parameters;
        sharedTransformation.Initialize();
        string sharedResult = sharedTransformation.TransformText();
        Assert.False(sharedTransformation.Errors.HasErrors);
        return sharedResult;
    }
}
