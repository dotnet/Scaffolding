// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Sockets;
using System.Threading.Tasks;
using Microsoft.DotNet.Tools.Scaffold.Tests.Helpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Integration.Identity;

public class IdentityNet8IntegrationTests : IdentityIntegrationTestsBase
{
    protected override string TargetFramework => "net8.0";
    protected override string TestClassName => nameof(IdentityNet8IntegrationTests);

    [Fact]
    public async Task Scaffold_Identity_Net8_CliInvocation()
    {
        // Arrange — write project + Program.cs
        File.WriteAllText(_testProjectPath, ProjectContent);
        File.WriteAllText(Path.Combine(_testProjectDir, "Program.cs"), ScaffoldCliHelper.GetMinimalProgramCs());

        // Assert — project builds before scaffolding
        var (preExitCode, preOutput, preError) = await RunBuildAsync(_testProjectDir);
        Assert.True(preExitCode == 0,
            $"Project should build before scaffolding.\nExit code: {preExitCode}\nOutput: {preOutput}\nError: {preError}");

        // Act — invoke CLI: dotnet scaffold aspnet identity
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
        var identityPagesDir = Path.Combine(_testProjectDir, "Areas", "Identity", "Pages");
        Assert.True(Directory.Exists(identityPagesDir), "Areas/Identity/Pages directory should be created.");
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
        var programContent = File.ReadAllText(Path.Combine(_testProjectDir, "Program.cs"));
        Assert.Contains("TestDbContext", programContent);

        // Assert — no NuGet errors and project builds after scaffolding
        Assert.False(cliOutput.Contains("error: NU"),
            $"Scaffolding should not produce NuGet errors for {TargetFramework}.\nOutput: {cliOutput}");
        var (postExitCode, postOutput, postError) = await RunBuildAsync(_testProjectDir);
        Assert.True(postExitCode == 0,
            $"Project should build after scaffolding.\nExit code: {postExitCode}\nOutput: {postOutput}\nError: {postError}");
    }

