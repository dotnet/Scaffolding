// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.IO;
using System.Threading.Tasks;
using Microsoft.DotNet.Tools.Scaffold.Tests.Helpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.CommandLine;

public class ScaffoldExitCodeTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task BlazorIdentity_RequiresClientRecipeOnlyForWebAssembly(bool usesWebAssembly)
    {
        const string framework = "net10.0";
        const string serverRecipe = "blazorIdentityChanges.json";
        var temporaryDirectory = Directory.CreateTempSubdirectory("scaffold-recipes-");
        try
        {
            string tool = Path.Combine(temporaryDirectory.FullName, "tool");
            string buildOutput = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "..", "..", "..",
                "dotnet-scaffold", ScaffoldCliHelper.GetBuildConfiguration(), "net11.0"));
            Directory.CreateDirectory(tool);
            foreach (string file in Directory.EnumerateFiles(buildOutput))
            {
                File.Copy(file, Path.Combine(tool, Path.GetFileName(file)));
            }

            Directory.CreateDirectory(Path.Combine(tool, "tools"));
            string templateRoot = Path.Combine(buildOutput, "AspNet", "Templates", framework);
            CopyTree(templateRoot, Path.Combine(tool, "AspNet", "Templates", framework));
            CopyTree(Path.Combine(buildOutput, "Aspnet", "Shared"), Path.Combine(tool, "AspNet", "Shared"));
            foreach (string directory in Directory.EnumerateDirectories(buildOutput))
            {
                string name = Path.GetFileName(directory);
                if (name.StartsWith("BuildHost-", StringComparison.Ordinal) || name == "runtimes")
                {
                    CopyTree(directory, Path.Combine(tool, name));
                }
            }

            string recipes = Path.Combine(tool, "AspNet", "CodeModificationConfigs", framework);
            Directory.CreateDirectory(recipes);

            using var fixture = new BlazorTestProject(framework);
            string project = fixture.ProjectDirectory;
            ScaffoldCliHelper.SetupBlazorProjectStructure(project);
            string projectFile = Path.Combine(project, "TestProject.csproj");
            string originalProject = File.ReadAllText(projectFile);
            string program = Path.Combine(project, "Program.cs");
            string originalProgram = """
                using TestProject.Components;
                var builder = WebApplication.CreateBuilder(args);
                builder.Services.AddRazorComponents().AddInteractiveServerComponents();
                var app = builder.Build();
                app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
                app.Run();
                """;
            File.WriteAllText(program, originalProgram);
            if (usesWebAssembly)
            {
                fixture.AddWebAssemblyClient("10.0.*", usesInteractiveServer: true);
                originalProject = File.ReadAllText(projectFile);
                originalProgram = File.ReadAllText(program);
            }

            var startInfo = new ProcessStartInfo
            {
                WorkingDirectory = project,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                UseShellExecute = false
            };
            ScaffoldCliHelper.ConfigureDotNetEnvironment(startInfo);
            startInfo.Environment["DOTNET_SCAFFOLD_TELEMETRY_OPTOUT"] = "1";
            string[] arguments = [Path.Combine(tool, "dotnet-scaffold.dll"), "aspnet", "blazor-identity",
                "--project", projectFile, "--dataContext", "AppDbContext", "--dbProvider", "sqlite-efcore"];
            foreach (string argument in arguments)
            {
                startInfo.ArgumentList.Add(argument);
            }

            var (exitCode, output) = await RunAsync();
            Assert.True(exitCode == 1, output);
            Assert.True(output.Contains($"recipe '{serverRecipe}' for target framework '{framework}'", StringComparison.Ordinal), output);
            Assert.Contains(Path.Combine("AspNet", "CodeModificationConfigs", framework), output, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(originalProject, File.ReadAllText(projectFile));
            Assert.Equal(originalProgram, File.ReadAllText(program));
            Assert.False(Directory.Exists(Path.Combine(project, "Components", "Account")));
            Assert.False(File.Exists(Path.Combine(project, "obj", "project.assets.json")));

            File.Copy(Path.Combine(templateRoot, "CodeModificationConfigs", serverRecipe), Path.Combine(recipes, serverRecipe));
            (exitCode, output) = await RunAsync();
            if (usesWebAssembly)
            {
                Assert.True(exitCode == 1, output);
                Assert.True(output.Contains($"recipe 'blazorIdentityClientChanges.json' for target framework '{framework}'", StringComparison.Ordinal), output);
                Assert.Contains(Path.Combine("AspNet", "CodeModificationConfigs", framework), output, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(originalProject, File.ReadAllText(projectFile));
                Assert.Equal(originalProgram, File.ReadAllText(program));
                Assert.False(Directory.Exists(Path.Combine(project, "Components", "Account")));
            }
            else
            {
                Assert.True(exitCode == 0, output);
                Assert.Contains("AddIdentityCore", File.ReadAllText(program));
            }

            async Task<(int ExitCode, string Output)> RunAsync()
            {
                using var process = Process.Start(startInfo)!;
                var outputTask = process.StandardOutput.ReadToEndAsync();
                var errorTask = process.StandardError.ReadToEndAsync();
                await process.WaitForExitAsync();
                return (process.ExitCode, (await outputTask) + (await errorTask));
            }
        }
        finally
        {
            temporaryDirectory.Delete(recursive: true);
        }

        static void CopyTree(string source, string target)
        {
            foreach (string file in Directory.EnumerateFiles(source, "*", SearchOption.AllDirectories))
            {
                string destination = Path.Combine(target, Path.GetRelativePath(source, file));
                Directory.CreateDirectory(Path.GetDirectoryName(destination)!);
                File.Copy(file, destination);
            }
        }
    }

    [Fact]
    public async Task EntraValidationFailure_ReturnsNonzeroProcessExitCode()
    {
        string missingProject = Path.Combine(Path.GetTempPath(), $"scaffold-missing-{Guid.NewGuid():N}.csproj");

        var (exitCode, output, error) = await ScaffoldCliHelper.RunScaffoldAsync(
            "net11.0", "entra-id",
            "--project", missingProject,
            "--username", "user@example.com",
            "--tenantId", "test-tenant",
            "--use-existing-application", "false");

        Assert.True(exitCode == 1, $"Expected a failed scaffold process. Exit code: {exitCode}\n{output}\n{error}");
        Assert.Contains("ValidateEntraIdStep", output + error);
        Assert.Contains("project or external resources may have been partially modified", output + error);
    }

    [Theory]
    [InlineData("--help", 0)]
    [InlineData("--unknown-option", 1)]
    public async Task HelpAndParseErrors_ReturnExpectedProcessExitCode(string argument, int expectedExitCode)
    {
        var (exitCode, output, error) = await ScaffoldCliHelper.RunScaffoldAsync("net11.0", "entra-id", argument);

        Assert.True(exitCode == expectedExitCode, $"Unexpected process exit code: {exitCode}\n{output}\n{error}");
        Assert.Contains(argument == "--help" ? "entra-id" : argument, output + error);
    }
}
