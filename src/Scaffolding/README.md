# ASP.NET Scaffolding

ASP.NET scaffolding generates boilerplate code for web apps to speed up development.

When `dotnet aspnet-codegenerator` scaffolds an MVC controller with Entity Framework and views, Create and Edit share a `_FormFields.cshtml` partial beside the two views. Customize shared fields there; the forms still submit to separate actions. Scaffolding stops if the partial already exists, unless you pass `--force` to replace it. Standalone Create and Edit views keep their fields inline.

If MSBuild fails while evaluating the project, `dotnet aspnet-codegenerator` includes the MSBuild diagnostics in the reported error. Set `codegen_trace=1` to also see MSBuild output from successful project evaluations.

For more information on ASP.NET scaffolding, see the following tutorials:

* [Add a model to an ASP.NET Core MVC app](https://docs.microsoft.com/aspnet/core/tutorials/first-mvc-app/adding-model)
* [Add a model to a Razor Pages app](https://docs.microsoft.com/aspnet/core/tutorials/razor-pages/model)
* [Tutorial: Create a web API with ASP.NET Core](https://docs.microsoft.com/aspnet/core/tutorials/first-web-api)
* [Scaffold Identity](https://docs.microsoft.com/aspnet/core/security/authentication/scaffold-identity)

This project is part of ASP.NET Core. You can find samples, documentation and getting started instructions for ASP.NET Core at the [home repository](https://github.com/dotnet/aspnetcore).
