// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.Mvc.RazorPages;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.Text;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.DotNet.Scaffolding.Shared.Project;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;
using Microsoft.VisualStudio.Web.CodeGeneration;
using Microsoft.VisualStudio.Web.CodeGeneration.Test.Sources;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Identity;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class IdentityGeneratorTests
    {
        [Theory]
        [InlineData("", "Identity.Application")]
        [InlineData("services.AddIdentityCore<IdentityUser>().AddSignInManager();", "Identity.Application")]
        [InlineData("services.AddAuthentication(\"Custom\").AddCookie(\"Custom\"); services.AddAuthentication().AddIdentityCookies(); services.AddIdentityCore<IdentityUser>().AddEntityFrameworkStores<AppContext>();", "Custom")]
        [InlineData("services.AddIdentity<IdentityUser, IdentityRole>().AddEntityFrameworkStores<AppContext>();", null)]
        [InlineData("services.AddIdentity<IdentityUser, IdentityRole>();", null)]
        [InlineData("services.AddIdentity<IdentityUser, IdentityRole>().AddClaimsPrincipalFactory<TestServices.CustomClaimsFactory>();", null)]
        [InlineData("services.AddIdentityCore<IdentityUser>().AddTokenProvider<EmailTokenProvider<IdentityUser>>(TokenOptions.DefaultProvider);", "Identity.Application")]
        [InlineData("services.AddDefaultIdentity<IdentityUser>();", "Identity.Application")]
        [InlineData("services.AddIdentity<IdentityUser, IdentityRole>().AddTokenProvider<EmailTokenProvider<IdentityUser>>(TokenOptions.DefaultProvider); services.AddSingleton<Microsoft.AspNetCore.Identity.UI.Services.IEmailSender, CustomEmailSender>();", null)]
        public async Task StartupIdentityFallbackPreservesApplicationRegistrations(string registrations, string defaultScheme)
        {
            using var files = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var path = Path.Combine(files.Root, "Startup.cs");
            var references = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator)
                .Select(path => MetadataReference.CreateFromFile(path)).ToArray();
            var project = workspace.AddProject("App", LanguageNames.CSharp).AddMetadataReferences(references);
            var document = project.AddDocument("Startup.cs", SourceText.From($$"""
                {{(registrations.Length == 0 ? "" : "using Microsoft.AspNetCore.Identity;")}}
                using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
                using Microsoft.Extensions.DependencyInjection;
                public class AppContext : IdentityDbContext { }
                namespace TestServices
                {
                    using Microsoft.AspNetCore.Identity;

                    public class CustomClaimsFactory : UserClaimsPrincipalFactory<IdentityUser, IdentityRole>
                    {
                        public CustomClaimsFactory(UserManager<IdentityUser> users, RoleManager<IdentityRole> roles,
                            Microsoft.Extensions.Options.IOptions<IdentityOptions> options) : base(users, roles, options) { }
                    }
                }
                public class CustomEmailSender : Microsoft.AspNetCore.Identity.UI.Services.IEmailSender
                {
                    public System.Threading.Tasks.Task SendEmailAsync(string email, string subject, string htmlMessage) =>
                        System.Threading.Tasks.Task.CompletedTask;
                }
                public class Startup
                {
                    public void ConfigureServices(IServiceCollection services)
                    {
                        AddPersistence(services);
                    }

                    private static void AddPersistence(IServiceCollection services)
                    {
                        services.AddDbContext<AppContext>();
                        {{registrations}}
                    }
                }
                """), filePath: path);
            Assert.True(workspace.TryApplyChanges(document.Project.Solution));
            var locator = new ModelTypesLocator(workspace);
            var source = (await document.GetTextAsync()).ToString();
            File.WriteAllText(path, source);
            var fileSystem = new MockFileSystem();

            Assert.True(await IdentityGenerator.EnsureStartupIdentityAsync(workspace.CurrentSolution, await ProjectModifierHelper.FindStartupType(locator),
                new IdentityGeneratorTemplateModel
                {
                    UserClass = nameof(IdentityUser),
                    UserClassNamespace = typeof(IdentityUser).Namespace,
                    DbContextClass = "AppContext"
                }, fileSystem));

            Assert.Equal(source, File.ReadAllText(path));
            var compilation = CSharpCompilation.Create(Path.GetRandomFileName(),
                new[] { CSharpSyntaxTree.ParseText(fileSystem.ReadAllText(path)) }, references,
                new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using var stream = new MemoryStream();
            var emitted = compilation.Emit(stream);
            Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
            var startup = Assembly.Load(stream.ToArray()).GetType("Startup");
            var services = new ServiceCollection();
            startup.GetMethod("ConfigureServices").Invoke(Activator.CreateInstance(startup), new object[] { services });
            using var provider = services.BuildServiceProvider();
            var authentication = provider.GetRequiredService<IOptions<AuthenticationOptions>>().Value;
            Assert.Equal(defaultScheme, authentication.DefaultScheme);
            Assert.Single(authentication.Schemes, scheme => scheme.Name == IdentityConstants.ApplicationScheme);
            Assert.Contains(services, service => service.ServiceType == typeof(SignInManager<IdentityUser>));
            Assert.Single(services, service => service.ServiceType == typeof(IUserStore<IdentityUser>));
            using var scope = provider.CreateScope();
            var emailSender = scope.ServiceProvider.GetRequiredService<Microsoft.AspNetCore.Identity.UI.Services.IEmailSender>();
            var tokens = provider.GetRequiredService<IOptions<IdentityOptions>>().Value.Tokens;
            var hasCustomServices = registrations.Contains("CustomEmailSender");
            Assert.Equal(hasCustomServices ? "CustomEmailSender" : "NoOpEmailSender", emailSender.GetType().Name);
            Assert.Equal(registrations.Contains("AddTokenProvider") ? typeof(EmailTokenProvider<IdentityUser>) : typeof(DataProtectorTokenProvider<IdentityUser>),
                tokens.ProviderMap[TokenOptions.DefaultProvider].ProviderType);
            Assert.Equal(typeof(EmailTokenProvider<IdentityUser>), tokens.ProviderMap[TokenOptions.DefaultEmailProvider].ProviderType);
            Assert.Single(services, service =>
                service.ServiceType == typeof(IPostConfigureOptions<RazorPagesOptions>) &&
                service.ImplementationType?.Assembly == typeof(IdentityBuilderUIExtensions).Assembly);
            if (defaultScheme == null)
            {
                Assert.NotNull(scope.ServiceProvider.GetRequiredService<IRoleStore<IdentityRole>>());
                Assert.NotNull(scope.ServiceProvider.GetRequiredService<RoleManager<IdentityRole>>());
            }
        }

        [Theory]
        [InlineData("public class Startup { public System.IServiceProvider ConfigureServices(IServiceCollection services) => null; }")]
        [InlineData("public class BaseStartup { public void ConfigureServices(IServiceCollection services) { } } public class Startup : BaseStartup { }")]
        public async Task StartupIdentityLeavesCustomProviderAndInheritedConfigurationUntouched(string startup)
        {
            using var files = new TemporaryFileProvider();
            using var workspace = new AdhocWorkspace();
            var path = Path.Combine(files.Root, "Startup.cs");
            var source = "using Microsoft.Extensions.DependencyInjection;\n" + startup;
            File.WriteAllText(path, source);
            var document = workspace.AddProject("App", LanguageNames.CSharp)
                .AddMetadataReference(MetadataReference.CreateFromFile(typeof(object).Assembly.Location))
                .AddMetadataReference(MetadataReference.CreateFromFile(typeof(Microsoft.Extensions.DependencyInjection.IServiceCollection).Assembly.Location))
                .AddDocument("Startup.cs", SourceText.From(source), filePath: path);
            Assert.True(workspace.TryApplyChanges(document.Project.Solution));
            var startupType = await ProjectModifierHelper.FindStartupType(new ModelTypesLocator(workspace));

            Assert.False(await IdentityGenerator.EnsureStartupIdentityAsync(workspace.CurrentSolution, startupType,
                new IdentityGeneratorTemplateModel(), DefaultFileSystem.Instance));
            Assert.Equal(source, File.ReadAllText(path));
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
            var identityRegistration = existingContext
                ? "host.Services.AddIdentityCore<global::Domain.Users.ApplicationUser>()"
                : "host.Services.AddDefaultIdentity<IdentityUser>";
            Assert.Contains(identityRegistration, result);
            Assert.Contains("AddEntityFrameworkStores<global::App.Data.AppContext>", result);
            Assert.True(result.IndexOf(identityRegistration, System.StringComparison.Ordinal) <
                result.IndexOf("host.Build()", System.StringComparison.Ordinal));
            if (existingContext)
            {
                Assert.Contains(persistence, result);
                Assert.Contains("Enumerable.Any(host.Services", result);
                Assert.True(result.IndexOf(persistence, System.StringComparison.Ordinal) <
                    result.IndexOf("Enumerable.Any(host.Services", System.StringComparison.Ordinal));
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
