# ASP.NET Scaffolding

ASP.NET scaffolding generates boilerplate code for web apps to speed up development.

If you change the Design package, rebuild the project before using `--no-build`. The tool checks the build's dependency manifest and worker assembly before dispatch.

For .NET projects, `dotnet aspnet-codegenerator` requires a project reference to the `Microsoft.VisualStudio.Web.CodeGeneration.Design` NuGet package and a bundled worker for the project's target .NET version. Install the same published version of the tool and the Design package. Before dispatch, the tool compares the two worker DLLs' assembly product versions (excluding build metadata), not the NuGet package version strings. If they differ, scaffolding reports both assembly product versions and stops before launching the worker.

To verify installed-tool dispatch, run [Test-InstalledWorker.ps1](../../test/Scaffolding/VS.Web.CG.Tools.Test/Test-InstalledWorker.ps1) with a local feed containing the tool, Design package, and their dependencies built from this checkout. The test scaffolds an MVC controller with matching packages and verifies that a mismatch is rejected before worker launch. It creates its own minimal web project without relying on an MVC project template. To test .NET 8, pass `-Framework net8.0 -SdkVersion <installed 8.0 SDK version>`. By default, the test uses the repository SDK and targets .NET 10.

For more information on ASP.NET scaffolding, see the following tutorials:

* [Add a model to an ASP.NET Core MVC app](https://docs.microsoft.com/aspnet/core/tutorials/first-mvc-app/adding-model)
* [Add a model to a Razor Pages app](https://docs.microsoft.com/aspnet/core/tutorials/razor-pages/model)
* [Tutorial: Create a web API with ASP.NET Core](https://docs.microsoft.com/aspnet/core/tutorials/first-web-api)
* [Scaffold Identity](https://docs.microsoft.com/aspnet/core/security/authentication/scaffold-identity)

This project is part of ASP.NET Core. You can find samples, documentation and getting started instructions for ASP.NET Core at the [home repository](https://github.com/dotnet/aspnetcore).
