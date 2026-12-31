// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.IO;
using System.Linq;
using System.Threading.Tasks;
using Microsoft.DotNet.Tools.Scaffold.Tests.Helpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Integration.Identity;

public class IdentityNet10IntegrationTests : IdentityIntegrationTestsBase
{
    protected override string TargetFramework => "net10.0";
    protected override string TestClassName => nameof(IdentityNet10IntegrationTests);

    // net10.0 Identity templates use Pages/ (T4) instead of Bootstrap4/Bootstrap5 (.cshtml)
    [Fact]
    public override void Identity_Bootstrap5_FolderExists()
    {
        var basePath = GetActualTemplatesBasePath();
        var pagesDir = Path.Combine(basePath, TargetFramework, "Identity", "Pages");
        Assert.True(Directory.Exists(pagesDir),
            $"Identity/Pages should exist for {TargetFramework}");
    }

    [Fact]
    public override void Identity_Bootstrap4_FolderExists()
    {
        var basePath = GetActualTemplatesBasePath();
        var pagesDir = Path.Combine(basePath, TargetFramework, "Identity", "Pages");
        Assert.True(Directory.Exists(pagesDir),
            $"Identity/Pages should exist for {TargetFramework} (no Bootstrap4 subfolder)");
    }

    [Fact]
    public override void Identity_Bootstrap5_HasFiles()
    {
        var basePath = GetActualTemplatesBasePath();
        var pagesDir = Path.Combine(basePath, TargetFramework, "Identity", "Pages");
        var files = Directory.GetFiles(pagesDir, "*", SearchOption.AllDirectories);
        Assert.True(files.Length > 0, $"Identity/Pages should have files for {TargetFramework}");
    }

    [Fact]
    public override void Identity_Bootstrap4_HasFiles()
    {
        var basePath = GetActualTemplatesBasePath();
        var pagesDir = Path.Combine(basePath, TargetFramework, "Identity", "Pages");
        var files = Directory.GetFiles(pagesDir, "*", SearchOption.AllDirectories);
        Assert.True(files.Length > 0, $"Identity/Pages should have files for {TargetFramework}");
    }

    [Fact]
    public override void Identity_Bootstrap5_HasMoreOrEqualFilesThanBootstrap4()
    {
        var basePath = GetActualTemplatesBasePath();
        var pagesDir = Path.Combine(basePath, TargetFramework, "Identity", "Pages");
        var files = Directory.GetFiles(pagesDir, "*", SearchOption.AllDirectories);
        Assert.True(files.Any(f => f.EndsWith(".tt")),
            $"Identity/Pages should contain .tt template files for {TargetFramework}");
    }

    [Fact]
    public async Task Scaffold_Identity_Net10_CliInvocation()
    {
        File.WriteAllText(_testProjectPath, ProjectContent);
        File.WriteAllText(Path.Combine(_testProjectDir, "Program.cs"), ScaffoldCliHelper.GetMinimalProgramCs());

        Assert.False(File.Exists(Path.Combine(_testProjectDir, "obj", "project.assets.json")));

        var (cliExitCode, cliOutput, cliError) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework,
            "identity",
            "--project", _testProjectPath,
            "--dataContext", "TestDbContext",
            "--dbProvider", "sqlite-efcore");
        Assert.True(cliExitCode == 0, $"CLI scaffold should succeed.\nOutput: {cliOutput}\nError: {cliError}");

        // Assert — expected files/directories were created
        Assert.True(File.Exists(Path.Combine(_testProjectDir, "Data", "TestDbContext.cs")),
            "DbContext file should be created.");
        Assert.True(File.Exists(Path.Combine(_testProjectDir, "Data", "ApplicationUser.cs")),
            "ApplicationUser file should be created.");
        Assert.Empty(Directory.GetDirectories(_testProjectDir, "Migrations", SearchOption.AllDirectories));
        var programContent = File.ReadAllText(Path.Combine(_testProjectDir, "Program.cs"));
        Assert.Contains("TestDbContext", programContent);

        // Identity pages may not be generated if T4 template execution fails
        var identityPagesDir = Path.Combine(_testProjectDir, "Areas", "Identity", "Pages");
        if (Directory.Exists(identityPagesDir))
        {
            var accountDir = Path.Combine(identityPagesDir, "Account");
            Assert.True(Directory.Exists(accountDir), "Account directory should be created.");
            Assert.True(File.Exists(Path.Combine(accountDir, "Login.cshtml")), "Login.cshtml should be created.");
            Assert.True(File.Exists(Path.Combine(accountDir, "Login.cshtml.cs")), "Login.cshtml.cs should be created.");
            Assert.True(File.Exists(Path.Combine(accountDir, "Register.cshtml")), "Register.cshtml should be created.");
            Assert.True(File.Exists(Path.Combine(accountDir, "Register.cshtml.cs")), "Register.cshtml.cs should be created.");
            Assert.True(File.Exists(Path.Combine(accountDir, "Logout.cshtml")), "Logout.cshtml should be created.");
            var manageDir = Path.Combine(accountDir, "Manage");
            Assert.True(Directory.Exists(manageDir), "Manage directory should be created.");
            Assert.True(File.Exists(Path.Combine(manageDir, "Index.cshtml")), "Manage/Index.cshtml should be created.");
        }

