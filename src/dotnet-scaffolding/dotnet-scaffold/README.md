New and improved scaffolding experience. 
More details coming soon!

### MVC controller scaffolding

EF MVC controllers use the project's evaluated root namespace with `.Controllers`
after normalizing invalid identifier characters and escaping C# keywords,
and conventional `id` route parameters, including models whose key is named
`ProductId`. With `--views`, views are written beneath `Views\<controller-name>`
with the trailing `Controller` suffix removed, independently of the model name.
Standalone `views` scaffolding continues to use the model name.

If a namespace segment conflicts with an existing type, underscores are
prefixed to that segment until it is distinct, and scaffolding logs the chosen namespace.
Edit and Delete forms explicitly include the entity key as the `id` route value,
including when their GET pages were opened with a query-string ID.
Their POST actions bind `id` from the route, not from a non-key `Id` form field.
GET actions continue to accept route or query-string IDs. Model and context type
references are globally qualified to avoid shadowing by namespace segments.

Connection-string updates accept JSON comments and trailing commas in
`appsettings.json`, matching ASP.NET Core configuration. Updates insert only the
required property or replace a null value, preserving existing comments and
surrounding formatting. Section and connection-string names are matched
case-insensitively, like ASP.NET Core configuration.
Existing connection-string values are not overwritten.

The new `dotnet scaffold` engine uses compiled T4 templates; it does not load
legacy custom Razor template overrides. Adding support for these overrides is
outside the scope of this fix.

### Running interactively without a project

If the selected scaffolder requires a project and none is found, the interactive
flow stops with an error instead of showing an empty project picker. Run
`dotnet scaffold` again from a directory containing a .NET project. Scaffolders
that do not require a project can still run from an empty directory.
Solution entries that point to missing project files are ignored.

### Existing template files and failures

When a template file already exists, scaffolding compares its decoded text,
allowing equivalent files with or without a Unicode byte order mark. Matching
files are preserved without rewriting their encoding. Different text remains a
conflict unless the step explicitly enables overwriting.
When overwriting is disabled, files that cannot be decoded for comparison are
also reported as conflicts and preserved.

Interactive ASP.NET and Aspire failures include logged errors along with the
command exit code. A failed operation may have already modified the project;
review those changes before retrying.

### Initial Identity migration

