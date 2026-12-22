// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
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
    [InlineData("4", false, false, false)]
    [InlineData("4", false, false, true)]
    [InlineData("4", false, true, false)]
    [InlineData("4", false, true, true)]
    [InlineData("4", true, false, false)]
    [InlineData("4", true, false, true)]
    [InlineData("4", true, true, false)]
    [InlineData("4", true, true, true)]
    [InlineData("5", false, false, false)]
    [InlineData("5", false, false, true)]
    [InlineData("5", false, true, false)]
    [InlineData("5", false, true, true)]
    [InlineData("5", true, false, false)]
    [InlineData("5", true, false, true)]
    [InlineData("5", true, true, false)]
    [InlineData("5", true, true, true)]
    public async Task RegisterTemplateUsesConfiguredVarPreferences(
        string bootstrapVersion,
        bool preferVarElsewhere,
        bool preferVarWhenTypeIsApparent,
        bool preferVarForBuiltInTypes)
    {
        var model = CreateModel(preferVarElsewhere, preferVarWhenTypeIsApparent, preferVarForBuiltInTypes);
        string generatedText = await RenderTemplate(bootstrapVersion, model);

        string userType = bootstrapVersion == "4"
            ? (preferVarWhenTypeIsApparent ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityUser")
            : (preferVarElsewhere ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityUser");
        Assert.Contains($"{userType} user = ", generatedText);
        Assert.Contains(
            $"{(preferVarElsewhere ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityResult")} result = await _userManager.CreateAsync(user, Input.Password);",
            generatedText);
        Assert.Contains($"{(preferVarForBuiltInTypes ? "var" : "string")} code = await _userManager.GenerateEmailConfirmationTokenAsync(user);", generatedText);
        Assert.Contains($"{(preferVarForBuiltInTypes ? "var" : "string")} callbackUrl = Url.Page(", generatedText);
        if (bootstrapVersion == "5")
        {
            Assert.Contains(
                $"{(preferVarForBuiltInTypes ? "var" : "string")} userId = await _userManager.GetUserIdAsync(user);",
                generatedText);
        }
        Assert.Contains(
            $"{(preferVarElsewhere ? "var" : "global::Microsoft.AspNetCore.Identity.IdentityError")} error in result.Errors",
            generatedText);
    }

    [Fact]
    public async Task RegisterTemplate_CompilesWithConflictingIdentityResultType()
    {
        string generatedSource = await RenderTemplate("5", CreateModel(false, false, false));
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
            "LegacyIdentityRegisterCollision",
            new[] { CSharpSyntaxTree.ParseText(generatedSource), CSharpSyntaxTree.ParseText(collisionSource) },
            references,
            new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
        using var assembly = new MemoryStream();
        var emitResult = compilation.Emit(assembly);

        Assert.True(emitResult.Success, string.Join(Environment.NewLine, emitResult.Diagnostics));
    }

    private static IdentityGeneratorTemplateModel2 CreateModel(
        bool preferVarElsewhere,
        bool preferVarWhenTypeIsApparent,
        bool preferVarForBuiltInTypes)
    {
        return new IdentityGeneratorTemplateModel2
        {
            Namespace = "TestApp",
            UserClass = "IdentityUser",
            UserClassNamespace = "Microsoft.AspNetCore.Identity",
            PreferVarElsewhere = preferVarElsewhere,
            PreferVarWhenTypeIsApparent = preferVarWhenTypeIsApparent,
            PreferVarForBuiltInTypes = preferVarForBuiltInTypes
        };
    }

    private static async Task<string> RenderTemplate(string bootstrapVersion, IdentityGeneratorTemplateModel2 model)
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
        return templateResult.GeneratedText;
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
