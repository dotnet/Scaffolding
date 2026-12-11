// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.DotNet.Scaffolding.Core.CommandLine;
using NuGet.Versioning;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.CommandLine;

public class DotnetCommandsTests
{
    [Fact]
    public void ParseResolvedPackageVersion_ReturnsLowestTopLevelOrTransitiveVersion()
    {
        const string json = """
            {
              "version": 1,
              "projects": [
                {
                  "path": "App.csproj",
                  "frameworks": [
                    {
                      "framework": "net11.0",
                      "topLevelPackages": [
                        { "id": "Microsoft.EntityFrameworkCore.SqlServer", "requestedVersion": "11.0.1", "resolvedVersion": "11.0.1" }
                      ],
                      "transitivePackages": [
                        { "id": "Microsoft.Data.SqlClient", "resolvedVersion": "7.1.2" }
                      ]
                    },
                    {
                      "framework": "net10.0",
                      "topLevelPackages": [
                        { "id": "microsoft.data.sqlclient", "requestedVersion": "7.0.4", "resolvedVersion": "7.0.4" }
                      ]
                    }
                  ]
                }
              ]
            }
            """;

        Assert.Equal(NuGetVersion.Parse("7.0.4"), DotnetCommands.ParseResolvedPackageVersion(json, "Microsoft.Data.SqlClient"));
    }

    [Theory]
    [InlineData("""{ "projects": [ { "frameworks": [ { "transitivePackages": [ { "id": "Other", "resolvedVersion": "1.0.0" } ] } ] } ] }""")]
    [InlineData("""{ "problems": [ { "text": "No assets file was found" } ] }""")]
    [InlineData("not json")]
    public void ParseResolvedPackageVersion_ReturnsNull_WhenPackageIsNotResolved(string json)
    {
        Assert.Null(DotnetCommands.ParseResolvedPackageVersion(json, "Microsoft.Data.SqlClient"));
    }
}
