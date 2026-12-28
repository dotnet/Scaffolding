// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.DotNet.Scaffolding.Core.Builder;
using Microsoft.DotNet.Scaffolding.Core.Helpers;
using Microsoft.DotNet.Scaffolding.Core.Model;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Internal;
using Microsoft.DotNet.Scaffolding.TextTemplating;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Common;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Models;
using Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps;
using Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps.Settings;
using Constants = Microsoft.DotNet.Tools.Scaffold.AspNet.Common.Constants;

namespace Microsoft.DotNet.Scaffolding.Core.Hosting;

/// <summary>
/// Provides extension methods for <see cref="IScaffoldBuilder"/> to add Blazor Identity scaffolding steps.
/// </summary>
internal static class BlazorIdentityScaffolderBuilderExtensions
{
    internal const string ServerRecipe = "blazorIdentityChanges.json";
    private const string ClientRecipe = "blazorIdentityClientChanges.json";

    internal static IScaffoldBuilder WithIdentityServerRecipeCheck(this IScaffoldBuilder builder, ScaffolderOption<string> projectOption, string recipe) =>
        builder.WithRequiredCodeModificationRecipes(context =>
        {
            var project = context.GetOptionResult(projectOption);
            return File.Exists(project) ? [new(recipe, project)] : [];
        });

    internal static IScaffoldBuilder WithBlazorIdentityClientRecipeCheck(this IScaffoldBuilder builder) =>
        builder.WithRequiredCodeModificationRecipes(context =>
            GetIdentityClientRecipeProject(context) is string project ? [new(ClientRecipe, project)] : []);

    private static string? GetIdentityClientRecipeProject(ScaffolderContext context) =>
        context.Properties.TryGetValue(nameof(IdentityModel), out var value) &&
        value is IdentityModel identityModel &&
        identityModel.ProjectInfo.LowestSupportedTargetFramework.IsNetVersionOrLater(9) &&
        !string.IsNullOrEmpty(identityModel.BlazorWebAssemblyClientProjectPath)
            ? identityModel.BlazorWebAssemblyClientProjectPath
            : null;

    /// <summary>
    /// Adds a code change step for Blazor Identity scaffolding.
    /// </summary>
    public static IScaffoldBuilder WithBlazorIdentityCodeChangeStep(this IScaffoldBuilder builder)
    {
        builder = builder.WithStep<WrappedCodeModificationStep>(config =>
        {
            var step = config.Step;
            //get needed properties and cast them as needed
            config.Context.Properties.TryGetValue(nameof(IdentitySettings), out var blazorSettingsObj);
            config.Context.Properties.TryGetValue(nameof(IdentityModel), out var blazorIdentityModelObj);
            config.Context.Properties.TryGetValue(Internal.Constants.StepConstants.CodeModifierProperties, out var codeModifierPropertiesObj);
            var blazorIdentitySettings = blazorSettingsObj as IdentitySettings;
            var codeModifierProperties = codeModifierPropertiesObj as Dictionary<string, string>;
            var blazorIdentityModel = blazorIdentityModelObj as IdentityModel;

            //initialize CodeModificationStep's properties
            if (blazorIdentitySettings is not null &&
                codeModifierProperties is not null &&
                blazorIdentityModel is not null)
            {
                step.CodeModifierConfigPath = ValidateCodeModificationRecipesStep.GetRecipePath(config.Context, ServerRecipe);
                foreach (var kvp in codeModifierProperties)
                {
                    step.CodeModifierProperties.TryAdd(kvp.Key, kvp.Value);
                }

                step.ProjectPath = blazorIdentitySettings.Project;
                step.CodeChangeOptions = blazorIdentityModel.ProjectInfo.CodeChangeOptions ?? [];
            }
            else
            {
                step.SkipStep = true;
                return;
            }
        });

        return builder;
    }

