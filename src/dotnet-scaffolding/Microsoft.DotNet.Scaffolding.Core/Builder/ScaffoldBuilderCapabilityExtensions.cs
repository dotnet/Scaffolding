// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

namespace Microsoft.DotNet.Scaffolding.Core.Builder;

internal static class ScaffoldBuilderCapabilityExtensions
{
    /// <summary>
    /// Restricts interactive discovery of the scaffolder to target projects on the given .NET major version or later.
    /// </summary>
    public static IScaffoldBuilder WithMinimumDotNetVersion(this IScaffoldBuilder builder, int majorVersion)
    {
        // An extension keeps the public builder interface unchanged.
        if (builder is ScaffoldBuilder scaffoldBuilder)
        {
            scaffoldBuilder.MinimumDotNetVersion = majorVersion;
        }

        return builder;
    }
}