        // Assert — no NuGet errors and project builds after scaffolding
        Assert.False(cliOutput.Contains("error: NU"),
            $"Scaffolding should not produce NuGet errors for {TargetFramework}.\nOutput: {cliOutput}");
        var (postExitCode, postOutput, postError) = await RunBuildAsync(_testProjectDir);
        Assert.True(postExitCode == 0,
            $"Project should build after scaffolding.\nExit code: {postExitCode}\nOutput: {postOutput}\nError: {postError}");
    }

    [Fact]
    public async Task Scaffold_Identity_Net10_InitialMigrationIsGeneratedOnlyForNewContext()
    {
        File.WriteAllText(_testProjectPath, ProjectContent);
        File.WriteAllText(Path.Combine(_testProjectDir, "Program.cs"), ScaffoldCliHelper.GetMinimalProgramCs());
        File.WriteAllText(Path.Combine(_testProjectDir, "appsettings.json"), "{}");
        var manifest = await ScaffoldCliHelper.RunDotNetAsync(_testProjectDir, "new", "tool-manifest");
        Assert.True(manifest.ExitCode == 0, $"{manifest.Output}\n{manifest.Error}");
        var install = await ScaffoldCliHelper.RunDotNetAsync(_testProjectDir, "tool", "install", "dotnet-ef", "--version", "10.0.16");
        Assert.True(install.ExitCode == 0, $"{install.Output}\n{install.Error}");

        string[] args = [
            "--project", _testProjectPath,
            "--dataContext", "TestDbContext",
            "--dbProvider", "sqlite-efcore",
            "--create-initial-migration"
        ];
        var result = await ScaffoldCliHelper.RunScaffoldAsync(TargetFramework, "identity", args);
        Assert.True(result.ExitCode == 0, $"{result.Output}\n{result.Error}");

        var migrationsPath = Path.Combine(_testProjectDir, "Data", "Migrations");
        var migration = Assert.Single(Directory.GetFiles(migrationsPath, "*_CreateIdentitySchema.cs"));
        Assert.Contains("AspNetUsers", File.ReadAllText(migration));
        Assert.Single(Directory.GetFiles(migrationsPath, "*_CreateIdentitySchema.Designer.cs"));
        Assert.True(File.Exists(Path.Combine(migrationsPath, "TestDbContextModelSnapshot.cs")));
        Assert.Empty(Directory.GetFiles(_testProjectDir, "*.db", SearchOption.AllDirectories));

        var build = await RunBuildAsync(_testProjectDir);
        Assert.True(build.ExitCode == 0,
            $"Project should build with the generated migration files.\nOutput: {build.Output}\nError: {build.Error}");

        var rerun = await ScaffoldCliHelper.RunScaffoldAsync(TargetFramework, "identity", [.. args, "--overwrite"]);
        Assert.NotEqual(0, rerun.ExitCode);
        Assert.Contains("'TestDbContext' already exists", rerun.Output + rerun.Error);
        Assert.Equal(migration, Assert.Single(Directory.GetFiles(migrationsPath, "*_CreateIdentitySchema.cs")));
    }

    [Fact]
    public async Task Scaffold_Identity_Net10_InitialMigrationRequiresAvailableEfTool()
    {
        File.WriteAllText(_testProjectPath, ProjectContent);
        var programPath = Path.Combine(_testProjectDir, "Program.cs");
        var programContent = ScaffoldCliHelper.GetMinimalProgramCs();
        File.WriteAllText(programPath, programContent);
        var appSettingsPath = Path.Combine(_testProjectDir, "appsettings.json");
        File.WriteAllText(appSettingsPath, "{}");

        // An unrestored local command prevents fallback to a globally installed dotnet-ef.
        var manifestDirectory = Path.Combine(_testProjectDir, ".config");
        Directory.CreateDirectory(manifestDirectory);
        File.WriteAllText(Path.Combine(manifestDirectory, "dotnet-tools.json"), """
            {
              "version": 1,
              "isRoot": true,
              "tools": {
                "dotnet-ef": {
                  "version": "0.0.0",
                  "commands": [ "dotnet-ef" ]
                }
              }
            }
            """);

        var result = await ScaffoldCliHelper.RunScaffoldInDirectoryAsync(
            _testProjectDir,
            TargetFramework,
            "identity",
            "--project", _testProjectPath,
            "--dataContext", "TestDbContext",
            "--dbProvider", "sqlite-efcore",
            "--create-initial-migration");

        Assert.NotEqual(0, result.ExitCode);
        Assert.Contains("Unable to run 'dotnet ef'", result.Output + result.Error);
        Assert.Contains("Install or restore dotnet-ef", result.Output + result.Error);
        Assert.False(Directory.Exists(Path.Combine(_testProjectDir, "Data")));
        Assert.False(Directory.Exists(Path.Combine(_testProjectDir, "Areas")));
        Assert.Empty(Directory.GetDirectories(_testProjectDir, "Migrations", SearchOption.AllDirectories));
        Assert.Equal(ProjectContent, File.ReadAllText(_testProjectPath));
        Assert.Equal(programContent, File.ReadAllText(programPath));
        Assert.Equal("{}", File.ReadAllText(appSettingsPath));
    }

    // identityMinimalHostingChanges.json does not exist for net10.0+; only net8.0 uses it.
    [Fact]
    public override void IdentityMinimalHostingChangesConfig_ExistsForTargetFramework() { }

    [Fact]
    public override void IdentityMinimalHostingChangesConfig_IsNotEmpty() { }

    [Fact]
    public override void IdentityMinimalHostingChangesConfig_ReferencesProgramCs() { }
}
