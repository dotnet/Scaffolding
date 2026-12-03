# ASP.NET Scaffolding

ASP.NET scaffolding generates boilerplate code for web apps to speed up development.

For more information on ASP.NET scaffolding, see the following tutorials:

* [Add a model to an ASP.NET Core MVC app](https://docs.microsoft.com/aspnet/core/tutorials/first-mvc-app/adding-model)
* [Add a model to a Razor Pages app](https://docs.microsoft.com/aspnet/core/tutorials/razor-pages/model)
* [Tutorial: Create a web API with ASP.NET Core](https://docs.microsoft.com/aspnet/core/tutorials/first-web-api)
* [Scaffold Identity](https://docs.microsoft.com/aspnet/core/security/authentication/scaffold-identity)

This project is part of ASP.NET Core. You can find samples, documentation and getting started instructions for ASP.NET Core at the [home repository](https://github.com/dotnet/aspnetcore).

## Database provider options

For Entity Framework scaffolding with `dotnet aspnet-codegenerator`, use
`--databaseProvider sqlite` to select SQLite. The obsolete switches `--useSqlite`,
`--useSqLite`, and `-sqlite` are accepted by the generators that still expose
legacy compatibility aliases; the Minimal API scaffolder intentionally does not
accept them.

Combining a SQLite switch with `--databaseProvider sqlite` is allowed (provider
names are case-insensitive). Combining it with a different provider is rejected,
as are unrecognized provider names. When neither option is supplied, the existing
default behavior is unchanged.
