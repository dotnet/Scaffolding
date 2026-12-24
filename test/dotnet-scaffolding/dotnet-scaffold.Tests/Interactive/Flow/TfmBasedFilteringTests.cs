// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.Linq;
using Microsoft.DotNet.Scaffolding.Core.ComponentModel;
using Microsoft.DotNet.Scaffolding.Core.Model;
using Microsoft.DotNet.Tools.Scaffold.Interactive.Flow.Steps;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.Interactive.Flow;

/// <summary>
/// Availability by target framework comes from capability metadata, never from display categories.
/// </summary>
public class TfmBasedFilteringTests
{
    private static readonly KeyValuePair<string, CommandInfo>[] Commands =
    [
        Create("unrestricted", null, "Aspire", "Entra ID"),
        Create("requires-9", 9, "Net9 label"),
        Create("requires-10", 10, "Net10 label")
    ];

    [Theory]
    [InlineData(null, new[] { "requires-10", "requires-9", "unrestricted" })]
    [InlineData(TargetFramework.Net8, new[] { "unrestricted" })]
    [InlineData(TargetFramework.Net9, new[] { "requires-9", "unrestricted" })]
    [InlineData(TargetFramework.Net10, new[] { "requires-10", "requires-9", "unrestricted" })]
    [InlineData(TargetFramework.Net11, new[] { "requires-10", "requires-9", "unrestricted" })]
    public void Discovery_FiltersByMinimumVersionAndNotByDisplayCategory(TargetFramework? targetFramework, string[] expected)
    {
        var allCategories = Commands.SelectMany(x => x.Value.DisplayCategories);

        var commands = CommandDiscovery.FilterCommands(Commands, allCategories, targetFramework);
        var categories = CategoryDiscovery.GetAvailableCategories(Commands, targetFramework);

        Assert.Equal(expected, commands.Select(x => x.Value.Name));
        Assert.Equal(
            Commands.Where(x => expected.Contains(x.Value.Name)).SelectMany(x => x.Value.DisplayCategories).Order(),
            categories);
    }

    private static KeyValuePair<string, CommandInfo> Create(string name, int? minimumDotNetVersion, params string[] categories)
        => new("dotnet-scaffold", new CommandInfo
        {
            Name = name,
            DisplayName = name,
            DisplayCategories = [.. categories],
            MinimumDotNetVersion = minimumDotNetVersion,
            Parameters = []
        });
}
