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

## Package dependency resolution

`dotnet-aspnet-codegenerator` uses the project's restored `obj/project.assets.json`
to locate dependencies. It searches the package folders in their restore order,
including fallback folders, and uses the selected target framework's compile assets
(or runtime assets for design-time packages without compile assemblies).
Target lookup tries the original framework name before legacy Windows-version
and framework-moniker fallbacks.
Existing project compilation references take precedence over supplemental references.
An existing reference whose file is available satisfies the matching supplemental
assembly without requiring another copy in the package folder.
Assembly names are compared with or without a `.dll`/`.exe` suffix. A missing
reference is replaced when the restored package provides that assembly.
Package locations use the assets file's library paths, including normalized
prerelease version directories.

If scaffolding reports missing or invalid restore assets, a missing framework target,
or a missing package or assembly, run `dotnet restore` for the project and try again.

This dependency-resolution change applies to this branch's tool targets (.NET 8
through .NET 11). It does not provide servicing packages or backports for .NET Core 3.1,
.NET 5, or .NET 6; the historical servicing request in
[dotnet/Scaffolding#1701](https://github.com/dotnet/Scaffolding/issues/1701) remains separate.