This option applies only to the modern `dotnet scaffold aspnet identity`
command. It provides partial support for
[dotnet/Scaffolding#739](https://github.com/dotnet/Scaffolding/issues/739);
it does not change legacy `dotnet aspnet-codegenerator identity`, the Visual
Studio Identity wizard, or `blazor-identity`. Those experiences remain outside
this change, so this feature alone should not be used to close the issue.

By default, `dotnet scaffold aspnet identity` does not create EF Core
migrations. To generate the initial migration when scaffolding a **new**
Identity `DbContext`, use `--create-initial-migration`:

```powershell
$project = (Resolve-Path .\MyWebApp\MyWebApp.csproj).Path
dotnet scaffold aspnet identity --project $project --dataContext ApplicationDbContext --dbProvider sqlite-efcore --create-initial-migration
```

Install or restore `dotnet-ef` for the project first, using a version
compatible with the project's EF Core packages. Create a local tool manifest
with `dotnet new tool-manifest` if one does not already exist. For example,
for a .NET 10 project with EF Core 10, use
`dotnet tool install dotnet-ef --version "10.0.*"` from the project directory.

The scaffolder writes `CreateIdentitySchema` and the model snapshot to
`Data/Migrations`. It does not apply the migration. Review the generated
files before running `dotnet ef database update`. If the selected context
already exists, omit the flag and manage that context's migrations separately,
even when using `--overwrite`.

The scaffolder checks that `dotnet ef` is available before writing Identity
source files. This check can still restore project dependencies and write
build metadata; it does not guarantee an untouched project directory.
EF Core must be able to create the context at design time. For a project
without `appsettings.json`, provide the context's connection string through
the project's configuration before generating the migration.
If migration generation fails after scaffolding, generated Identity files are
not rolled back. Fix the reported EF error and run the
`dotnet ef migrations add` command shown in the output.

### Empty MVC Razor views

For .NET 8, 9, 10 and 11 projects, `razorview-empty` can place a view under a
folder relative to the project's default `Views` root:

```powershell
dotnet scaffold aspnet razorview-empty --project ".\MyMvcApp\MyMvcApp.csproj" --name Index --relativeFolderPath "Home"
```

This creates `Views\Home\Index.cshtml` inside `MyMvcApp`. If the caller already
includes the root folder, `--relativeFolderPath "Views\Home"` is normalized to
the same destination instead of creating `Views\Views\Home`.

The command also accepts a nested path in `--name`, such as `--name "Home/Index"`.
Absolute paths, traversal segments such as `..`, and segments containing invalid
file name characters for the current platform are rejected before creating folders.

This command creates an empty view using `dotnet new view`. It does not infer a
controller-specific destination from the view name alone; integrations that know
the controller context must pass the destination explicitly.

### Entra ID account selection

The interactive **Select Existing Application** picker displays each application's
name and client ID once. It starts at the first application and sizes pages to
the terminal's available rows, including wrapped labels, to keep the selection
visible while navigating with the Up and Down arrow keys.
If three full labels cannot fit, the picker shortens the middle of long display
labels with `...`. Selecting an application still uses its complete original value.
If you choose to use an existing application, you must select one. When Azure
CLI discovery returns no choices for a required picker, the error names the
missing selection.

Entra ID scaffolding currently uses both `dotnet msidentity` and the Azure CLI.
Before creating or updating an application, scaffolding verifies that the Azure
CLI's active tenant and user match the selected `--tenantId` and `--username`.
Service principal logins cannot be used in place of the selected user.
Tenant GUIDs and tenant domains are supported. For a domain selection, the CLI
reads the issuer from Microsoft's HTTPS OpenID Connect discovery endpoint and
compares its canonical tenant GUID with the active account. Discovery failure
fails validation; it does not fall back to accepting an unverified tenant.

If validation fails, run `az login --tenant <tenant-id> --allow-no-subscriptions`,
sign in as the selected user, and verify the active identity with
`az account show` before retrying. Scaffolding does not switch the CLI account
automatically.

Authorization is configured before creating a development client secret or
updating app settings. If authorization, secret configuration, or app-settings
persistence fails, scaffolding attempts to delete only the application created
during that run, including its
password credentials. Existing applications are never deleted. Cleanup failures
identify the application and tenant requiring manual removal.

Cleanup uses `dotnet msidentity` with the selected tenant and username, not the
ambient Azure CLI account. Deleting the application also deletes its service
principal in its home tenant, as described in
[Microsoft Entra application removal documentation](https://learn.microsoft.com/en-us/entra/identity-platform/howto-remove-app).
Service principals in other tenants are outside this cleanup scope.
No new password credential is created when using an existing application.

The CLI identity is checked again immediately before authorization. These checks
do not lock the global CLI session: another process could still change it between
validation and the update. Avoid changing the CLI account during scaffolding.
This is the issue's CLI-validation fallback, not a retained Graph credential.
It validates the Azure CLI account, not the effective account returned by
MSIdentity's separate interactive authentication. When prompted by MSIdentity,
sign in as the selected user; its current authentication implementation does not
enforce the returned username. Preflight therefore does not guarantee the
effective identity of every operation.

Project detection runs before registration so a detection failure cannot leave
a newly created application or credential.
New applications are created with MSIdentity's `--create-app-registration`
command, which does not write project configuration after creation.
Cleanup with an explicit client ID, tenant, and username bypasses project
configuration inference, so damaged local settings cannot block deletion.

MSIdentity also attempts to delete a partially created registration using its
returned object ID and the same Graph client if a subsequent registration
operation fails. This requires the updated MSIdentity tool, not just an updated
scaffolder. Before creating an application, scaffolding checks the capabilities
of the tool actually invoked by `dotnet msidentity`. It must report
`registration-cleanup` through `--get-capabilities`; older tools (including ones
that merely print help for an unknown command) are rejected before creation.
Install an updated build containing this fix, updating the global tool or local
tool manifest as applicable. A version number alone is not used because older
development builds can share the same release version.
If deletion fails, its diagnostics identify the resource for manual
removal; no deletion targets are discovered by display name.

Once the new application's identifier has been recorded, cleanup is best-effort
and covers authorization, credential setup, and app-settings persistence, not
subsequent package installation or code generation failures. If registration
fails before Graph returns an identifier (for example, an ambiguous network
failure during creation), inspect the selected tenant manually.
Settings persistence prepares both settings files before writing. If a write
is needed, only scaffold-managed identity properties are merged into development
settings; development-only credentials and unrelated properties are preserved.
Both settings files match property names case-insensitively and accept comments
and trailing commas, consistent with
ASP.NET Core JSON configuration. Rewriting serializes JSON without preserving
comments or original formatting.
If a write
fails, it attempts to restore the original contents of every attempted settings
write, removing a newly created settings file when necessary. Restoration errors
identify files requiring manual recovery. This is not full-run rollback:
previous project-file edits and saved user secrets are not restored or removed.
After a failed run, check local configuration before retrying.
