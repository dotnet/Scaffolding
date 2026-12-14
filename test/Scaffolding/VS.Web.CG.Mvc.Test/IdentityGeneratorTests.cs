// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System.Collections.Generic;
using System.IO;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.Text;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Identity;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class IdentityGeneratorTests
    {
        [Fact]
        public async Task StartupIdentityFallbackRunsAfterApplicationRegistrations()
        {
            using var files = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var path = Path.Combine(files.Root, "Startup.cs");
            var project = workspace.AddProject("App", LanguageNames.CSharp)
                .AddMetadataReference(MetadataReference.CreateFromFile(typeof(object).Assembly.Location))
                .AddMetadataReference(MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location));
            var document = project.AddDocument("Startup.cs", SourceText.From("""
                using Microsoft.Extensions.DependencyInjection;
                public class Startup
                {
                    public void ConfigureServices(IServiceCollection services)
                    {
                        services.AddPersistence();
                    }
                }
                """), filePath: path);
            Assert.True(workspace.TryApplyChanges(document.Project.Solution));
            var locator = new ModelTypesLocator(workspace);

            await IdentityGenerator.EnsureStartupIdentityAsync(workspace.CurrentSolution, await ProjectModifierHelper.FindStartupType(locator),
                new IdentityGeneratorTemplateModel
                {
                    UserClass = "ApplicationUser",
                    UserClassNamespace = "Domain.Users",
                    DbContextClass = "AppContext",
                    DbContextNamespace = "App.Data"
                });

            var result = File.ReadAllText(path);
            Assert.Contains("SignInManager<global::Domain.Users.ApplicationUser>", result);
            Assert.Contains("IUserStore<global::Domain.Users.ApplicationUser>", result);
            Assert.Contains("AddEntityFrameworkStores<global::App.Data.AppContext>", result);
            Assert.DoesNotContain("AddDbContext", result);
            Assert.True(result.IndexOf("AddPersistence()", System.StringComparison.Ordinal) <
                result.IndexOf("AddDefaultIdentity<", System.StringComparison.Ordinal));
        }

        [Theory]
        [InlineData(true)]
        [InlineData(false)]
        public async Task EditProgramCsRegistersDatabaseOnlyForNewContext(bool existingContext)
        {
            using var files = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var path = Path.Combine(files.Root, "Program.cs");
            var persistence = existingContext ? "host.Services.AddPersistence();" : "";
            var document = workspace.AddProject("App", LanguageNames.CSharp).AddDocument("Program.cs",
                SourceText.From($"""
                    var host = WebApplication.CreateBuilder(args);
                    {persistence}
                    var app = host.Build();
                    """), filePath: path);
            Assert.True(workspace.TryApplyChanges(document.Project.Solution));

            await IdentityGenerator.EditProgramCsForIdentity(new ModelTypesLocator(workspace),
                "AppContext", existingContext ? "ApplicationUser" : "IdentityUser",
                existingContext ? "Domain.Users" : null, "App.Data", DbProvider.SqlServer, existingContext);

            var result = File.ReadAllText(path);
            Assert.Contains(existingContext
                ? "host.Services.AddDefaultIdentity<global::Domain.Users.ApplicationUser>"
                : "host.Services.AddDefaultIdentity<IdentityUser>", result);
            Assert.Contains("AddEntityFrameworkStores<global::App.Data.AppContext>", result);
            Assert.True(result.IndexOf("AddDefaultIdentity", System.StringComparison.Ordinal) <
                result.IndexOf("host.Build()", System.StringComparison.Ordinal));
            if (existingContext)
            {
                Assert.Contains(persistence, result);
                Assert.DoesNotContain("AddDbContext", result);
                Assert.DoesNotContain("GetConnectionString", result);
                Assert.DoesNotContain("UseSqlServer", result);
            }
            else
            {
                Assert.Contains("AddDbContext<global::App.Data.AppContext>", result);
                Assert.Contains("UseSqlServer", result);
                Assert.Contains("GetConnectionString", result);
                Assert.Contains("GetConnectionString(\"AppContextConnection\")", result);
            }
        }

        public static IEnumerable<object[]> TestData
        {
            get
            {
                return new[]
                {
                    new object[] {unModifiedStrings, modifiedStrings, new string[] { "TestDbContext", null, "" }, new string[] { "TestUserClass", null, "" } }
                };
            }
        }

        [Theory]
        [MemberData(nameof(TestData))]
        public void ReplaceIdentityStringsTests(
            List<string> unModifiedStrings,
            List<string> modifiedStrings,
            string[] dbContexts,
            string[] identityUserClassNames)
        {
            foreach (var dbContext in dbContexts)
            {
                foreach (var identityUser in identityUserClassNames)
                {
                    for (int i = 0; i < unModifiedStrings.Count; i++)
                    {
                        string editResult = IdentityGenerator.EditIdentityStrings(unModifiedStrings[i], dbContext, dbContext, identityUser, DbProvider.SqlServer);
                        Assert.Contains(editResult, modifiedStrings);
                    }
                }
            }
        }

        private static readonly List<string> unModifiedStrings = new List<string> {
            "builder.Services.AddDbContext<{0}>.options.{0}(connectionString)",
            "builder.Services.AddDefaultIdentity<{0}>.AddEntityFrameworkStores<{0}>}",
            "builder.Services.AddDbContext<{0}>",
            "builder.Services.AddDefaultIdentity<{0}>",
            "builder.Services.AddEntityFrameworkStores<{0}>",
            "options.{0}(connectionString).AddDbContext<{0}>",
            "builder.Configuration.GetConnectionString(\"{0}\")",
            "builder.Configuration.GetConnectionString(\"{0}\").options.{0}(connectionString).AddDefaultIdentity<{0}>",
            null,
            ""
        };

        private static readonly List<string> modifiedStrings = new List<string> {
            "builder.Services.AddDbContext<TestDbContext>.options.UseSqlServer(connectionString)",
            "builder.Services.AddDefaultIdentity<TestUserClass>.AddEntityFrameworkStores<TestDbContext>}",
            "builder.Services.AddDbContext<TestDbContext>",
            "builder.Services.AddDefaultIdentity<TestUserClass>",
            "builder.Services.AddEntityFrameworkStores<TestDbContext>",
            "options.UseSqlServer(connectionString).AddDbContext<TestDbContext>",
            "builder.Configuration.GetConnectionString(\"TestDbContextConnection\")",
            "builder.Configuration.GetConnectionString(\"TestDbContextConnection\").options.UseSqlServer(connectionString).AddDefaultIdentity<TestUserClass>",
            "builder.Services.AddDbContext<>.options.UseSqlServer(connectionString)",
            "builder.Services.AddDefaultIdentity<>.AddEntityFrameworkStores<>}",
            "builder.Services.AddDefaultIdentity<>.AddEntityFrameworkStores<TestDbContext>}",
            "builder.Services.AddDefaultIdentity<TestUserClass>.AddEntityFrameworkStores<>}",
            "builder.Services.AddDbContext<>",
            "builder.Services.AddDefaultIdentity<>",
            "builder.Services.AddEntityFrameworkStores<>",
            "options.UseSqlServer(connectionString).AddDbContext<>",
            "builder.Configuration.GetConnectionString(\"Connection\")",
            "builder.Configuration.GetConnectionString(\"Connection\").options.UseSqlServer(connectionString).AddDefaultIdentity<TestUserClass>",
            "builder.Configuration.GetConnectionString(\"TestDbContextConnection\").options.UseSqlServer(connectionString).AddDefaultIdentity<>",
            "builder.Configuration.GetConnectionString(\"Connection\").options.UseSqlServer(connectionString).AddDefaultIdentity<>",
            "",
                ""
        };
    }
}
