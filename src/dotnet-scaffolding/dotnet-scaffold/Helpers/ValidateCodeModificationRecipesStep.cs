// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.DotNet.Scaffolding.Core.Builder;
using Microsoft.DotNet.Scaffolding.Core.Helpers;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Core.Steps;
using Microsoft.DotNet.Scaffolding.Internal;
using Microsoft.Extensions.Logging;

namespace Microsoft.DotNet.Scaffolding.Core.Hosting;

internal sealed class ValidateCodeModificationRecipesStep(ILogger<ValidateCodeModificationRecipesStep> logger) : ScaffoldStep
{
    internal readonly record struct Recipe(string FileName, string? Project, string? AspireFolder = null);

    internal required IEnumerable<Recipe> Recipes { get; set; }

    public override Task<bool> ExecuteAsync(ScaffolderContext context, CancellationToken cancellationToken = default)
    {
        foreach (var recipe in Recipes)
        {
            string framework = TargetFrameworkHelpers.GetTargetFrameworkFolder(recipe.Project);
            string? path = GlobalToolFileFinder.FindCodeModificationConfigFile(
                recipe.FileName, typeof(ValidateCodeModificationRecipesStep).Assembly, framework, recipe.AspireFolder, out string locations);
            if (path is null)
            {
                logger.LogError("Required code-modification recipe '{RecipeName}' for target framework '{TargetFramework}' was not found. Searched: {LookupLocations}.",
                    recipe.FileName, framework, locations);
                return Task.FromResult(false);
            }

            context.Properties[GetRecipeKey(recipe.FileName)] = path;
        }

        return Task.FromResult(true);
    }

    internal static string GetRecipePath(ScaffolderContext context, string fileName) =>
        context.Properties.TryGetValue(GetRecipeKey(fileName), out var value) && value is string path
            ? path
            : throw new InvalidOperationException($"Required code-modification recipe '{fileName}' was not validated.");

    private static string GetRecipeKey(string fileName) => $"{nameof(ValidateCodeModificationRecipesStep)}:{fileName}";
}

internal static class CodeModificationRecipeBuilderExtensions
{
    internal static IScaffoldBuilder WithRequiredCodeModificationRecipes(
        this IScaffoldBuilder builder, Func<ScaffolderContext, IEnumerable<ValidateCodeModificationRecipesStep.Recipe>> selectRecipes) =>
        builder.WithStep<ValidateCodeModificationRecipesStep>(config => config.Step.Recipes = selectRecipes(config.Context));
}
