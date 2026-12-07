// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading.Tasks;
using Microsoft.Extensions.Internal;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGeneration.Core.FunctionalTest
{
    public class NupkgTest
    {
        private string tfm20 = "lib/netstandard2.0";
        private string tfm31 = "lib/netcoreapp3.1";

        [Fact]
        public async Task DesignPackageIsAvailableInBuildButExcludedFromPublish()
        {
            var directory = Directory.CreateTempSubdirectory("scaffolding-publish-");
            try
            {
                await VerifyDesignPackagePublishAsync(directory.FullName);
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private async Task VerifyDesignPackagePublishAsync(string directory)
        {
            const string packageId = "Microsoft.VisualStudio.Web.CodeGeneration.Design";
            const string packageVersion = "1.0.0-publish-test";
            const string assemblyName = "dotnet-aspnet-codegenerator-design.dll";
            var repoRoot = GetRepoRoot();
            var designProject = Path.Combine(repoRoot, "src", "Scaffolding", "VS.Web.CG.Design", "VS.Web.CG.Design.csproj");

            var feed = Path.Combine(directory, "feed");

            // Exercise the actual pack items without restoring the tool's dependency graph in the consumer.
            await RunDotNetAsync(repoRoot, "pack", designProject, "--output", feed,
                $"-p:PackageVersion={packageVersion}", "-p:SuppressDependenciesWhenPacking=true");

            File.WriteAllText(Path.Combine(directory, "Consumer.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>net{Environment.Version.Major}.0</TargetFramework>
                    <UseAppHost>false</UseAppHost>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="{packageId}" Version="{packageVersion}" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(directory, "Program.cs"),
                "Microsoft.AspNetCore.Builder.WebApplication.Create().Run();");

            await RunDotNetAsync(directory, "restore", "--source", feed,
                "--packages", Path.Combine(directory, "packages"));
            var buildOutput = Path.Combine(directory, "build-output");
            var publishOutput = Path.Combine(directory, "publish-output");
            await RunDotNetAsync(directory, "build", "--no-restore", "--output", buildOutput);
            await RunDotNetAsync(directory, "publish", "--no-restore", "--output", publishOutput);

            Assert.True(File.Exists(Path.Combine(buildOutput, assemblyName)), "The design assembly must remain available in build output.");
            Assert.False(File.Exists(Path.Combine(publishOutput, assemblyName)), "The design assembly must not be deployed.");
        }

        private static async Task RunDotNetAsync(string workingDirectory, params string[] args)
        {
            var startInfo = new ProcessStartInfo(DotNetMuxer.MuxerPathOrDefault())
            {
                WorkingDirectory = workingDirectory,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            foreach (var arg in args)
            {
                startInfo.ArgumentList.Add(arg);
            }

            startInfo.Environment["MSBUILDDISABLENODEREUSE"] = "1";
            using var process = Process.Start(startInfo);
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            await process.WaitForExitAsync();
            Assert.True(process.ExitCode == 0, $"dotnet {string.Join(" ", args)} exited with {process.ExitCode}:\n{await output}\n{await error}");
        }

        //TODO Test needs rework. We can't rely on "NUGET_PACKAGES" and those specific versions of packages existing without installing. Should work with the latest release package and newly built local package.
        [Fact(Skip = "Test needs rework")]
        public void CheckFolderStructure()
        {

            string stableVersion = "3.0.0";
            string previousVersion = "3.1.0-preview2.19553.1";
            string repoRoot = GetRepoRoot();
            string nugetPackages = GetEnvVariable("NUGET_PACKAGES") ?? Path.Combine(repoRoot, ".packages");

            string nugetPackageStable = nugetPackages + string.Format("/microsoft.visualstudio.web.codegeneration.design/{0}/microsoft.visualstudio.web.codegeneration.design.{0}.nupkg", stableVersion);
            string nugetPackagePrevious = nugetPackages + string.Format("/microsoft.visualstudio.web.codegeneration.design/{0}/microsoft.visualstudio.web.codegeneration.design.{0}.nupkg", previousVersion);

            string nugetPackageStablePath = nugetPackageStable;
            string nugetPackagePreviousPath = nugetPackagePrevious;

            ZipArchive zipStable, zipPrevious;
            Dictionary<string, string> artifactFiles = new Dictionary<string, string>();
            zipPrevious = ZipFile.OpenRead(nugetPackagePreviousPath);

            using (zipPrevious)
            {
                foreach (ZipArchiveEntry entry in zipPrevious.Entries)
                {
                    //use full path name as key due to duplicate exes, xmls.
                    artifactFiles.Add(entry.FullName, entry.Name);
                }
            }
            zipStable = ZipFile.OpenRead(nugetPackageStablePath);

            using (zipStable)
            {
                foreach (ZipArchiveEntry entry in zipStable.Entries)
                {
                    //make sure new pkg has atleast all the old pkg files
                    if (artifactFiles.ContainsKey(entry.FullName))
                    {
                        artifactFiles.TryGetValue(entry.FullName, out string stableValue);
                        Assert.Equal(entry.Name, stableValue);
                    }
                    else
                    {
                        if (entry.FullName.Contains(tfm20))
                        {
                            string newKey = entry.FullName.Replace(tfm20, tfm31);
                            artifactFiles.TryGetValue(newKey, out string artifactsValue);
                            Assert.Equal(entry.Name, artifactsValue);
                        }
                    }
                }
            }
        }

        private string GetRepoRoot()
        {

            string currentDirectory = Directory.GetCurrentDirectory();
            while (currentDirectory != null)
            {
                string gitDirOrFile = Path.Combine(currentDirectory, ".git");
                if (Directory.Exists(gitDirOrFile) || File.Exists(gitDirOrFile))
                {
                    break;
                }
                currentDirectory = Directory.GetParent(currentDirectory)?.FullName;
            }
            if (currentDirectory == null)
            {
                throw new Exception("Cannot find the git repository root");
            }
            return currentDirectory;
        }

        private string GetEnvVariable(string var)
        {
            return Environment.GetEnvironmentVariable(var);
        }
    }
}

