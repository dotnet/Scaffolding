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
        private const string DesignPackageId = "Microsoft.VisualStudio.Web.CodeGeneration.Design";
        private const string DesignPackageVersion = "99.0.0-publish-test";
        private const string DesignAssemblyName = "dotnet-aspnet-codegenerator-design.dll";
        private static string TargetFramework => $"net{Environment.Version.Major}.0";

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

        [Fact]
        public async Task IdentityScaffoldsLoginWithCSharp9SourceGeneratorAndNoProjectAssembly()
        {
            var directory = Directory.CreateTempSubdirectory("scaffolding-identity-generator-");
            try
            {
                var (feed, tool) = await PackDesignToolAsync(directory.FullName);
                var consumer = Directory.CreateDirectory(Path.Combine(directory.FullName, "consumer")).FullName;
                var generator = Directory.CreateDirectory(Path.Combine(directory.FullName, "generator")).FullName;
                var versions = Path.Combine(GetRepoRoot(), "eng", "Versions.props");
                File.WriteAllText(Path.Combine(generator, "Generator.csproj"), """
                    <Project Sdk="Microsoft.NET.Sdk">
                      <PropertyGroup>
                        <TargetFramework>netstandard2.0</TargetFramework>
                        <EnforceExtendedAnalyzerRules>true</EnforceExtendedAnalyzerRules>
                      </PropertyGroup>
                      <ItemGroup>
                        <PackageReference Include="Microsoft.CodeAnalysis.CSharp" Version="4.14.0" PrivateAssets="all" />
                      </ItemGroup>
                    </Project>
                    """);
                File.WriteAllText(Path.Combine(generator, "UserMethodGenerator.cs"), """
                    using Microsoft.CodeAnalysis;
                    using Microsoft.CodeAnalysis.CSharp;

                    [Generator]
                    public sealed class UserMethodGenerator : IIncrementalGenerator
                    {
                        public void Initialize(IncrementalGeneratorInitializationContext context)
                        {
                            context.RegisterSourceOutput(context.ParseOptionsProvider, (output, options) =>
                            {
                                if (options is CSharpParseOptions csharp && csharp.LanguageVersion == LanguageVersion.CSharp9)
                                {
                                    output.AddSource("AppUser.g.cs", @"namespace Sample
                                    {
                                        public partial class AppUser
                                        {
                                            public partial bool TryGetId(out int id) { id = 42; return true; }
                                        }
                                    }");
                                }
                            });
                            context.RegisterSourceOutput(context.AdditionalTextsProvider, (output, file) =>
                            {
                                if (System.IO.Path.GetFileName(file.Path) == "FailGenerator.txt")
                                {
                                    throw new System.InvalidOperationException("Test generator failed.");
                                }
                            });
                        }
                    }
                    """);
                File.WriteAllText(Path.Combine(consumer, "Sample.csproj"), $"""
                    <Project Sdk="Microsoft.NET.Sdk.Web">
                      <PropertyGroup>
                        <TargetFramework>{TargetFramework}</TargetFramework>
                        <LangVersion>9.0</LangVersion>
                        <ImplicitUsings>disable</ImplicitUsings>
                        <UseAppHost>false</UseAppHost>
                        <RestorePackagesPath>$(MSBuildProjectDirectory)/../packages</RestorePackagesPath>
                      </PropertyGroup>
                      <Import Project="{System.Security.SecurityElement.Escape(versions)}" />
                      <ItemGroup>
                        <AdditionalFiles Include="FailGenerator.txt" Condition="Exists('FailGenerator.txt')" />
                        <ProjectReference Include="../generator/Generator.csproj" OutputItemType="Analyzer" ReferenceOutputAssembly="false" />
                        <PackageReference Include="{DesignPackageId}" Version="{DesignPackageVersion}" />
                        <PackageReference Include="Microsoft.AspNetCore.Identity.UI" Version="$(MicrosoftAspNetCoreIdentityUIPackageVersion)" />
                        <PackageReference Include="Microsoft.AspNetCore.Identity.EntityFrameworkCore" Version="$(MicrosoftAspNetCoreIdentityEntityFrameworkCorePackageVersion)" />
                        <PackageReference Include="Microsoft.EntityFrameworkCore.Tools" Version="$(MicrosoftEntityFrameworkCoreDesignPackageVersion)" />
                        <PackageReference Include="Microsoft.EntityFrameworkCore.Sqlite" Version="$(MicrosoftEntityFrameworkCorePackageVersion)" />
                      </ItemGroup>
                    </Project>
                    """);
                File.WriteAllText(Path.Combine(consumer, "Program.cs"), """
                    using Microsoft.AspNetCore.Builder;
                    using Microsoft.Extensions.DependencyInjection;

                    var builder = WebApplication.CreateBuilder(args);
                    builder.Services.AddRazorPages();
                    var app = builder.Build();
                    app.MapRazorPages();
                    app.Run();

                    namespace Sample
                    {
                        public partial class AppUser : Microsoft.AspNetCore.Identity.IdentityUser
                        {
                            public partial bool TryGetId(out int id);
                            public static System.Type ComponentType => typeof(GeneratedComponent);
                        }
                    }
                    """);
                File.WriteAllText(Path.Combine(consumer, "GeneratedComponent.razor"), """
                    @namespace Sample
                    <p>Generated component</p>
                    """);
                await AddTestFeedAsync(directory.FullName, feed);
                await RunDotNetAsync(consumer, "build");

                var projectAssembly = Path.Combine(consumer, "bin", "Debug", TargetFramework, "Sample.dll");
                File.Delete(projectAssembly);

                // Use the Bootstrap 4 template set to isolate type lookup from the Bootstrap 5 template path.
                var output = await RunDotNetAsync(consumer, tool, "identity", "--userClass", "Sample.AppUser",
                    "--databaseProvider", "sqlite", "--bootstrapVersion", "4", "--files", "Account.Login", "--no-build");

                Assert.False(File.Exists(projectAssembly), "Scaffolding must not rebuild the project.");
                var login = Path.Combine(consumer, "Areas", "Identity", "Pages", "Account", "Login.cshtml");
                Assert.True(File.Exists(login), $"Identity scaffolding must write the login page:\n{output}");
                Assert.Contains("SignInManager<AppUser>", File.ReadAllText(login + ".cs"));
                Assert.False(File.Exists(Path.Combine(consumer, "Data", "AppUser.cs")));

                File.WriteAllText(Path.Combine(consumer, "FailGenerator.txt"), string.Empty);
                var failureOutput = await RunDotNetAsync(consumer, 1, tool, "identity", "--userClass", "Sample.AppUser",
                    "--databaseProvider", "sqlite", "--bootstrapVersion", "4", "--files", "Account.Register", "--no-build");

                Assert.Contains("CS8785", failureOutput);
                Assert.Contains("Test generator failed.", failureOutput);
                Assert.False(File.Exists(Path.Combine(consumer, "Areas", "Identity", "Pages", "Account", "Register.cshtml")));
            }
            finally
            {
                directory.Delete(recursive: true);
            }
        }

        private static async Task<(string Feed, string Tool)> PackDesignToolAsync(string directory)
        {
            var repoRoot = GetRepoRoot();
            var designProject = Path.Combine(repoRoot, "src", "Scaffolding", "VS.Web.CG.Design", "VS.Web.CG.Design.csproj");

            var feed = Path.Combine(directory, "feed");
            var artifacts = $"-p:ArtifactsDir={Path.Combine(directory, "artifacts")}";

            await RunDotNetAsync(repoRoot, "pack", designProject, "-c", "Release", "--output", feed,
                $"-p:PackageVersion={DesignPackageVersion}", artifacts);
            using (var package = ZipFile.OpenRead(Path.Combine(feed, $"{DesignPackageId}.{DesignPackageVersion}.nupkg")))
            {
                Assert.NotNull(package.GetEntry($"build/{DesignPackageId}.targets"));
            }
            foreach (var project in new[] { "VS.Web.CG.Mvc", "VS.Web.CG", "VS.Web.CG.EFCore", "VS.Web.CG.Core", "VS.Web.CG.Templating", "VS.Web.CG.Utils" })
            {
                await RunDotNetAsync(repoRoot, "pack", Path.Combine("src", "Scaffolding", project, project + ".csproj"),
                    "--no-build", "-c", "Release", "--output", feed, $"-p:PackageVersion={DesignPackageVersion}", artifacts);
            }
            await RunDotNetAsync(repoRoot, "pack",
                Path.Combine("src", "Shared", "Microsoft.DotNet.Scaffolding.Shared", "Microsoft.DotNet.Scaffolding.Shared.csproj"),
                "--no-build", "-c", "Release", "--output", feed, $"-p:PackageVersion={DesignPackageVersion}", artifacts);

            // The legacy tool's MSBuild target loads its task from toolassets/net9.0.
            const string toolFramework = "net9.0";
            var toolOutput = Path.Combine(directory, "tool");
            await RunDotNetAsync(repoRoot, "build",
                Path.Combine("src", "Scaffolding", "VS.Web.CG.Msbuild", "VS.Web.CG.Msbuild.csproj"),
                "-c", "Release", "-f", toolFramework, artifacts);
            await RunDotNetAsync(repoRoot, "publish",
                Path.Combine("src", "Scaffolding", "dotnet-aspnet-codegenerator", "dotnet-aspnet-codegenerator.csproj"),
                "-c", "Release", "-f", toolFramework, "--output", toolOutput, artifacts);

            return (feed, Path.Combine(toolOutput, "dotnet-aspnet-codegenerator.dll"));
        }

        private static async Task AddTestFeedAsync(string directory, string feed)
        {
            File.Copy(Path.Combine(GetRepoRoot(), "NuGet.config"), Path.Combine(directory, "NuGet.Config"));
            await RunDotNetAsync(directory, "nuget", "add", "source", feed, "--name", "ScaffoldingTestFeed");
        }

        private async Task VerifyDesignPackagePublishAsync(string directory)
        {
            var (feed, tool) = await PackDesignToolAsync(directory);
            var packages = Path.Combine(directory, "packages");
            directory = Directory.CreateDirectory(Path.Combine(directory, "consumer")).FullName;
            File.WriteAllText(Path.Combine(directory, "Consumer.csproj"), $"""
                <Project Sdk="Microsoft.NET.Sdk.Web">
                  <PropertyGroup>
                    <TargetFramework>{TargetFramework}</TargetFramework>
                    <UseAppHost>false</UseAppHost>
                    <RestorePackagesPath>$(MSBuildProjectDirectory)/../packages</RestorePackagesPath>
                  </PropertyGroup>
                  <ItemGroup>
                    <PackageReference Include="{DesignPackageId}" Version="{DesignPackageVersion}" />
                    <PackageReference Include="Newtonsoft.Json" Version="13.0.3" />
                  </ItemGroup>
                </Project>
                """);
            File.WriteAllText(Path.Combine(directory, "Program.cs"),
                "Microsoft.AspNetCore.Builder.WebApplication.Create().Run();");

            await AddTestFeedAsync(directory, feed);
            await RunDotNetAsync(directory, "restore");
            var buildOutput = Path.Combine(directory, "bin", "Debug", TargetFramework);
            var publishOutput = Path.Combine(buildOutput, "publish");
            await RunDotNetAsync(directory, "build", "--no-restore");
            await RunDotNetAsync(directory, tool,
                "-c", "Debug", "controller", "--controllerName", "GeneratedController", "--relativeFolderPath", "Controllers", "--no-build");
            var controller = Path.Combine(directory, "Controllers", "GeneratedController.cs");
            Assert.True(File.Exists(controller), "Scaffolding must generate the controller source file.");
            Assert.Contains("class GeneratedController", File.ReadAllText(controller));
            using (var assets = System.Text.Json.JsonDocument.Parse(File.ReadAllText(Path.Combine(directory, "obj", "project.assets.json"))))
            {
                var restoredPackagesPath = assets.RootElement.GetProperty("project").GetProperty("restore").GetProperty("packagesPath").GetString();
                Assert.Equal(ResolveDirectoryPath(packages), ResolveDirectoryPath(restoredPackagesPath));
            }
            await RunDotNetAsync(directory, "publish", "--no-restore", "--output", publishOutput);

            Assert.True(File.Exists(Path.Combine(buildOutput, DesignAssemblyName)), "The design assembly must remain available in build output.");
            Assert.False(File.Exists(Path.Combine(publishOutput, DesignAssemblyName)), "The design assembly must not be deployed.");
            const string mvcAssemblyName = "Microsoft.VisualStudio.Web.CodeGenerators.Mvc.dll";
            Assert.True(File.Exists(Path.Combine(buildOutput, mvcAssemblyName)));
            Assert.False(File.Exists(Path.Combine(publishOutput, mvcAssemblyName)));
            Assert.True(File.Exists(Path.Combine(publishOutput, "Newtonsoft.Json.dll")));
            Assert.DoesNotContain(DesignAssemblyName, File.ReadAllText(Path.Combine(publishOutput, "Consumer.deps.json")));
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

        private static Task<string> RunDotNetAsync(string workingDirectory, params string[] args) =>
            RunDotNetAsync(workingDirectory, 0, args);

        private static async Task<string> RunDotNetAsync(string workingDirectory, int expectedExitCode, params string[] args)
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

            var log = $"{await output}\n{await error}";
            Assert.True(process.ExitCode == expectedExitCode,
                $"dotnet {string.Join(" ", args)} exited with {process.ExitCode}, expected {expectedExitCode}:\n{log}");
            return log;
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

        private static string GetRepoRoot()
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

