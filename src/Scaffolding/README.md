# ASP.NET Scaffolding

ASP.NET scaffolding generates boilerplate code for web apps to speed up development.

When `dotnet aspnet-codegenerator` scaffolds an MVC controller with Entity Framework and views, the built-in Create and Edit templates share a `_FormFields.cshtml` partial beside the two views. Customize shared fields there; the forms still submit to separate actions. When the selected views use the shared fields template, the scaffolder resolves and compiles it before writing EF or controller files. An existing partial blocks regeneration unless you pass `--force` to replace it. Standalone Create and Edit views keep their fields inline.

Project-local Create and Edit templates keep their own field markup unless they opt in by starting with the `@* SharedFormFields *@` Razor comment. When `Model.UseSharedFormFields` is `true`, emit the partial and pass a Boolean `IsEditForm` value in its `ViewData` (`false` for Create, `true` for Edit). Otherwise, render `Model.FormFields` inline. Scaffolding generates the partial only when both selected templates opt in.

If MSBuild fails while evaluating the project or doesn't produce a valid project context, `dotnet aspnet-codegenerator` includes the MSBuild diagnostics in the reported error. Set `codegen_trace=1` to also see MSBuild output from successful project evaluations.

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
