// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.IO.Compression;
using System.Threading;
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
            const string packageVersion = "99.0.0-publish-test";
            var repoRoot = GetRepoRoot();
            var designProject = Path.Combine(repoRoot, "src", "Scaffolding", "VS.Web.CG.Design", "VS.Web.CG.Design.csproj");

            var feed = Path.Combine(directory, "feed");
            var artifacts = $"-p:ArtifactsDir={Path.Combine(directory, "artifacts")}";

            await RunDotNetAsync(repoRoot, "pack", designProject, "-c", "Release", "--output", feed,
                $"-p:PackageVersion={packageVersion}", artifacts);
            using (var package = ZipFile.OpenRead(Path.Combine(feed, $"{packageId}.{packageVersion}.nupkg")))
            {
                Assert.NotNull(package.GetEntry($"build/{packageId}.targets"));
            }
            foreach (var project in new[] { "VS.Web.CG.Mvc", "VS.Web.CG", "VS.Web.CG.EFCore", "VS.Web.CG.Core", "VS.Web.CG.Templating", "VS.Web.CG.Utils" })
            {
                await RunDotNetAsync(repoRoot, "pack", Path.Combine("src", "Scaffolding", project, project + ".csproj"),
                    "--no-build", "-c", "Release", "--output", feed, $"-p:PackageVersion={packageVersion}", artifacts);
            }
            await RunDotNetAsync(repoRoot, "pack",
                Path.Combine("src", "Shared", "Microsoft.DotNet.Scaffolding.Shared", "Microsoft.DotNet.Scaffolding.Shared.csproj"),
                "--no-build", "-c", "Release", "--output", feed, $"-p:PackageVersion={packageVersion}", artifacts);

            var targetFramework = $"net{Environment.Version.Major}.0";
            // The legacy tool's MSBuild target loads its task from toolassets/net9.0.
            const string toolFramework = "net9.0";
            var toolOutput = Path.Combine(directory, "tool");
            await RunDotNetAsync(repoRoot, "build",
                Path.Combine("src", "Scaffolding", "VS.Web.CG.Msbuild", "VS.Web.CG.Msbuild.csproj"),
                "-c", "Release", "-f", toolFramework, artifacts);
            await RunDotNetAsync(repoRoot, "publish",
                Path.Combine("src", "Scaffolding", "dotnet-aspnet-codegenerator", "dotnet-aspnet-codegenerator.csproj"),
                "-c", "Release", "-f", toolFramework, "--output", toolOutput, artifacts);

            var packages = Path.Combine(directory, "packages");
            await VerifyConsumerAsync(Path.Combine(directory, "default"), feed, packages, toolOutput, targetFramework, packageId, packageVersion);
            await VerifyConsumerAsync(Path.Combine(directory, "custom"), feed, packages, toolOutput, targetFramework, packageId, packageVersion,
                """
                <BaseIntermediateOutputPath>$(MSBuildThisFileDirectory)output/intermediate/</BaseIntermediateOutputPath>
                <BaseOutputPath>$(MSBuildThisFileDirectory)output/build/</BaseOutputPath>
                """,
                Path.Combine("output", "intermediate", "project.assets.json"), Path.Combine("output", "build", "Debug", targetFramework));
            await VerifyConsumerAsync(Path.Combine(directory, "artifacts-output"), feed, packages, toolOutput, targetFramework, packageId, packageVersion,
                "<ArtifactsPath>$(MSBuildThisFileDirectory)artifacts</ArtifactsPath>",
                Path.Combine("artifacts", "obj", "Consumer", "project.assets.json"), Path.Combine("artifacts", "bin", "Consumer", "debug"));
        }

        private async Task VerifyConsumerAsync(string directory, string feed, string packages, string toolOutput, string targetFramework,
            string packageId, string packageVersion, string outputProperties = null, string assetsPath = null, string buildPath = null)
        {
            Directory.CreateDirectory(directory);
            if (outputProperties != null)
            {
                File.WriteAllText(Path.Combine(directory, "Directory.Build.props"), $"""
                    <Project>
                      <PropertyGroup>
                        {outputProperties}
                      </PropertyGroup>
                    </Project>
                    """);
            }

            File.WriteAllText(Path.Combine(directory, "Consumer.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>{targetFramework}</TargetFramework>
                    <UseAppHost>false</UseAppHost>
                    <RestorePackagesPath>$(MSBuildProjectDirectory)/../packages</RestorePackagesPath>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="{packageId}" Version="{packageVersion}" />
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(directory, "Program.cs"),
                "Microsoft.AspNetCore.Builder.WebApplication.Create().Run();");

            File.Copy(Path.Combine(GetRepoRoot(), "NuGet.config"), Path.Combine(directory, "NuGet.Config"));
            await RunDotNetAsync(directory, "nuget", "add", "source", feed, "--name", "ScaffoldingTestFeed");
            await RunDotNetAsync(directory, "restore");
            var buildOutput = Path.Combine(directory, buildPath ?? Path.Combine("bin", "Debug", targetFramework));
            var publishOutput = Path.Combine(buildOutput, "publish");
            await RunDotNetAsync(directory, "build", "--no-restore");
            var generatorOutput = await RunDotNetAsync(directory, Path.Combine(toolOutput, "dotnet-aspnet-codegenerator.dll"),
                "-c", "Debug", "controller", "--controllerName", "GeneratedController", "--relativeFolderPath", "Controllers", "--no-build");
            var controller = Path.Combine(directory, "Controllers", "GeneratedController.cs");
            Assert.True(File.Exists(controller), $"Scaffolding must generate the controller source file in {directory}:\n{generatorOutput}");
            Assert.Contains("class GeneratedController", File.ReadAllText(controller));
            using (var assets = System.Text.Json.JsonDocument.Parse(File.ReadAllText(
                Path.Combine(directory, assetsPath ?? Path.Combine("obj", "project.assets.json")))))
            {
                var restoredPackagesPath = assets.RootElement.GetProperty("project").GetProperty("restore").GetProperty("packagesPath").GetString();
                Assert.Equal(ResolveDirectoryPath(packages), ResolveDirectoryPath(restoredPackagesPath));
            }
            if (outputProperties != null)
            {
                Assert.False(Directory.Exists(Path.Combine(directory, "obj")));
            }
            await RunDotNetAsync(directory, "publish", "--no-restore", "--output", publishOutput);

            const string assemblyName = "dotnet-aspnet-codegenerator-design.dll";
            Assert.True(File.Exists(Path.Combine(buildOutput, assemblyName)), "The design assembly must remain available in build output.");
            Assert.False(File.Exists(Path.Combine(publishOutput, assemblyName)), "The design assembly must not be deployed.");
            const string mvcAssemblyName = "Microsoft.VisualStudio.Web.CodeGenerators.Mvc.dll";
            Assert.True(File.Exists(Path.Combine(buildOutput, mvcAssemblyName)));
            Assert.False(File.Exists(Path.Combine(publishOutput, mvcAssemblyName)));
            Assert.True(File.Exists(Path.Combine(publishOutput, "Newtonsoft.Json.dll")));
            Assert.DoesNotContain(assemblyName, File.ReadAllText(Path.Combine(publishOutput, "Consumer.deps.json")));
        }

        private static string ResolveDirectoryPath(string path)
        {
            // The link can be an ancestor of the package directory (for example, /var on macOS).
            var directory = new DirectoryInfo(Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)));
            return ResolveDirectoryPath(directory);
        }

        private static string ResolveDirectoryPath(DirectoryInfo directory)
        {
            if (directory.Parent is not DirectoryInfo parent)
            {
                return directory.FullName;
            }

            if (directory.ResolveLinkTarget(returnFinalTarget: true) is DirectoryInfo target)
            {
                return ResolveDirectoryPath(target);
            }

            return Path.Combine(ResolveDirectoryPath(parent), directory.Name);
        }

        private static async Task<string> RunDotNetAsync(string workingDirectory, params string[] args)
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
            startInfo.Environment["codegen_trace"] = "1";
            startInfo.Environment["DOTNET_ROLL_FORWARD"] = "Major";
            using var process = Process.Start(startInfo);
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            using var timeout = new CancellationTokenSource(TimeSpan.FromMinutes(5));
            try
            {
                await Task.WhenAll(process.WaitForExitAsync(timeout.Token), Task.WhenAll(output, error).WaitAsync(timeout.Token));
            }
            catch (OperationCanceledException) when (timeout.IsCancellationRequested)
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync();
                }

                throw new TimeoutException($"dotnet {string.Join(" ", args)} timed out.");
            }

            var diagnostics = $"{await output}\n{await error}";
            Assert.True(process.ExitCode == 0, $"dotnet {string.Join(" ", args)} exited with {process.ExitCode}:\n{diagnostics}");
            return diagnostics;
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

