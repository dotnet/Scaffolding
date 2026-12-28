// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using Microsoft.DotNet.Scaffolding.Core.Model;

namespace Microsoft.DotNet.Scaffolding.Core.ComponentModel;

internal static class CommandInfoExtensions
{
    public static bool IsAvailableFor(this CommandInfo commandInfo, TargetFramework? targetFramework)
    {
        return commandInfo.MinimumDotNetVersion is not int minimumVersion ||
            targetFramework is null ||
            targetFramework.IsNetVersionOrLater(minimumVersion);
    }
}