    /// <summary>
    /// Adds authentication-state services to the client project for WebAssembly and Auto render modes.
    /// </summary>
    public static IScaffoldBuilder WithBlazorIdentityClientCodeChangeStep(this IScaffoldBuilder builder)
    {
        builder = builder.WithStep<WrappedCodeModificationStep>(config =>
        {
            var step = config.Step;
            var clientProjectPath = GetIdentityClientRecipeProject(config.Context);
            if (clientProjectPath is null)
            {
                step.SkipStep = true;
                return;
            }

            step.CodeModifierConfigPath = ValidateCodeModificationRecipesStep.GetRecipePath(config.Context, ClientRecipe);
            step.ProjectPath = clientProjectPath;
            step.CodeChangeOptions = [];
        });

        return builder;
    }

    /// <summary>
    /// Adds a text templating step for Blazor Identity scaffolding.
    /// </summary>
    public static IScaffoldBuilder WithBlazorIdentityTextTemplatingStep(this IScaffoldBuilder builder)
    {
        builder = builder.WithStep<WrappedTextTemplatingStep>(config =>
        {
            var step = config.Step;
            var context = config.Context;
            context.Properties.TryGetValue(nameof(IdentityModel), out var blazorIdentityModelObj);
            IdentityModel blazorIdentityModel = blazorIdentityModelObj as IdentityModel ??
                throw new InvalidOperationException("missing 'IdentityModel' in 'ScaffolderContext.Properties'");
            var templateFolderUtilities = new TemplateFoldersUtilities();

            if (blazorIdentityModel.ProjectInfo is null || string.IsNullOrEmpty(blazorIdentityModel.ProjectInfo.ProjectPath))
            {
                step.SkipStep = true;
                return;
            }

            var allBlazorIdentityFiles = templateFolderUtilities.GetAllT4TemplatesForTargetFramework(["BlazorIdentity"], blazorIdentityModel.ProjectInfo.ProjectPath);
            var applicationUserFile = templateFolderUtilities.GetAllT4TemplatesForTargetFramework(["Files"], blazorIdentityModel.ProjectInfo.ProjectPath)
                .FirstOrDefault(x => Path.GetFileName(x).Equals("ApplicationUser.tt", StringComparison.OrdinalIgnoreCase));
            var blazorIdentityProperties = BlazorIdentityHelper.GetTextTemplatingProperties(allBlazorIdentityFiles, blazorIdentityModel);
            var applicationUserProperty = BlazorIdentityHelper.GetApplicationUserTextTemplatingProperty(applicationUserFile, blazorIdentityModel);
            if (applicationUserProperty is not null)
            {
                blazorIdentityProperties = blazorIdentityProperties.Append(applicationUserProperty);
            }

            if (blazorIdentityProperties is not null && blazorIdentityProperties.Any())
            {
                step.TextTemplatingProperties = blazorIdentityProperties;
                step.DisplayName = "Blazor identity files";
                step.Overwrite = blazorIdentityModel.Overwrite;
            }
            else
            {
                step.SkipStep = true;
                return;
            }
        });

        return builder;
    }

    /// <summary>
    /// Adds a step to copy the JavaScript file required for Blazor Identity passkey support.
    /// </summary>
    public static IScaffoldBuilder WithBlazorIdentityPasskeyJavaScriptStep(this IScaffoldBuilder builder)
    {
        builder = builder.WithStep<AddFileStep>(config =>
        {
            var step = config.Step;
            var context = config.Context;
            if (!context.GetSpecifiedTargetFramework().IsNetVersionOrLater(10))
            {
                step.SkipStep = true;
                return;
            }

            string? projectPath = context.GetOptionResult<string>(Constants.CliOptions.ProjectCliOption);
            if (string.IsNullOrEmpty(projectPath))
            {
                step.SkipStep = true;
                return;
            }

            step.ProjectPath = projectPath;

            if (context.Properties.TryGetValue(nameof(IdentitySettings), out var commandSettingsObj) && commandSettingsObj is IdentitySettings commandSettings)
            {
                var projectDirectory = Path.GetDirectoryName(commandSettings.Project);
                if (!string.IsNullOrEmpty(projectDirectory) && Directory.Exists(projectDirectory))
                {
                    step.BaseOutputDirectory = Path.Combine(BlazorIdentityHelper.GetIdentityComponentsPath(projectDirectory), "Shared");
                    step.FileName = "PasskeySubmit.razor.js";
                    step.Overwrite = commandSettings.Overwrite;
                    return;
                }
            }

            step.SkipStep = true;
        });

        return builder;
    }