    [Fact]
    public async Task Scaffold_Identity_Net8_ExistingIdentityUser_LoadsPages()
    {
        // Arrange — Razor Pages app that already registers IdentityUser
        var projectContent = $@"<Project Sdk=""Microsoft.NET.Sdk.Web"">
  <PropertyGroup>
    <TargetFramework>{TargetFramework}</TargetFramework>
    <ImplicitUsings>enable</ImplicitUsings>
    <Nullable>enable</Nullable>
  </PropertyGroup>
  <ItemGroup>
    <PackageReference Include=""Microsoft.AspNetCore.Identity.EntityFrameworkCore"" Version=""8.0.*"" />
    <PackageReference Include=""Microsoft.AspNetCore.Identity.UI"" Version=""8.0.*"" />
    <PackageReference Include=""Microsoft.EntityFrameworkCore.Sqlite"" Version=""8.0.*"" />
  </ItemGroup>
</Project>";
        File.WriteAllText(_testProjectPath, projectContent);

        Directory.CreateDirectory(Path.Combine(_testProjectDir, "Data"));
        File.WriteAllText(Path.Combine(_testProjectDir, "Data", "ApplicationDbContext.cs"), """
            using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
            using Microsoft.EntityFrameworkCore;

            namespace TestProject.Data;

            public class ApplicationDbContext : IdentityDbContext
            {
                public ApplicationDbContext(DbContextOptions<ApplicationDbContext> options)
                    : base(options)
                {
                }
            }
            """);

        Directory.CreateDirectory(Path.Combine(_testProjectDir, "Pages", "Shared"));
        File.WriteAllText(Path.Combine(_testProjectDir, "Pages", "Shared", "_Layout.cshtml"), """
            <!DOCTYPE html>
            <html>
            <head><title>@ViewData["Title"]</title></head>
            <body>@RenderBody()@await RenderSectionAsync("Scripts", required: false)</body>
            </html>
            """);

        File.WriteAllText(Path.Combine(_testProjectDir, "Program.cs"), """
            using Microsoft.AspNetCore.Identity;
            using Microsoft.EntityFrameworkCore;
            using TestProject.Data;

            var builder = WebApplication.CreateBuilder(args);
            var connectionString = builder.Configuration.GetConnectionString("DefaultConnection") ?? "DataSource=app.db;Cache=Shared";
            builder.Services.AddDbContext<ApplicationDbContext>(options =>
                options.UseSqlite(connectionString));
            builder.Services.AddDefaultIdentity<IdentityUser>(options => options.SignIn.RequireConfirmedAccount = true)
                .AddEntityFrameworkStores<ApplicationDbContext>();
            builder.Services.AddRazorPages();

            var app = builder.Build();
            app.UseRouting();
            app.UseAuthentication();
            app.UseAuthorization();
            app.MapRazorPages();
            app.Run();
            """);

        var (preExitCode, preOutput, preError) = await RunBuildAsync(_testProjectDir);
        Assert.True(preExitCode == 0,
            $"Project should build before scaffolding.\nExit code: {preExitCode}\nOutput: {preOutput}\nError: {preError}");

        // Act — scaffold Identity into the app that already registers IdentityUser
        var (cliExitCode, cliOutput, cliError) = await ScaffoldCliHelper.RunScaffoldAsync(
            TargetFramework,
            "identity",
            "--project", _testProjectPath,
            "--dataContext", "ApplicationDbContext",
            "--dbProvider", "sqlite-efcore",
            "--overwrite");
        Assert.True(cliExitCode == 0, $"CLI scaffold should succeed.\nOutput: {cliOutput}\nError: {cliError}");

        // Assert — ApplicationUser is not created and generated pages use IdentityUser
        Assert.False(File.Exists(Path.Combine(_testProjectDir, "Data", "ApplicationUser.cs")),
            "ApplicationUser file should not be created when the app already registers IdentityUser.");

        var loginModel = File.ReadAllText(Path.Combine(_testProjectDir, "Areas", "Identity", "Pages", "Account", "Login.cshtml.cs"));
        Assert.Contains("SignInManager<IdentityUser>", loginModel);
        Assert.DoesNotContain("ApplicationUser", loginModel);

        var resendModel = File.ReadAllText(Path.Combine(_testProjectDir, "Areas", "Identity", "Pages", "Account", "ResendEmailConfirmation.cshtml.cs"));
        Assert.Contains("UserManager<IdentityUser>", resendModel);
        Assert.DoesNotContain("ApplicationUser", resendModel);

        var (postExitCode, postOutput, postError) = await RunBuildAsync(_testProjectDir);
        Assert.True(postExitCode == 0,
            $"Project should build after scaffolding.\nExit code: {postExitCode}\nOutput: {postOutput}\nError: {postError}");

        // Assert — start the app and verify Login and ResendEmailConfirmation pages load without DI errors
        int port;
        using (var listener = new TcpListener(IPAddress.Loopback, 0))
        {
            listener.Start();
            port = ((IPEndPoint)listener.LocalEndpoint).Port;
        }

        var baseUrl = $"http://127.0.0.1:{port}";
        var startInfo = new ProcessStartInfo
        {
            FileName = ScaffoldCliHelper.GetDotNetPath(),
            WorkingDirectory = _testProjectDir,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            UseShellExecute = false,
            CreateNoWindow = true
        };
        startInfo.ArgumentList.Add("run");
        startInfo.ArgumentList.Add("--no-build");
        startInfo.ArgumentList.Add("-f");
        startInfo.ArgumentList.Add(TargetFramework);
        startInfo.ArgumentList.Add("--urls");
        startInfo.ArgumentList.Add(baseUrl);

        var dotnetRoot = Path.GetDirectoryName(startInfo.FileName);
        if (!string.IsNullOrEmpty(dotnetRoot) && File.Exists(startInfo.FileName))
        {
            startInfo.Environment["DOTNET_ROOT"] = dotnetRoot;
        }

        using var appProcess = Process.Start(startInfo)!;
        try
        {
            using var httpClient = new HttpClient { BaseAddress = new Uri(baseUrl) };
            HttpResponseMessage? loginResponse = null;
            for (int i = 0; i < 30; i++)
            {
                if (appProcess.HasExited)
                {
                    var stdout = await appProcess.StandardOutput.ReadToEndAsync();
                    var stderr = await appProcess.StandardError.ReadToEndAsync();
                    Assert.Fail($"Scaffolded app exited unexpectedly (exit code {appProcess.ExitCode}).\nStdout: {stdout}\nStderr: {stderr}");
                }

                try
                {
                    loginResponse = await httpClient.GetAsync("/Identity/Account/Login");
                    break;
                }
                catch (HttpRequestException)
                {
                    await Task.Delay(500);
                }
            }

            Assert.NotNull(loginResponse);
            Assert.Equal(HttpStatusCode.OK, loginResponse!.StatusCode);
            var loginHtml = await loginResponse.Content.ReadAsStringAsync();
            Assert.Contains("Log in", loginHtml);

            var resendResponse = await httpClient.GetAsync("/Identity/Account/ResendEmailConfirmation");
            Assert.Equal(HttpStatusCode.OK, resendResponse.StatusCode);
            var resendHtml = await resendResponse.Content.ReadAsStringAsync();
            Assert.Contains("Resend email confirmation", resendHtml);
        }
        finally
        {
            if (!appProcess.HasExited)
            {
                appProcess.Kill(entireProcessTree: true);
                await appProcess.WaitForExitAsync();
            }
        }
    }
}
