// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.DotNet.Scaffolding.Shared;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating;
using Microsoft.VisualStudio.Web.CodeGeneration.Templating.Compilation;
using Microsoft.VisualStudio.Web.CodeGenerators.Mvc.Identity;
using Moq;
using Xunit;

namespace Microsoft.VisualStudio.Web.CodeGenerators.Mvc
{
    public class IdentityHostingStartupTemplateTests
    {
        [Theory]
        [InlineData("Bootstrap4", DbProvider.SqlServer, "UseSqlServer")]
        [InlineData("Bootstrap5", DbProvider.SqlServer, "UseSqlServer")]
        [InlineData("Bootstrap4", DbProvider.SQLite, "UseSqlite")]
        [InlineData("Bootstrap5", DbProvider.SQLite, "UseSqlite")]
        public async Task HostingStartup_RendersSelectedProvider(string bootstrapVersion, DbProvider provider, string expectedMethod)
        {
            var root = new DirectoryInfo(AppContext.BaseDirectory);
            while (!Directory.Exists(Path.Combine(root.FullName, "src", "Scaffolding")))
            {
                root = root.Parent;
            }

            var template = File.ReadAllText(Path.Combine(root.FullName, "src", "Scaffolding", "VS.Web.CG.Mvc",
                "Templates", "Identity", bootstrapVersion, "IdentityHostingStartup.cshtml"));
            var compiler = new Mock<ICompilationService>();
            compiler.Setup(service => service.Compile(It.IsAny<string>())).Returns((string source) =>
            {
                var paths = ((string)AppContext.GetData("TRUSTED_PLATFORM_ASSEMBLIES")).Split(Path.PathSeparator)
                    .Concat(new[] { typeof(RazorTemplateBase).Assembly.Location, typeof(IdentityGeneratorTemplateModel2).Assembly.Location })
                    .Where(path => path != typeof(DbProvider).Assembly.Location)
                    .Distinct();
                var compilation = CSharpCompilation.Create(Path.GetRandomFileName(),
                    new[] { CSharpSyntaxTree.ParseText(source) },
                    paths.Select(path => MetadataReference.CreateFromFile(path)),
                    new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
                using var stream = new MemoryStream();
                var emitted = compilation.Emit(stream);
                Assert.True(emitted.Success, string.Join(Environment.NewLine, emitted.Diagnostics));
                var assembly = Assembly.Load(stream.ToArray());
                return CompilationResult.Successful(source, assembly.GetExportedTypes().Single());
            });
            var model = new IdentityGeneratorTemplateModel2
            {
                DatabaseProvider = provider,
                IsUsingExistingDbContext = false,
                Namespace = "Example.Areas.Identity",
                ApplicationName = "Example",
                DbContextClass = "ApplicationDbContext",
                DbContextNamespace = "Example.Data",
                UserClass = "IdentityUser",
                UserClassNamespace = "Microsoft.AspNetCore.Identity"
            };

            var result = await new RazorTemplating(compiler.Object).RunTemplateAsync(template, model);

            Assert.Null(result.ProcessingException);
            Assert.Contains("options." + expectedMethod + "(", result.GeneratedText);
            Assert.DoesNotContain(expectedMethod == "UseSqlServer" ? "options.UseSqlite(" : "options.UseSqlServer(", result.GeneratedText);
        }
    }
}