    /// <summary>
    /// Adds a step to add NuGet packages required for Blazor Identity scaffolding.
    /// </summary>
    public static IScaffoldBuilder WithBlazorIdentityAddPackagesStep(this IScaffoldBuilder builder)
    {
        return builder.WithStep<WrappedAddPackagesStep>(config =>
        {
            var step = config.Step;
            var context = config.Context;

            if (context.Properties.TryGetValue(nameof(IdentitySettings), out var commandSettingsObj) &&
                commandSettingsObj is IdentitySettings commandSettings)
            {
                List<Package> packages = [
                    PackageConstants.AspNetCorePackages.AspNetCoreIdentityEfPackage,
                    PackageConstants.AspNetCorePackages.AspNetCoreDiagnosticsEfCorePackage,
                    PackageConstants.EfConstants.EfCoreToolsPackage,
                    PackageConstants.EfConstants.EfCoreDesignPackage
                ];

                step.ProjectPath = commandSettings.Project;
                step.Prerelease = commandSettings.Prerelease;
                if (!string.IsNullOrEmpty(commandSettings.DatabaseProvider) &&
                    PackageConstants.EfConstants.IdentityEfPackagesDict.TryGetValue(commandSettings.DatabaseProvider, out Package? projectPackage))
                {
                    packages.Add(projectPackage);
                    if (commandSettings.DatabaseProvider == PackageConstants.EfConstants.SQLite)
                    {
                        packages.Add(PackageConstants.EfConstants.SqlitePclRawBundlePackage);
                    }
                    else if (commandSettings.DatabaseProvider == PackageConstants.EfConstants.SqlServer && context.GetSpecifiedTargetFramework().IsNetVersionOrLater(11))
                    {
                        packages.Add(PackageConstants.EfConstants.SqlClientExtensionsAzurePackage);
                    }
                }

                step.Packages = packages;
            }
            else
            {
                step.SkipStep = true;
                return;
            }
        });
    }

    /// <summary>
    /// Adds the authentication package required by the WebAssembly client.
    /// </summary>
    public static IScaffoldBuilder WithBlazorIdentityClientAddPackagesStep(this IScaffoldBuilder builder)
    {
        return builder.WithStep<WrappedAddPackagesStep>(config =>
        {
            var step = config.Step;
            if (!config.Context.Properties.TryGetValue(nameof(IdentityModel), out var identityModelObj) ||
                identityModelObj is not IdentityModel identityModel ||
                !identityModel.ProjectInfo.LowestSupportedTargetFramework.IsNetVersionOrLater(9) ||
                string.IsNullOrEmpty(identityModel.BlazorWebAssemblyClientProjectPath))
            {
                step.SkipStep = true;
                return;
            }

            step.ProjectPath = identityModel.BlazorWebAssemblyClientProjectPath;
            step.Packages =
            [
                PackageConstants.AspNetCorePackages.AspNetCoreComponentsWebAssemblyAuthenticationPackage
            ];

            if (config.Context.Properties.TryGetValue(nameof(IdentitySettings), out var identitySettingsObj) &&
                identitySettingsObj is IdentitySettings identitySettings)
            {
                step.Prerelease = identitySettings.Prerelease;
            }
        });
    }
}
