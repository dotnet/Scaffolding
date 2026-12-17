// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using Microsoft.Extensions.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Microsoft.VisualStudio.Web.CodeGeneration.E2E_Test
{
    [Collection("E2E_Tests")]
    public class IdentityScaffolderTests : E2ETestBase
    {
        public IdentityScaffolderTests(ITestOutputHelper output) : base(output)
        {
        }

        [SkippableFact]
        public void TestIdentityGenerator()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupProjectsForIdentityScaffolder(fileProvider, Output);
                TestProjectPath = Path.Combine(fileProvider.Root, "Root");
                var args = new string[]
                {
                    "-p",
                    Path.Combine(TestProjectPath, "Test.csproj"),
                    "-c",
                    Configuration,
                    "identity",
                    "--generateLayout",
                    "-f"
                };

                Scaffold(args, TestProjectPath);

                string layoutPath = Path.Combine(TestProjectPath, "Pages", "Shared", "_Layout.cshtml");
                string layoutContent = File.ReadAllText(layoutPath);
                Assert.Contains("href=\"~/lib/bootstrap/dist/css/bootstrap.css\"", layoutContent);
                Assert.Contains("href=\"~/css/site.css\"", layoutContent);
                Assert.DoesNotContain("~ /", layoutContent);
                Assert.DoesNotContain("~/Identity/lib/", layoutContent);

                foreach (var file in IdentityGeneratorFilesConfig.Templates)
                {
                    Assert.True(File.Exists(Path.Combine(TestProjectPath, file)), $"Template file does not exist: '{Path.Combine(TestProjectPath, file)}'");
                }

                foreach (var file in IdentityGeneratorFilesConfig.StaticFiles(IdentityGeneratorFilesConfig.LayoutFileDisposition.Generate))
                {
                    Assert.True(File.Exists(Path.Combine(TestProjectPath, file)), $"Static file does not exist: '{Path.Combine(TestProjectPath, file)}'");
                }
            }
        }

        [SkippableTheory]
        [InlineData("4", false)]
        [InlineData("5", false)]
        [InlineData("4", true)]
        [InlineData("5", true)]
        public void TestIdentityValidationScriptsPartialBuilds(string bootstrapVersion, bool hasExistingLayout)
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupProjectsForIdentityScaffolder(fileProvider, Output);
                TestProjectPath = Path.Combine(fileProvider.Root, "Root");
                string sharedPagesPath = Path.Combine(TestProjectPath, "Pages", "Shared");
                Directory.CreateDirectory(sharedPagesPath);

                if (hasExistingLayout)
                {
                    File.WriteAllText(
                        Path.Combine(sharedPagesPath, "_Layout.cshtml"),
                        "<!DOCTYPE html><html><body>@RenderBody()</body></html>");
                }

                var args = new List<string>
                {
                    "-p",
                    Path.Combine(TestProjectPath, "Test.csproj"),
                    "-c",
                    Configuration,
                    "identity",
                    "--bootstrapVersion",
                    bootstrapVersion,
                    "-f"
                };

                Scaffold(args.ToArray(), TestProjectPath);

                string validationPartialPath = hasExistingLayout
                    ? Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "_ValidationScriptsPartial.cshtml")
                    : Path.Combine(sharedPagesPath, "_ValidationScriptsPartial.cshtml");
                string validationPartial = File.ReadAllText(validationPartialPath);
                Assert.DoesNotContain("@inherits", validationPartial);
                Assert.DoesNotContain("Model.GetAssetPath", validationPartial);
                Assert.Contains("src=\"~/lib/jquery-validation/dist/jquery.validate.min.js\"", validationPartial);
                Assert.Contains("src=\"~/lib/jquery-validation-unobtrusive/dist/jquery.validate.unobtrusive.min.js\"", validationPartial);

                var result = Command.CreateDotNet("build", new string[] { "-c", Configuration })
                    .WithEnvironmentVariable("DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "true")
                    .InWorkingDirectory(TestProjectPath)
                    .OnErrorLine(l => Output.WriteLine(l))
                    .OnOutputLine(l => Output.WriteLine(l))
                    .Execute();

                if (result.ExitCode != 0)
                {
                    throw new InvalidOperationException($"Build failed with exit code: {result.ExitCode}");
                }
            }
        }

        [SkippableFact]
        public void TestIdentityGenerator_WithExistingUser()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupProjectsForIdentityScaffolder(fileProvider, Output);
                TestProjectPath = Path.Combine(fileProvider.Root, "Root");
                var args = new string[]
                {
                    "-p",
                    Path.Combine(TestProjectPath, "Test.csproj"),
                    "-c",
                    Configuration,
                    "identity",
                    "-u",
                    "Test.Data.MyIdentityUser",
                    "--generateLayout",
                    "-f"
                };

                Scaffold(args, TestProjectPath);

                foreach (var file in IdentityGeneratorFilesConfig.Templates)
                {
                    Assert.True(File.Exists(Path.Combine(TestProjectPath, file)), $"Template file does not exist: '{Path.Combine(TestProjectPath, file)}'");
                }

                foreach (var file in IdentityGeneratorFilesConfig.StaticFiles(IdentityGeneratorFilesConfig.LayoutFileDisposition.Generate))
                {
                    Assert.True(File.Exists(Path.Combine(TestProjectPath, file)), $"Static file does not exist: '{Path.Combine(TestProjectPath, file)}'");
                }

                Assert.False(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Data", "MyIdentityUser.cs")));
            }
        }

        [SkippableFact]
        public void TestIdentityGenerator_WithContextInReferencedProject()
        {
            Skip.If(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests")));

            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupProjectsForIdentityScaffolder(fileProvider, Output, contextInReferencedProject: true);
                TestProjectPath = Path.Combine(fileProvider.Root, "Root");
                var args = new[]
                {
                    "-p", Path.Combine(TestProjectPath, "Test.csproj"),
                    "-c", Configuration,
                    "identity",
                    "--dbContext", "Test.Data.MyApplicationDbContext",
                    "--files", "Account.Login"
                };

                Scaffold(args, TestProjectPath);

                var identityPath = Path.Combine(TestProjectPath, "Areas", "Identity");
                Assert.True(File.Exists(Path.Combine(identityPath, "Pages", "Account", "Login.cshtml.cs")));
                Assert.Empty(Directory.GetFiles(TestProjectPath, "MyApplicationDbContext.cs", SearchOption.AllDirectories));
                Assert.DoesNotContain("AddDbContext", File.ReadAllText(Path.Combine(identityPath, "IdentityHostingStartup.cs")));
                var startup = File.ReadAllText(Path.Combine(TestProjectPath, "Startup.cs"));
                Assert.Contains("AddIdentityCore<", startup);
                Assert.Contains("AddEntityFrameworkStores<global::Test.Data.MyApplicationDbContext>", startup);

                var result = Command.CreateDotNet("build", new[] { "-c", Configuration })
                    .WithEnvironmentVariable("DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "true")
                    .InWorkingDirectory(TestProjectPath)
                    .OnErrorLine(l => Output.WriteLine(l))
                    .OnOutputLine(l => Output.WriteLine(l))
                    .Execute();
                Assert.True(result.ExitCode == 0, $"Build failed with exit code: {result.ExitCode}");
            }
        }

        [SkippableFact]
        public void TestIdentityGenerator_IndividualFiles()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupProjectsForIdentityScaffolder(fileProvider, Output);
                TestProjectPath = Path.Combine(fileProvider.Root, "Root");
                var args = new string[]
                {
                    "-p",
                    Path.Combine(TestProjectPath, "Test.csproj"),
                    "-c",
                    Configuration,
                    "identity",
                    "--dbContext",
                    "Test.Data.MyApplicationDbContext",
                    "--files",
                    "Account.Login;Account.Manage.PersonalData"
                };

                Scaffold(args, TestProjectPath);

                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "Login.cshtml")));
                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "Login.cshtml.cs")));

                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "Manage", "PersonalData.cshtml")));
                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "Manage", "PersonalData.cshtml.cs")));

                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "Manage", "_ViewImports.cshtml")));
                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "_ViewImports.cshtml")));
                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "_ViewImports.cshtml")));
            }
        }

        [SkippableFact]
        public void TestIdentityGenerator_IndividualFiles_ViewImports()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupProjectsForIdentityScaffolder(fileProvider, Output);
                TestProjectPath = Path.Combine(fileProvider.Root, "Root");
                Directory.CreateDirectory(Path.Combine(fileProvider.Root, "Root", "Areas", "Identity", "Pages", "Account"));
                fileProvider.Add("Root/Areas/Identity/Pages/Account/_ViewImports.cshtml", "__");

                var args = new string[]
                {
                    "-p",
                    Path.Combine(TestProjectPath, "Test.csproj"),
                    "-c",
                    Configuration,
                    "identity",
                    "--dbContext",
                    "Test.Data.MyApplicationDbContext",
                    "--files",
                    "Account.Login;Account.Manage.PersonalData"
                };

                Scaffold(args, TestProjectPath);

                var manageViewImportsPath = Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "_ViewImports.cshtml");
                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "Login.cshtml")));
                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "Login.cshtml.cs")));

                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "Manage", "PersonalData.cshtml")));
                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "Manage", "PersonalData.cshtml.cs")));

                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "Manage", "_ViewImports.cshtml")));
                Assert.True(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "Account", "_ViewImports.cshtml")));
                var contents = File.ReadAllText(manageViewImportsPath);
                Assert.False(File.Exists(Path.Combine(TestProjectPath, "Areas", "Identity", "Pages", "_ViewImports.cshtml")));
                Assert.Equal("__", contents);
            }
        }

        [SkippableTheory, MemberData(nameof(TestData))]
        public void TestIdentityGenerator_IndividualFiles_AllFilesBuild(string fileName)
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupProjectsForIdentityScaffolder(fileProvider, Output);
                TestProjectPath = Path.Combine(fileProvider.Root, "Root");

                var args = new string[]
                {
                    "-p",
                    Path.Combine(TestProjectPath, "Test.csproj"),
                    "-c",
                    Configuration,
                    "identity",
                    "--dbContext",
                    "Test.Data.MyApplicationDbContext",
                    "--files",
                    fileName
                };

                Scaffold(args, TestProjectPath);

                var result = Command.CreateDotNet("build", new string[] { "-c", Configuration })
                .WithEnvironmentVariable("DOTNET_SKIP_FIRST_TIME_EXPERIENCE", "true")
                .InWorkingDirectory(TestProjectPath)
                .OnErrorLine(l => Output.WriteLine(l))
                .OnOutputLine(l => Output.WriteLine(l))
                .Execute();

                if (result.ExitCode != 0)
                {
                    throw new InvalidOperationException($"Build failed with exit code: {result.ExitCode}");
                }
            }
        }

        public static IEnumerable<object[]> TestData
        {
            get
            {
                return new[]
                {
                    new object[] {"_LoginPartial"},
                    new object[] {"_ValidationScriptsPartial"},
                    new object[] {"Account.AccessDenied"},
                    new object[] {"Account.ConfirmEmail"},
                    new object[] {"Account.ExternalLogin"},
                    new object[] {"Account.ForgotPassword"},
                    new object[] {"Account.ForgotPasswordConfirmation"},
                    new object[] {"Account.Lockout"},
                    new object[] {"Account.Login"},
                    new object[] {"Account.LoginWith2fa"},
                    new object[] {"Account.LoginWithRecoveryCode"},
                    new object[] {"Account.Logout"},
                    new object[] {"Account.Manage._Layout"},
                    new object[] {"Account.Manage._ManageNav"},
                    new object[] {"Account.Manage._StatusMessage"},
                    new object[] {"Account.Manage.ChangePassword"},
                    new object[] {"Account.Manage.DeletePersonalData"},
                    new object[] {"Account.Manage.Disable2fa"},
                    new object[] {"Account.Manage.DownloadPersonalData"},
                    new object[] {"Account.Manage.EnableAuthenticator"},
                    new object[] {"Account.Manage.ExternalLogins"},
                    new object[] {"Account.Manage.GenerateRecoveryCodes"},
                    new object[] {"Account.Manage.Index"},
                    new object[] {"Account.Manage.PersonalData"},
                    new object[] {"Account.Manage.ResetAuthenticator"},
                    new object[] {"Account.Manage.SetPassword"},
                    new object[] {"Account.Manage.TwoFactorAuthentication"},
                    new object[] {"Account.Register"},
                    new object[] {"Account.ResetPassword"},
                    new object[] {"Account.ResetPasswordConfirmation"}
                };
            }
        }
    }
}
