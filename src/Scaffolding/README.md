# ASP.NET Scaffolding

ASP.NET scaffolding generates boilerplate code for web apps to speed up development.

For more information on ASP.NET scaffolding, see the following tutorials:

* [Add a model to an ASP.NET Core MVC app](https://docs.microsoft.com/aspnet/core/tutorials/first-mvc-app/adding-model)
* [Add a model to a Razor Pages app](https://docs.microsoft.com/aspnet/core/tutorials/razor-pages/model)
* [Tutorial: Create a web API with ASP.NET Core](https://docs.microsoft.com/aspnet/core/tutorials/first-web-api)
* [Scaffold Identity](https://docs.microsoft.com/aspnet/core/security/authentication/scaffold-identity)

When scaffolding Identity against an existing `DbContext`, keep the application's
database registration. If the application already configures authentication, it
also owns the Identity cookie schemes; verify those schemes are registered before
using the scaffolded pages. For an inherited `Startup.ConfigureServices` or one
that returns a custom service provider, scaffolding leaves the startup code
unchanged. Verify that the application registers Identity and its stores for
the selected context.

This project is part of ASP.NET Core. You can find samples, documentation and getting started instructions for ASP.NET Core at the [home repository](https://github.com/dotnet/aspnetcore).
