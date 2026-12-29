// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Versioning;
using Microsoft.Extensions.Internal;
using Xunit;
using Xunit.Abstractions;

namespace Microsoft.VisualStudio.Web.CodeGeneration.E2E_Test
{
    [Collection("E2E_Tests")]
    public class RazorPageScaffolderTests : E2ETestBase
    {

        private static string[] EMPTY_PAGE_ARGS = new string[] { "-c", Configuration, "razorpage", "EmptyPage", "Empty", "--bootstrapVersion", "3" };
        private static string[] PAGE_WITH_DATACONTEXT = new string[] { "-c", Configuration, "razorpage", "CarCreate", "Create", "--model", "Library1.Models.Car", "--dataContext", "WebApplication1.Models.CarContext", "--referenceScriptLibraries", "--bootstrapVersion", "4" };
        private static string[] CRUD_PAGES = new string[] { "-c", Configuration, "razorpage", "--model", "Library1.Models.Car", "--dataContext", "WebApplication1.Models.CarContext", "--referenceScriptLibraries", "--partialView", "--bootstrapVersion", "5" };
        private static string[] PAGE_WITH_DATACONTEXT_IN_DEPENDENCY = new string[] { "-c", Configuration, "razorpage", "CarCreate", "Create", "--model", "Library1.Models.Car", "--dataContext", "DAL.CarContext", "--referenceScriptLibraries", "--bootstrapVersion", "4" };

        public RazorPageScaffolderTests(ITestOutputHelper output)
            : base(output)
        {

        }

        public static IEnumerable<object[]> TestData
        {
            get
            {
                return new[]
                {
                    new object[]    // Empty Razor Page.
                    {
                        new []
                        {
                            Path.Combine("RazorPages", "EmptyPage.txt"),
                            Path.Combine("RazorPages", "EmptyPageCs.txt")
                        },
                        new string[]
                        {
                            "EmptyPage.cshtml",
                            "EmptyPage.cshtml.cs"
                        },
                        EMPTY_PAGE_ARGS
                    },
                    new object[]    // Razor Page with Model and DataContext
                    {
                        new []
                        {
                            Path.Combine("RazorPages", "CarCreate.txt"),
                            Path.Combine("RazorPages", "CarCreateCs.txt"),
                        },
                        new []
                        {
                            "CarCreate.cshtml",
                            "CarCreate.cshtml.cs"
                        },
                        PAGE_WITH_DATACONTEXT
                    },
                    new object[]    // CRUD Razor pages.
                    {
                        new []
                        {
                            Path.Combine("RazorPages", "Crud", "Create.txt"),
                            Path.Combine("RazorPages", "Crud", "CreateCs.txt"),
                            Path.Combine("RazorPages", "Crud", "Delete.txt"),
                            Path.Combine("RazorPages", "Crud", "DeleteCs.txt"),
                            Path.Combine("RazorPages", "Crud", "Details.txt"),
                            Path.Combine("RazorPages", "Crud", "DetailsCs.txt"),
                            Path.Combine("RazorPages", "Crud", "Edit.txt"),
                            Path.Combine("RazorPages", "Crud", "EditCs.txt"),
                            Path.Combine("RazorPages", "Crud", "Index.txt"),
                            Path.Combine("RazorPages", "Crud", "IndexCs.txt"),
                        },
                        new []
                        {
                            "Create.cshtml",
                            "Create.cshtml.cs",
                            "Delete.cshtml",
                            "Delete.cshtml.cs",
                            "Details.cshtml",
                            "Details.cshtml.cs",
                            "Edit.cshtml",
                            "Edit.cshtml.cs",
                            "Index.cshtml",
                            "Index.cshtml.cs",
                        },
                        CRUD_PAGES
                    }
                };
            }
        }

        [SkippableTheory, MemberData(nameof(TestData))]
        public void TestViewGenerator(string[] baselineFiles, string[] generatedFilePaths, string[] args)
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupProjects(fileProvider, Output);
                TestProjectPath = Path.Combine(fileProvider.Root, "Root");
                var invocationArgs = new[] { "-p", Path.Combine(TestProjectPath, "Test.csproj") }
                    .Concat(args)
                    .ToArray();

