// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.DotNet.Scaffolding.Core.Builder;
using Microsoft.DotNet.Tools.Scaffold.Aspire;

namespace Microsoft.DotNet.Scaffolding.Core.Hosting;

/// <summary>
/// Registers the required recipes for the AppHost and the target project.
/// </summary>
internal static class AspireCodeModificationHelper
{
    internal static IScaffoldBuilder WithAspireRecipeChecks(
        this IScaffoldBuilder builder, string folder, string appHostRecipe, Func<CommandSettings, string> projectRecipe) =>
        builder.WithRequiredCodeModificationRecipes(context =>
        {
            var settings = (CommandSettings)context.Properties[nameof(CommandSettings)]!;
            return [new(appHostRecipe, settings.AppHostProject, folder), new(projectRecipe(settings), settings.Project, folder)];
        });

    internal static string GetRedisProjectRecipe(CommandSettings settings) =>
        settings.Type.Equals("redis-with-output-caching", StringComparison.OrdinalIgnoreCase) ? "redis-webapp-oc.json" : "redis-webapp.json";
}
