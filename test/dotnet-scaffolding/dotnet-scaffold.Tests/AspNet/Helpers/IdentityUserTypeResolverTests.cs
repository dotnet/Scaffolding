// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System.Collections.Generic;
using System.Linq;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.Helpers;

public class IdentityUserTypeResolverTests
{
    // Minimal stand-ins for the ASP.NET Core Identity APIs, declared on the same types and namespaces as the real
    // extension methods so the semantic model can bind registrations.
    private const string IdentityStubs = """
        namespace Microsoft.AspNetCore.Identity
        {
            public class IdentityUser { }
            public class IdentityRole { }
        }
        namespace Microsoft.Extensions.DependencyInjection
        {
            public static class IdentityServiceCollectionExtensions
            {
                public static object AddIdentity<TUser, TRole>(this object services) => services;
                public static object AddIdentityCore<TUser>(this object services) => services;
            }
            public static class IdentityServiceCollectionUIExtensions
            {
                public static object AddDefaultIdentity<TUser>(this object services) => services;
            }
        }
        namespace Microsoft.AspNetCore.Identity.EntityFrameworkCore
        {
            public class IdentityDbContext { }
            public class IdentityDbContext<TUser> { }
        }
        """;

    [Fact]
    public void FindRegisteredUserType_UsesRegisteredIdentityUser_EvenWhenApplicationUserExists()
    {
        var compilation = Compile(IdentityStubs, """
            using Microsoft.AspNetCore.Identity;
            using Microsoft.Extensions.DependencyInjection;
            namespace MyApp.Data { public class ApplicationUser : IdentityUser { } }
            namespace MyApp { public static class Startup { public static void Configure(object services) => services.AddDefaultIdentity<IdentityUser>(); } }
            """);

        var result = IdentityUserTypeResolver.FindRegisteredUserType(GetDocuments(compilation), GetProjectClasses(compilation));

        Assert.Equal(new IdentityUserType("IdentityUser", "Microsoft.AspNetCore.Identity"), result);
    }

    [Fact]
    public void FindRegisteredUserType_UsesCustomUserType()
    {
        var compilation = Compile(IdentityStubs, """
            using Microsoft.AspNetCore.Identity;
            using Microsoft.Extensions.DependencyInjection;
            namespace MyApp.Models { public class AppUser : IdentityUser { } }
            namespace MyApp { public static class Startup { public static void Configure(object services) => services.AddIdentity<MyApp.Models.AppUser, IdentityRole>(); } }
            """);

        var result = IdentityUserTypeResolver.FindRegisteredUserType(GetDocuments(compilation), GetProjectClasses(compilation));

        Assert.Equal(new IdentityUserType("AppUser", "MyApp.Models"), result);
    }

    [Fact]
    public void FindRegisteredUserType_IgnoresUnrelatedMethodsWithIdentityNames()
    {
        var compilation = Compile(IdentityStubs, """
            using Microsoft.AspNetCore.Identity;
            using Microsoft.Extensions.DependencyInjection;
            namespace MyApp.Audit
            {
                public class AuditUser { }
                public class AuditRole { }
                public static class AuditExtensions
                {
                    public static object AddIdentity<TUser, TRole>(object services) => services;
                    public static object AddIdentityCore<TUser>(object services) => services;
                }
            }
            namespace MyApp.Models { public class AppUser : IdentityUser { } }
            namespace MyApp
            {
                public static class Startup
                {
                    public static void Configure(object services)
                    {
                        MyApp.Audit.AuditExtensions.AddIdentity<MyApp.Audit.AuditUser, MyApp.Audit.AuditRole>(services);
                        MyApp.Audit.AuditExtensions.AddIdentityCore<MyApp.Audit.AuditUser>(services);
                        services.AddDefaultIdentity<MyApp.Models.AppUser>();
                    }
                }
            }
            """);

        var result = IdentityUserTypeResolver.FindRegisteredUserType(GetDocuments(compilation), GetProjectClasses(compilation));

        Assert.Equal(new IdentityUserType("AppUser", "MyApp.Models"), result);
    }

    [Fact]
    public void FindRegisteredUserType_IgnoresOnlyUnrelatedRegistrationMethods()
    {
        var compilation = Compile(IdentityStubs, """
            namespace MyApp.Audit
            {
                public class AuditUser { }
                public static class AuditExtensions { public static object AddIdentityCore<TUser>(this object services) => services; }
            }
            namespace MyApp
            {
                using MyApp.Audit;
                public static class Startup { public static void Configure(object services) => services.AddIdentityCore<AuditUser>(); }
            }
            """);

        Assert.Null(IdentityUserTypeResolver.FindRegisteredUserType(GetDocuments(compilation), GetProjectClasses(compilation)));
    }

    [Fact]
    public void FindRegisteredUserType_WithGlobalNamespaceUser_ReturnsEmptyNamespace()
    {
        var compilation = Compile(IdentityStubs, """
            using Microsoft.AspNetCore.Identity;
            using Microsoft.Extensions.DependencyInjection;
            public class AppUser : IdentityUser { }
            public static class Startup { public static void Configure(object services) => services.AddDefaultIdentity<AppUser>(); }
            """);

        var result = IdentityUserTypeResolver.FindRegisteredUserType(GetDocuments(compilation), GetProjectClasses(compilation));

        Assert.Equal(new IdentityUserType("AppUser", string.Empty), result);
    }

