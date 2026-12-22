// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.DotNet.Scaffolding.Shared.ProjectModel;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGeneration.DotNet;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating.Compilation;
using Microsoft.VisualStudio.Web.CodeGeneration.Utils;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Identity;
using Xunit;

namespace Microsoft.DotNet.Scaffold.Tests.AspNet.Templates;

public class LegacyIdentityRegisterTemplateTests
{
    [Theory]
    [InlineData("4", false, false)]
    [InlineData("4", false, true)]
    [InlineData("4", true, false)]
    [InlineData("4", true, true)]
    [InlineData("5", false, false)]
    [InlineData("5", false, true)]
    [InlineData("5", true, false)]
    [InlineData("5", true, true)]
    public async Task RegisterTemplateUsesConfiguredVarPreferences(
        string bootstrapVersion,
        bool preferVarElsewhere,
        bool preferVarWhenTypeIsApparent)
    {
        string templatePath = Path.Combine(
            GetRepoRoot(),
            "src",
            "Scaffolding",
            "VS.Web.CG.Mvc",
            "Templates",
            "Identity",
            $"Bootstrap{bootstrapVersion}",
            "Pages",
            "Account",
            "Account.Register.cs.cshtml");
        string templateContent = File.ReadAllText(templatePath);
        var model = new IdentityGeneratorTemplateModel2
        {
            Namespace = "TestApp",
            UserClass = "IdentityUser",
            UserClassNamespace = "Microsoft.AspNetCore.Identity",
            PreferVarElsewhere = preferVarElsewhere,
            PreferVarWhenTypeIsApparent = preferVarWhenTypeIsApparent
        };
        string trustedPlatformAssemblies = AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES") as string
            ?? throw new InvalidOperationException("The trusted platform assembly list is unavailable.");
        var context = new CommonProjectContext
        {
            CompilationAssemblies = trustedPlatformAssemblies
                .Split(Path.PathSeparator)
                .Append(typeof(RazorTemplateBase).Assembly.Location)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .Select(path => new ResolvedReference(Path.GetFileNameWithoutExtension(path), path))
        };
        var application = new ApplicationInfo("TestApp", Path.GetTempPath());
        var compilation = new RoslynCompilationService(application, new DefaultAssemblyLoadContext(), context);

        var templateResult = await new RazorTemplating(compilation).RunTemplateAsync(templateContent, model);

        Assert.Null(templateResult.ProcessingException);
        string userType = bootstrapVersion == "4"
            ? (preferVarWhenTypeIsApparent ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityUser")
            : (preferVarElsewhere ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityUser");
        Assert.Contains($"{userType} user = ", templateResult.GeneratedText);
        Assert.Contains(
            $"{(preferVarElsewhere ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityResult")} result = await _userManager.CreateAsync(user, Input.Password);",
            templateResult.GeneratedText);
        Assert.Contains($"{(preferVarElsewhere ? "var" : "string")} code = await _userManager.GenerateEmailConfirmationTokenAsync(user);", templateResult.GeneratedText);
        Assert.Contains($"{(preferVarElsewhere ? "var" : "string")} callbackUrl = Url.Page(", templateResult.GeneratedText);
        if (bootstrapVersion == "5")
        {
            Assert.Contains(
                $"{(preferVarElsewhere ? "var" : "string")} userId = await _userManager.GetUserIdAsync(user);",
                templateResult.GeneratedText);
        }
        Assert.Contains(
            $"{(preferVarWhenTypeIsApparent ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityError")} error in result.Errors",
            templateResult.GeneratedText);
    }

    private static string GetRepoRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (!File.Exists(Path.Combine(directory.FullName, "All.sln")))
        {
            directory = directory.Parent ?? throw new DirectoryNotFoundException("Could not locate All.sln.");
        }

        return directory.FullName;
    }
}