                Scaffold(invocationArgs, TestProjectPath);
                for (int i = 0; i < generatedFilePaths.Length; i++)
                {
                    var generatedFilePath = Path.Combine(TestProjectPath, generatedFilePaths[i]);
                    VerifyFileAndContent(generatedFilePath, baselineFiles[i]);
                }
            }
        }

        [SkippableFact]
        public void RazorPagesWithUnqualifiedNewContextBuilds()
        {
            Skip.If(string.IsNullOrEmpty(Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests")));

            var assembly = typeof(RazorPageScaffolderTests).Assembly;
            var metadata = assembly.GetCustomAttributes<AssemblyMetadataAttribute>().ToDictionary(a => a.Key, a => a.Value);
            var frameworkVersion = new FrameworkName(assembly.GetCustomAttribute<TargetFrameworkAttribute>().FrameworkName).Version;

            using (var fileProvider = new TemporaryFileProvider())
            {
                TestProjectPath = fileProvider.Root;
                void RunDotNet(params string[] args)
                {
                    Output.WriteLine($"Executing dotnet {string.Join(" ", args)}");
                    var result = Command.CreateDotNet(args[0], args.Skip(1))
                        .InWorkingDirectory(TestProjectPath)
                        .OnOutputLine(Output.WriteLine)
                        .OnErrorLine(Output.WriteLine)
                        .Execute();
                    Assert.Equal(0, result.ExitCode);
                }

                RunDotNet("new", "webapp", "--name", "RazorPagesMovie", "--output", TestProjectPath,
                    "--framework", $"net{frameworkVersion.Major}.{frameworkVersion.Minor}", "--no-restore");
                fileProvider.Add("Movie.cs", @"namespace RazorPagesMovie.Models;
public class Movie
{
    public int Id { get; set; }
    public string Title { get; set; } = string.Empty;
}");
                foreach (var package in new[]
                {
                    "Microsoft.EntityFrameworkCore.Design",
                    "Microsoft.EntityFrameworkCore.Sqlite",
                    "Microsoft.EntityFrameworkCore.SqlServer",
                    "Microsoft.EntityFrameworkCore.Tools"
                })
                {
                    RunDotNet("add", "package", package, "--version", metadata["EntityFrameworkPackageVersion"], "--no-restore");
                }
                RunDotNet("add", "package", "Microsoft.VisualStudio.Web.CodeGeneration.Design",
                    "--version", metadata["ScaffoldingPackageVersion"], "--no-restore");
                RunDotNet("restore");
                RunDotNet("aspnet-codegenerator", "razorpage", "-m", "Movie", "-dc", "RazorPagesMovieContext",
                    "-udl", "-outDir", Path.Combine("Pages", "Movies"), "--referenceScriptLibraries", "-dbProvider", "sqlite");

                var contextFile = Path.Combine(TestProjectPath, "Data", "RazorPagesMovieContext.cs");
                Assert.True(File.Exists(contextFile), $"Expected generated context: {contextFile}");
                Assert.Contains("namespace RazorPagesMovie.Data", File.ReadAllText(contextFile));
                var program = File.ReadAllText(Path.Combine(TestProjectPath, "Program.cs"));
                Assert.Contains("using RazorPagesMovie.Data;", program);
                Assert.Contains("AddDbContext<RazorPagesMovieContext>", program);
                foreach (var page in new[] { "Create", "Delete", "Details", "Edit", "Index" })
                {
                    Assert.Contains("RazorPagesMovie.Data.RazorPagesMovieContext",
                        File.ReadAllText(Path.Combine(TestProjectPath, "Pages", "Movies", page + ".cshtml.cs")));
                }

                RunDotNet("build", "--no-restore");
            }
        }

        [SkippableFact]
        public void TestRazorPagesWithDbContextInDependency()
        {
            string runSkippableTests = Environment.GetEnvironmentVariable("SCAFFOLDING_RunSkippableTests");
            Skip.If(string.IsNullOrEmpty(runSkippableTests));

            using (var fileProvider = new TemporaryFileProvider())
            {
                new MsBuildProjectSetupHelper().SetupProjectsWithDbContextInDependency(fileProvider, Output);
                TestProjectPath = Path.Combine(fileProvider.Root, "Root");
                var invocationArgs = new[] { "-p", Path.Combine(TestProjectPath, "Test.csproj") }
                    .Concat(PAGE_WITH_DATACONTEXT_IN_DEPENDENCY)
                    .ToArray();

                Scaffold(invocationArgs, TestProjectPath);
                VerifyFileAndContent(Path.Combine(TestProjectPath, "CarCreate.cshtml"), Path.Combine("RazorPages", "CarCreate.txt"));
                VerifyFileAndContent(Path.Combine(TestProjectPath, "CarCreate.cshtml.cs"), Path.Combine("RazorPages", "CarCreateCsWithDAL.txt"));
            }
        }
    }
}