    [Theory]
    [InlineData("builder.Services.AddDefaultIdentity<IdentityUser>();", "IdentityUser", "Microsoft.AspNetCore.Identity")]
    [InlineData("builder.Services.AddIdentity<AppUser, IdentityRole>();", "AppUser", "MyApp.Models")]
    [InlineData("builder.Services.AddIdentityCore<global::Other.Users.ExternalUser>();", "ExternalUser", "Other.Users")]
    public void FindRegisteredUserType_WithoutIdentityReferences_FallsBackToSyntax(string registration, string expectedName, string expectedNamespace)
    {
        // Mirrors CodeService's fallback compilation, which lacks ASP.NET Core references.
        var compilation = Compile(
            "namespace MyApp.Models { public class AppUser : Microsoft.AspNetCore.Identity.IdentityUser { } }",
            $"var builder = WebApplication.CreateBuilder(args);\n{registration}");

        var result = IdentityUserTypeResolver.FindRegisteredUserType(GetDocuments(compilation), GetProjectClasses(compilation));

        Assert.Equal(new IdentityUserType(expectedName, expectedNamespace), result);
    }

    [Fact]
    public void FindRegisteredUserType_WithoutIdentityReferences_SkipsMethodsDeclaredByProject()
    {
        var compilation = Compile(
            """
            namespace MyApp.Models { public class AppUser : Microsoft.AspNetCore.Identity.IdentityUser { } }
            namespace MyApp.Audit
            {
                public class AuditUser { }
                public static class AuditExtensions { public static object AddIdentityCore<TUser>(this object services) => services; }
            }
            """,
            """
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddIdentityCore<MyApp.Audit.AuditUser>();
            builder.Services.AddDefaultIdentity<MyApp.Models.AppUser>();
            """);

        var result = IdentityUserTypeResolver.FindRegisteredUserType(GetDocuments(compilation), GetProjectClasses(compilation));

        Assert.Equal(new IdentityUserType("AppUser", "MyApp.Models"), result);
    }

    [Fact]
    public void FindRegisteredUserType_WithoutRegistration_ReturnsNull()
    {
        var compilation = Compile("var builder = WebApplication.CreateBuilder(args);");

        Assert.Null(IdentityUserTypeResolver.FindRegisteredUserType(GetDocuments(compilation), GetProjectClasses(compilation)));
    }

    [Theory]
    [InlineData("IdentityDbContext<MyApp.Models.AppUser>", "AppUser", "MyApp.Models")]
    [InlineData("IdentityDbContext", "IdentityUser", "Microsoft.AspNetCore.Identity")]
    public void FindDbContextUserType_UsesIdentityDbContextUserType(string baseType, string expectedName, string expectedNamespace)
    {
        var compilation = Compile(IdentityStubs, $$"""
            using Microsoft.AspNetCore.Identity.EntityFrameworkCore;
            namespace MyApp.Models { public class AppUser : Microsoft.AspNetCore.Identity.IdentityUser { } }
            namespace MyApp.Data { public class AppDbContext : {{baseType}} { } }
            """);
        var classes = GetProjectClasses(compilation);

        var result = IdentityUserTypeResolver.FindDbContextUserType(classes.Single(x => x.Name == "AppDbContext"), classes);

        Assert.Equal(new IdentityUserType(expectedName, expectedNamespace), result);
    }

    [Fact]
    public void FindExistingDefaultUserClass_PrefersPreferredNamespace()
    {
        var compilation = Compile("""
            namespace MyApp.Legacy { public class ApplicationUser { } }
            namespace MyApp.Data { public class ApplicationUser { } }
            """);

        var result = IdentityUserTypeResolver.FindExistingDefaultUserClass(GetProjectClasses(compilation), "MyApp.Data");

        Assert.Equal(new IdentityUserType("ApplicationUser", "MyApp.Data"), result);
    }

    private static CSharpCompilation Compile(params string[] sources) =>
        CSharpCompilation.Create(
            "TestAssembly",
            sources.Select(source => CSharpSyntaxTree.ParseText(source)),
            [MetadataReference.CreateFromFile(typeof(object).Assembly.Location)],
            new CSharpCompilationOptions(OutputKind.ConsoleApplication));

    private static List<(SyntaxNode Root, SemanticModel? Model)> GetDocuments(Compilation compilation) =>
        compilation.SyntaxTrees.Select(tree => (tree.GetRoot(), (SemanticModel?)compilation.GetSemanticModel(tree))).ToList();

    // Excludes the framework stubs, which represent framework types rather than project classes.
    private static List<ISymbol> GetProjectClasses(Compilation compilation) =>
        compilation.GetSymbolsWithName(_ => true, SymbolFilter.Type)
            .OfType<INamedTypeSymbol>()
            .Where(x => !x.ContainingNamespace.ToDisplayString().StartsWith("Microsoft.", System.StringComparison.Ordinal))
            .Cast<ISymbol>()
            .ToList();
}
