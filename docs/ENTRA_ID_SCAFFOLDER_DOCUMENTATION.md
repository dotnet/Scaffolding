# Microsoft Entra ID Scaffolder Documentation

## Table of Contents
- [Overview](#overview)
- [What is the Entra ID Scaffolder?](#what-is-the-entra-id-scaffolder)
- [Key Features](#key-features)
- [Prerequisites](#prerequisites)
- [Getting Started](#getting-started)
- [Command Usage](#command-usage)
- [Options Reference](#options-reference)
- [Common Scenarios](#common-scenarios)
- [What the Scaffolder Does](#what-the-scaffolder-does)
- [Supported Project Types](#supported-project-types)
- [Troubleshooting](#troubleshooting)
- [Best Practices](#best-practices)

---

## Overview

The **Microsoft Entra ID Scaffolder** is a command-line scaffolder (`dotnet scaffold aspnet entra-id`) that adds Microsoft Entra ID (formerly Azure AD) authentication to existing ASP.NET Core applications. The tool automates the process of:

- Registering or updating app registrations in Microsoft Entra ID
- Generating authentication-related code files
- Configuring application settings (appsettings.json, user secrets)
- Adding necessary NuGet packages
- Modifying existing code to integrate authentication

---

## What is the Entra ID Scaffolder?

The Entra ID Scaffolder is part of the modern .NET scaffolding system that helps developers add Microsoft Entra ID authentication to their **existing** ASP.NET Core applications. Unlike tools that create new projects with authentication, this scaffolder retrofits authentication into projects that were created without it.

### Why Use It?

- **Add Auth to Existing Projects**: Quickly add Entra ID authentication to applications without starting over
- **Automates Complex Setup**: Handles app registration, code generation, and configuration automatically
- **Leverages Azure CLI**: Uses your existing Azure credentials from the Azure CLI
- **Reduces Errors**: Ensures consistent and correct authentication implementation
- **Blazor Focus**: Optimized for server-hosted Blazor Web Apps, including interactive WebAssembly and Auto
- **Interactive Experience**: Offers choices for creating new or selecting existing app registrations

---

## Key Features

### 1. **Automatic App Registration**
- Creates new app registrations in Microsoft Entra ID
- Updates existing app registrations when provided with a client ID
- For new development registrations, initializes user-secrets and stores the generated client credential there
- Does not automatically create password credentials when using an existing registration
- Uses the underlying `dotnet msidentity` tool for Azure AD operations

When creating a new registration for a specific workforce tenant, the identity
tool defaults to single-tenant accounts (`AzureADMyOrg`) unless an audience is
explicitly supplied through its application parameters. Reusing an existing
registration does not change its audience. This default requires a version of
`dotnet msidentity` containing the single-tenant default fix; updating the
scaffolder alone does not update an already installed identity tool.

### 2. **Code Generation**
- Generates authentication-related code files from templates
- Adds appropriate authentication middleware configuration
- Creates or updates configuration files (appsettings.json)
- Stores secrets securely in user secrets

### 3. **Azure CLI Integration**
- Uses Azure CLI credentials for authentication
- Leverages your existing Azure login
- Retrieves tenant and application information dynamically

### 4. **Package Management**
- Automatically adds required NuGet packages for authentication
- Handles both standard and Blazor WebAssembly-specific packages
- Ensures correct package versions for your target framework

### 5. **Interactive Experience**
- Choose to create a new Azure AD application or select an existing one
- Validates inputs and provides helpful error messages
- Guides you through the authentication setup process

### 6. **Authorization Code Flow**
- Configures each existing `AddMicrosoftIdentityWebApp` registration on its actual service collection, immediately after its full registration chain in the same execution scope, including branches and helper functions. This applies to default, literal, constant, and safely reusable local `openIdConnectScheme` values. Unsafe receivers, side-effecting scheme expressions, and execution positions that cannot preserve this scope produce an actionable error. Only newly generated registrations use the global default configuration fallback. Configuration deduplication compares executable syntax, preserving whitespace within scheme names and ignoring strings and comments. Authorization code flow leaves PKCE enabled through the ASP.NET Core defaults; unrelated OpenID Connect handlers are unchanged
- Disables implicit ID-token and access-token issuance on the selected app registration
- Uses named `PostConfigure<OpenIdConnectOptions>` configuration so existing authentication calls, formatting, and downstream-API registration chains are preserved on reruns. Registration detection uses C# invocation syntax, so comments, strings, and similarly named methods do not suppress registration.
- Requires a confidential client credential for code redemption; see [Development credentials and production deployment](#development-credentials-and-production-deployment)
- Applies to .NET 10 and .NET 11 Blazor Web Apps, including static SSR, Interactive Server, Interactive WebAssembly, and Interactive Auto

---

## Prerequisites

### Required Tools
- **.NET SDK**: Version **10.0 or later** (the Entra ID scaffolder is only available in .NET 10+)
  - Download from: https://dotnet.microsoft.com/download
- **dotnet scaffold tool**: Included with .NET 10+ SDK
- **Azure CLI**: Required for authentication and Azure operations
  - Install from: https://docs.microsoft.com/cli/azure/install-azure-cli
  - Must be logged in: `az login`

### Optional Tools
- **dotnet msidentity tool**: Used internally by the scaffolder
  - **Auto-installed**: The scaffolder will install this automatically if not present
  - Manual install: `dotnet tool install Microsoft.dotnet-msidentity -g`
  - No action needed unless you want to use it independently

### Azure Requirements
- **Entra ID Tenant**: Access to a Microsoft Entra ID (Azure AD) tenant
- **Permissions**: Ability to register applications in the tenant when creating a new registration, or update permission on the selected existing registration
- **Azure Subscription**: An active Azure subscription

### Project Requirements
- An **existing** ASP.NET Core project (.csproj file)
- Currently optimized for server-hosted **Blazor Web Apps** (Server, WebAssembly, and Auto)
- For apps with a WebAssembly client, select the **server project**, not the `.Client` project
- Standalone Blazor WebAssembly apps require separate MSAL configuration and are not supported by this scaffolder
- Project must be targeting **.NET 10.0 or later**

### Before You Begin
1. Verify you have .NET 10 or later:
   ```bash
   dotnet --version
   # Should show 10.0.0 or higher
   ```

2. Ensure Azure CLI is installed and logged in:
   ```bash
   az login
   az account show
   ```

3. Have your tenant ID ready (find it in Azure Portal > Microsoft Entra ID > Overview)

**Note**: The `dotnet msidentity` tool will be automatically installed by the scaffolder if needed. You don't need to install it manually unless you plan to use it independently.

---

## Getting Started

### Development credentials and production deployment

New app registrations created by the scaffolder are for local development and testing.
Use a recognizable development-oriented display name for the registration. The
generated client secret is saved only in the project's user-secrets store using:

- `AzureAd:ClientCredentials:0:SourceType` = `ClientSecret`
- `AzureAd:ClientCredentials:0:ClientSecret` = the generated development secret

The scaffolder initializes `UserSecretsId` before creating the credential. It does
not write the secret to appsettings files, source files, or command output.
User-secrets are a development convenience, not an encrypted production secret store.

With `--use-existing-application true`, no password credential is created or rotated.
Existing locally configured credentials are left unchanged. Configure a supported
`AzureAd:ClientCredentials` source before running a server application that requires
a confidential client credential. Reusing a registration does not require permission
to create new app registrations.

When reusing a registration, the scaffolder preserves its existing Web redirect
URIs before updating authorization and appsettings files. Azure CLI warnings on a
successful read are logged without stopping scaffolding; failed commands or invalid
redirect URI data still stop the operation before settings are written.

Use a separate app registration for production and configure managed identity,
federated identity credentials, or a certificate through deployment tooling. Do not
use the generated development client secret in production or scaffold a production
registration merely to add local redirect URIs.

### Basic Workflow

The typical process for adding Entra ID authentication to an existing project:

1. **Have an existing ASP.NET Core project** targeting .NET 10+ (created without authentication)
2. **Run the Entra ID scaffolder** to add authentication
3. **Follow the interactive prompts** (if not using command-line options)
4. **Test the authentication** in your application

#### Example 1: Command-Line Mode (All Options Specified)

```bash
# Navigate to your project directory
cd MyBlazorApp

# Run the scaffolder with all options
dotnet scaffold aspnet entra-id \
  --username john@contoso.com \
  --project ./MyBlazorApp.csproj \
  --tenantId "your-tenant-id" \
  --use-existing-application false
```

This will:
- Automatically install `dotnet msidentity` if not present
- Register a new app in your Entra ID tenant
- Generate authentication code files
- Update appsettings.json with tenant and client information
- Add required NuGet packages
- Store the client secret securely in user secrets
- Apply necessary code changes for authentication

#### Example 2: Interactive Mode

You can also run the scaffolder with minimal options and answer interactive prompts:

```bash
cd MyBlazorApp
dotnet scaffold aspnet entra-id
```

**Interactive Prompt Flow:**

```
? User name for the identity user:
> john@contoso.com

? .NET project to be used for scaffolding (.csproj file):
> ./MyBlazorApp.csproj

? Tenant Id for the identity user:
> 12345678-1234-1234-1234-123456789abc

? Use Existing Application? (No = Create New):
> No
  Yes

✓ Installing dotnet msidentity tool...
✓ Registering application in Azure AD...
✓ Creating client secret...
✓ Updating project files...
✓ Adding NuGet packages...
✓ Generating authentication code...

Successfully added Microsoft Entra ID authentication!

Client ID: 87654321-4321-4321-4321-210987654321
Secret stored in user secrets.

Next steps:
1. Run: dotnet run
2. Navigate to a protected page
3. Sign in with your Entra ID credentials
```

#### Example 3: Interactive Mode - Selecting Existing App

```bash
cd MyBlazorApp
dotnet scaffold aspnet entra-id
```

```
? User name for the identity user:
> admin@contoso.com

? .NET project to be used for scaffolding (.csproj file):
> ./MyBlazorApp.csproj

? Tenant Id for the identity user:
> contoso.onmicrosoft.com

? Use Existing Application? (No = Create New):
  No
> Yes

? Select Existing Application (Application ID):
> 11111111-2222-3333-4444-555555555555

✓ Verifying application registration...
✓ Reusing existing credential configuration (no new password credential)...
✓ Updating project files...
✓ Adding NuGet packages...
✓ Generating authentication code...

Successfully configured Microsoft Entra ID authentication!

Using existing app: MyExistingApp
Client ID: 11111111-2222-3333-4444-555555555555
```

---

## Command Usage

### Basic Command Structure

```bash
dotnet scaffold aspnet entra-id [options]
```

### Getting Help

To see all available options:

```bash
dotnet scaffold aspnet entra-id --help
```

Output:
```
Description:
  Add Entra auth

  Examples:
    Add Microsoft Entra ID authentication using an existing Azure application:
      dotnet scaffold aspnet entra-id --project C:/MyWebApp/MyWebApp.csproj --tenant-id your-tenant-id --use-existing-application true --application-id your-app-id
    Add Microsoft Entra ID authentication by creating a new Azure application:
      dotnet scaffold aspnet entra-id --project C:/MyWebApp/MyWebApp.csproj --tenant-id your-tenant-id --use-existing-application false

Usage:
  dotnet-scaffold aspnet entra-id [options]

Options:
  --username <username> (REQUIRED)               User name for the identity user
  --project <project> (REQUIRED)                 .NET project to be used for scaffolding (.csproj file)
  --tenantId <tenantId> (REQUIRED)              Tenant Id for the identity user
  --use-existing-application <true|false> (REQUIRED)  Set to true to select an existing Azure application object, or false to create a new one
  --applicationId <applicationId>                Select existing application (required when --use-existing-application is true)
  -?, -h, --help                                 Show help and usage information
```

### Required Options

The following options must be provided:

1. **--username**: Your Azure account email
2. **--project**: Path to your .csproj file
3. **--tenantId**: Your Entra ID tenant ID
4. **--use-existing-application**: Set to `true` to use existing app, or `false` to create new

### Optional Options

- **--applicationId**: Client ID of existing app (required when `--use-existing-application true`)

---

## Common Scenarios

### Scenario 1: Add Auth to a New Blazor Server Project

You created a Blazor Server app without authentication and now want to add it.

```bash
# Create project without auth
dotnet new blazorserver -n MyBlazorApp
cd MyBlazorApp

# Add Entra ID authentication
dotnet scaffold aspnet entra-id \
  --username john@contoso.com \
  --project ./MyBlazorApp.csproj \
  --tenantId "12345678-1234-1234-1234-123456789abc" \
  --use-existing-application false

# Run the app
dotnet run
```

### Scenario 2: Add Auth to an Existing Blazor Web App with WebAssembly Interactivity

Retrofit authentication into an existing server-hosted Blazor Web App. Select the server project; its referenced WebAssembly client is detected automatically.

```bash
cd MyBlazorWasmApp

dotnet scaffold aspnet entra-id \
  --username jane@contoso.com \
  --project ./MyBlazorWasmApp.csproj \
  --tenantId "contoso.onmicrosoft.com" \
  --use-existing-application false
```

### Scenario 3: Use an Existing App Registration

You already have an app registration in Azure and want to use it.

```bash
dotnet scaffold aspnet entra-id \
  --username admin@fabrikam.com \
  --project ./MyProject/MyProject.csproj \
  --tenantId "87654321-4321-4321-4321-210987654321" \
  --use-existing-application true \
  --applicationId "11111111-2222-3333-4444-555555555555"
```

### Scenario 4: Multiple Projects in Same Solution

Add authentication to multiple related projects using the same tenant.

```bash
# Project 1
dotnet scaffold aspnet entra-id \
  --username dev@company.com \
  --project ./WebApp/WebApp.csproj \
  --tenantId "your-tenant-id" \
  --use-existing-application false

# Project 2 - create separate app registration
dotnet scaffold aspnet entra-id \
  --username dev@company.com \
  --project ./AdminApp/AdminApp.csproj \
  --tenantId "your-tenant-id" \
  --use-existing-application false
```

### Scenario 5: Development → Production Workflow

Scaffold locally with a development registration. Configure a separate production
registration through deployment tooling; do not run the scaffolder against it.

```bash
# Development - create new app
dotnet scaffold aspnet entra-id \
  --username dev@contoso.com \
  --project ./MyApp.csproj \
  --tenantId "dev-tenant-id" \
  --use-existing-application false

# Production - supply AzureAd settings and managed identity/FIC or certificate
# credentials through deployment tooling, not the source-code scaffolder.
```

---

## Options Reference

### --username (REQUIRED)

The Azure AD username/email address to use for authentication.

**Format**: email@domain.com

**Example**:
```bash
--username john.doe@contoso.com
```

**Notes**:
- Must be logged in via Azure CLI with this account
- Used for registering/updating app registrations
- Helps disambiguate when multiple Azure accounts are available

---

### --project (REQUIRED)

Path to the .NET project file (.csproj) where authentication will be added.

**Format**: Absolute or relative path to .csproj file

**Examples**:
```bash
--project ./MyBlazorApp.csproj
--project C:/Projects/MyWebApp/MyWebApp.csproj
--project ../src/WebApp/WebApp.csproj
```

**Notes**:
- Project must exist and be a valid ASP.NET Core project
- Currently optimized for Blazor applications
- Project will be modified to include authentication

---

### --tenantId (REQUIRED)

The Microsoft Entra ID (Azure AD) tenant ID where the app will be registered.

**Format**: GUID (e.g., 12345678-1234-1234-1234-123456789abc) or domain name

**Examples**:
```bash
--tenantId 12345678-1234-1234-1234-123456789abc
--tenantId contoso.onmicrosoft.com
```

**How to find your tenant ID**:
1. Azure Portal > Microsoft Entra ID > Overview > Tenant ID
2. Or run: `az account show --query tenantId -o tsv`

**Notes**:
- You must have permissions to register apps in this tenant
- The tenant must be accessible with your Azure CLI login

---

### --use-existing-application (REQUIRED)

Specifies whether to use an existing Azure AD app registration or create a new one.

**Values**:
- `true` - Select an existing Azure application object
- `false` - Create a new Azure application object

**Examples**:
```bash
# Create a new app
--use-existing-application false

# Use existing app
--use-existing-application true
```

**Notes**:
- If using existing (`true`), you must also provide --applicationId
- Creating new (`false`) is recommended for new projects

---

### --applicationId (OPTIONAL)

The client ID of an existing Azure AD app registration to use.

**Format**: GUID (e.g., 87654321-4321-4321-4321-098765432109)

**Example**:
```bash
--applicationId 87654321-4321-4321-4321-098765432109
```

**When to use**:
- Required when `--use-existing-application true`
- When you want to configure the project to use a pre-existing app registration
- When sharing an app registration across multiple projects

**How to find application ID**:
1. Azure Portal > Microsoft Entra ID > App registrations > [Your App] > Application (client) ID
2. Or run: `az ad app list --display-name "YourAppName" --query [0].appId -o tsv`

**Notes**:
- The app must exist in the specified tenant
- You must have permissions to update the app registration

---

## Common Scenarios

### Scenario 1: Add Auth to a New Blazor Server Project (Interactive Mode)

You created a Blazor Server app without authentication and now want to add it interactively.

```bash
# Create project without auth (targeting .NET 10+)
dotnet new blazorserver -n MyBlazorApp -f net10.0
cd MyBlazorApp

# Run scaffolder interactively - it will prompt for all required info
dotnet scaffold aspnet entra-id

# Follow the prompts:
# - Enter your email
# - Confirm project path
# - Enter tenant ID
# - Select "No" for "Use Existing Application?" to create a new app

# Run the app
dotnet run
```

### Scenario 2: Add Auth with Command-Line Options (Non-Interactive)

Retrofit authentication into an existing Blazor Server project using command-line options.

```bash
cd MyBlazorApp

# All options specified - no prompts
dotnet scaffold aspnet entra-id \
  --username john@contoso.com \
  --project ./MyBlazorApp.csproj \
  --tenantId "12345678-1234-1234-1234-123456789abc" \
  --use-existing-application false
```

### Scenario 3: Add Auth to a Blazor Web App with WebAssembly Interactivity (Interactive)

Retrofit authentication into a server-hosted Blazor Web App. In interactive mode, select the server project, not the `.Client` project.

```bash
cd MyBlazorWasmApp

# Interactive mode - scaffolder will prompt for details
dotnet scaffold aspnet entra-id

# Or with all options (non-interactive):
dotnet scaffold aspnet entra-id \
  --username jane@contoso.com \
  --project ./MyBlazorWasmApp.csproj \
  --tenantId "contoso.onmicrosoft.com" \
  --use-existing-application false
```

### Scenario 4: Use an Existing App Registration (Interactive)

You already have an app registration in Azure and want to use it.

```bash
cd MyProject
dotnet scaffold aspnet entra-id

# Interactive prompts will guide you:
# ? User name: admin@fabrikam.com
# ? Project: ./MyProject.csproj
# ? Tenant ID: 87654321-4321-4321-4321-210987654321
# ? Use Existing Application?: Yes
# ? Application ID: 11111111-2222-3333-4444-555555555555
```

Or non-interactively:

```bash
dotnet scaffold aspnet entra-id \
  --username admin@fabrikam.com \
  --project ./MyProject/MyProject.csproj \
  --tenantId "87654321-4321-4321-4321-210987654321" \
  --use-existing-application true \
  --applicationId "11111111-2222-3333-4444-555555555555"
```

### Scenario 5: Multiple Projects in Same Solution

Add authentication to multiple related projects using the same tenant.

```bash
# Project 1 - interactive mode
cd WebApp
dotnet scaffold aspnet entra-id
# Answer prompts for tenant, etc.

# Project 2 - command-line mode with same tenant
cd ../AdminApp
dotnet scaffold aspnet entra-id \
  --username dev@company.com \
  --project ./AdminApp.csproj \
  --tenantId "your-tenant-id" \
  --use-existing-application false
```

### Scenario 6: Development → Production Workflow

Scaffold locally with a development registration. Configure a separate production
registration through deployment tooling; do not run the scaffolder against it.

```bash
# Development - create new app
dotnet scaffold aspnet entra-id \
  --username dev@contoso.com \
  --project ./MyApp.csproj \
  --tenantId "dev-tenant-id" \
  --use-existing-application false

# Production - supply AzureAd settings and managed identity/FIC or certificate
# credentials through deployment tooling, not the source-code scaffolder.
```

---

## What the Scaffolder Does

When you run the Entra ID scaffolder, it performs a series of automated steps to integrate Microsoft Entra ID authentication into your project.

### Step-by-Step Process

1. **Tool Check & Auto-Install**: Checks if `dotnet msidentity` is installed; automatically installs it if not present
2. **Validation**: Validates all required parameters and project file
3. **Azure CLI Authentication**: Verifies Azure CLI login status
4. **App Registration**: Calls `dotnet msidentity` to register/update the Azure AD app
5. **Development Client Credential**: For a new registration, initializes user-secrets and stores the generated credential using `AzureAd:ClientCredentials`. Existing registrations do not receive new password credentials.
6. **Project Analysis**: Detects project type (Blazor Server/WASM, target framework)
7. **Configuration**: Updates appsettings.json and user secrets
8. **Packages**: Adds required NuGet packages (Microsoft.Identity.Web, etc.)
9. **Code Generation**: Generates authentication components from templates
10. **Code Modifications**: Updates Program.cs, App.razor, and other files
11. **Build Validation**: Builds project to ensure no errors

### Files Created/Modified

**Created:** Authentication components, state providers, login/logout pages  
**Modified:** appsettings.json, secrets.json, Program.cs, App.razor, .csproj

---

## Supported Project Types

The Entra ID Scaffolder is currently optimized for:

### Blazor Applications (Primary Support)
- **Blazor Server**: Server-side Blazor applications
- **Blazor Web Apps with WebAssembly or Auto interactivity**: Select the server project that references the WebAssembly client.
  - The server configures Entra authentication and serializes authentication state.
  - The client deserializes that state; it does not use standalone MSAL authentication.
  - The router uses `AuthorizeRouteView`, with `RedirectToLogin` generated in the project that owns the router.
    The .NET 10/11 router recipes accept spaces, tabs, and line breaks between the existing `RouteView` attributes.
    They opt into `MatchWhitespaceVariations`; other text replacements retain literal whitespace matching.
  - `LoginOrLogout.razor` is generated beside each existing server or client `NavMenu.razor`. If neither navigation component exists, scaffolding reports an error with the expected paths.

**Not supported:** Standalone Blazor WebAssembly apps and directly selected WebAssembly client projects.
They are rejected before Azure app registration or client-secret creation. For a hosted Blazor Web App,
select its server project instead. Standalone apps need separate MSAL authentication configuration;
`AddAuthenticationStateDeserialization()` alone cannot authenticate them because there is no Blazor server host serializing the state.

### Framework Support
- **.NET 10.0+**: **Required** (.NET 10 or higher)
- The Entra ID scaffolder is **only available in .NET 10 and later versions**
- Projects must be targeting .NET 10.0 or higher

### Authentication Type
- **Microsoft Entra ID** (formerly Azure AD): Single tenant authentication
- **Azure AD B2C**: Not currently supported by this scaffolder (use `dotnet msidentity` directly)

### Note
While the scaffolder is optimized for Blazor projects, it uses the underlying `dotnet msidentity` tool which supports broader project types. For non-Blazor projects (MVC, Razor Pages, Web API), consider using `dotnet msidentity` directly when creating new projects.

### Upgrading to .NET 10

If your project is targeting an earlier version of .NET:

```bash
# Check current version
dotnet --version

# Download .NET 10 SDK
# Visit: https://dotnet.microsoft.com/download/dotnet/10.0

# After installation, update your project file
# Change <TargetFramework>net8.0</TargetFramework>
# To:     <TargetFramework>net10.0</TargetFramework>
```

---

## Troubleshooting

### Common Issues

#### Issue: "entra-id scaffolder not found" or "Unknown command: entra-id"

**Solution:**
The Entra ID scaffolder is only available in .NET 10 and later:

```bash
# Check your .NET version
dotnet --version

# If less than 10.0.0, download and install .NET 10 SDK
# Visit: https://dotnet.microsoft.com/download/dotnet/10.0

# After installation, verify
dotnet --version
# Should show: 10.0.0 or higher

# Check available scaffolders
dotnet scaffold aspnet --help
```

**Note**: If you're using .NET 8 or earlier, this scaffolder won't be available. You'll need to either:
- Upgrade your project and SDK to .NET 10+, or
- Use `dotnet msidentity` directly (which supports earlier .NET versions)

---

#### Issue: "User is not authenticated" or "Azure CLI not found"

**Solution:**
Ensure Azure CLI is installed and you're logged in:
```bash
# Install Azure CLI first if not installed
# https://docs.microsoft.com/cli/azure/install-azure-cli

# Login to Azure
az login

# Verify login and see your account
az account show

# If you have multiple subscriptions, set the correct one
az account set --subscription "your-subscription-id"
```

#### Issue: "dotnet msidentity tool not found"

**Solution:**
The scaffolder should automatically install the `dotnet msidentity` tool if it's not present. However, if you encounter this error:

```bash
# The scaffolder will try to install it automatically, but if it fails:
# Install the tool manually
dotnet tool install Microsoft.dotnet-msidentity -g

# Verify installation
dotnet msidentity --version

# If already installed but not found, update it
dotnet tool update Microsoft.dotnet-msidentity -g
```

**Note**: In most cases, you don't need to manually install this tool. The scaffolder handles it automatically.

#### Issue: "Insufficient permissions to register application"

**Solution:**
- Verify you have "Application Developer" role or higher in Entra ID
- Contact your tenant administrator to grant required permissions
- Try using a different username with appropriate permissions

Check your permissions:
```bash
az ad sp list --display-name "your-username" --query "[].{DisplayName:displayName, Id:id}" -o table
```

#### Issue: "Invalid tenant  ID"

**Solution:**
Find your correct tenant ID:
```bash
# List all available tenants
az account list --query "[].{Name:name, TenantId:tenantId}" -o table

# Show current tenant
az account show --query tenantId -o tsv
```

Use the correct tenant ID from the output in your command.

#### Issue: "Project file not found"

**Solution:**
- Ensure the path to .csproj is correct
- Use absolute or relative paths carefully
- Check current directory: `pwd` (bash/PowerShell) or `cd` (cmd)

```bash
# If in project directory
--project ./MyProject.csproj

# If in parent directory
--project ./MyFolder/MyProject/MyProject.csproj

# Using absolute path
--project C:/Projects/MyApp/MyApp.csproj
```

#### Issue: "Application ID required when selecting existing app"

**Solution:**
When using `--use-existing-application true`, you must provide the `--applicationId`:

```bash
dotnet scaffold aspnet entra-id \
  --username your@email.com \
  --project ./MyApp.csproj \
  --tenantId "your-tenant-id" \
  --use-existing-application true \
  --applicationId "your-existing-app-id"
```

Find your app ID:
```bash
# List apps in your tenant
az ad app list --display-name "YourAppName" --query "[].{DisplayName:displayName, AppId:appId}" -o table
```

#### Issue: "Failed to add client secret"

**Solution:**
- Ensure the app registration exists
- Verify you have permission to manage the app
- Check that you're using the correct tenant ID and client ID
- Try running the msidentity command manually:
  ```bash
  dotnet msidentity --create-client-secret --client-id your-client-id --tenant-id your-tenant-id --username your@email.com
  ```

#### Issue: "Build errors after scaffolding"

**Solution:**
1. Restore packages:
   ```bash
   dotnet restore
   ```

2. Clean and rebuild:
   ```bash
   dotnet clean
   dotnet build
   ```

3. Check for package version conflicts in .csproj

4. Ensure target framework is .NET 6.0 or later

#### Issue: "User secrets not working"

**Solution:**
Initialize user secrets if not already done:
```bash
dotnet user-secrets init --project ./MyApp.csproj

# List current secrets
dotnet user-secrets list --project ./MyApp.csproj

# Manually set secret if needed
dotnet user-secrets set "AzureAd:ClientCredentials:0:SourceType" "ClientSecret" --project ./MyApp.csproj
dotnet user-secrets set "AzureAd:ClientCredentials:0:ClientSecret" "your-development-secret" --project ./MyApp.csproj
```

### Debug Tips

1. **Run in verbose mode**: While the scaffolder doesn't have a verbose flag, you can check the underlying msidentity commands:
   ```bash
   dotnet msidentity --list-aad-apps --tenant-id your-tenant-id --username your@email.com
   ```

2. **Verify Azure login**:
   ```bash
   az account show
   az ad app list --query "[].{DisplayName:displayName, AppId:appId}" -o table
   ```

3. **Check generated files**: After scaffolding, verify:
   - appsettings.json has AzureAd section
   - secrets.json (via `dotnet user-secrets list`)
   - New authentication files were created

4. **Test authentication**: Run the app and try to access a protected page

---

## Best Practices

### Security

1. **Never Commit Secrets**
   - User secrets are stored outside your project directory
   - Add *.json to .gitignore if not already there
   - Never commit appsettings.json with actual secret values
   - Use Azure Key Vault or environment variables in production

2. **Rotate Secrets Regularly**
   - Generate new client secrets periodically
   - Use Azure AD credential rotation features
   - Update secrets in all environments

3. **Use Separate App Registrations**
   - Development: Create separate app for local dev
   - Staging: Separate app for staging environment
   - Production: Dedicated production app registration
   - This limits blast radius if credentials are compromised

4. **Least Privilege**
   - Only grant necessary API permissions
   - Use role-based access control (RBAC)
   - Regularly audit app permissions in Azure Portal

### Development Workflow

1. **Start Clean**
   - Create projects without auth initially
   - Add authentication as a separate step using the scaffolder
   - Commit before scaffolding to easily see changes

2. **Version Control**
   ```bash
   # Before scaffolding
   git add .
   git commit -m "Before adding Entra ID auth"
   
   # Run scaffolder
   dotnet scaffold aspnet entra-id ...
   
   # Review changes
   git diff
   
   # Commit auth changes
   git add .
   git commit -m "Add Entra ID authentication"
   ```

3. **Test Locally First**
   - Use development app registrations for local testing
   - Test login/logout flows
   - Verify authentication works before deploying

4. **Document Your Setup**
   - Keep track of tenant IDs by environment
   - Document app registration names and IDs
   - Maintain a README with setup instructions

### Multi-Developer Teams

1. **Individual Dev App Registrations**
   - Each developer should create their own app registration
   - Use naming convention: `MyApp-Dev-<DeveloperName>`
   - Share tenant, but not app registrations or secrets

2. **Shared Development Tenant**
   - Use a dedicated development tenant if possible
   - Or create a shared "Dev" resource group
   - Document tenant access requirements

3. **Configuration Management**
   ```json
   // appsettings.json - shared, committed
   {
     "AzureAd": {
       "Instance": "https://login.microsoftonline.com/",
       "Domain": "contoso.onmicrosoft.com"
     }
   }
   
   // secrets.json - local, not committed
   {
     "AzureAd": {
       "ClientCredentials": [
         {
           "SourceType": "ClientSecret",
           "ClientSecret": "your-dev-secret"
         }
       ]
     }
   }
   ```

4. **CI/CD Considerations**
   - Don't run the scaffolder in CI/CD pipelines
   - Scaffold locally and commit the generated code
   - Use pipeline secrets for production credentials
   - Consider Azure Managed Identities for Azure-hosted apps

### Project Organization

1. **Keep Authentication Code Separate**
   - The scaffolder generates auth files in appropriate folders
   - Don't mix authentication logic with business logic
   - Use the generated authentication state providers

2. **Environment-Specific Configuration**
   - appsettings.Development.json: Dev overrides
   - appsettings.Production.json: Production settings
   - User secrets: Local development credentials only
   - Environment variables: For non-local environments

3. **Blazor-Specific**
   - Use `<AuthorizeView>` components for conditional UI
   - Apply `[Authorize]` attributes to pages that require auth
   - Test both authenticated and anonymous user experiences

### Maintenance

1. **Update Tools Regularly**
   ```bash
   # Update .NET SDK
   # https://dotnet.microsoft.com/download
   
   # Update dotnet msidentity tool
   dotnet tool update Microsoft.dotnet-msidentity -g
   
   # Update NuGet packages
   dotnet list package --outdated
   dotnet add package Microsoft.Identity.Web
   ```

2. **Monitor App Registrations**
   - Review app registrations in Azure Portal periodically
   - Remove unused or test app registrations
   - Update secrets before they expire (default: 2 years)

3. **Stay Current**
   - Follow Microsoft Identity platform updates
   - Review .NET authentication security advisories
   - Test auth flows after major framework updates

---

## External Integration Tests

The interactive Entra ID E2E tests are opt-in because they invoke Azure-backed
scaffolding with an existing app registration. Normal CI runs skip them unless
`DOTNET_SCAFFOLD_RUN_ENTRA_E2E=1` and all of these environment variables are set:

- `DOTNET_SCAFFOLD_ENTRA_USERNAME`
- `DOTNET_SCAFFOLD_ENTRA_TENANT_ID`
- `DOTNET_SCAFFOLD_ENTRA_APPLICATION_ID`

Use a dedicated test app registration and an authenticated Azure CLI session.
These tests can update the registration and create client secrets.

The Server test generates a Blazor app with `--interactivity Server --all-interactive`.
It verifies that scaffolding replaces `RouteView` with `AuthorizeRouteView` in
`Components/Routes.razor`, references the generated `Components/RedirectToLogin.razor`,
and builds the project before and after scaffolding. WebAssembly and Auto tests
check the corresponding hosted-client router and authentication-state registrations.

---

## Additional Resources

### Documentation
- **Microsoft Entra ID**: https://learn.microsoft.com/entra/identity/
- **Microsoft Identity Platform**: https://learn.microsoft.com/azure/active-directory/develop/
- **ASP.NET Core Authentication**: https://learn.microsoft.com/aspnet/core/security/authentication/
- **Blazor Authentication**: https://learn.microsoft.com/aspnet/core/blazor/security/
- **Azure CLI**: https://learn.microsoft.com/cli/azure/

### Tools
- **dotnet msidentity**: The underlying tool used by the scaffolder
  - NuGet: https://www.nuget.org/packages/Microsoft.dotnet-msidentity
  - Source: Part of this repository
- **Azure CLI**: https://learn.microsoft.com/cli/azure/install-azure-cli
- **Microsoft Graph Explorer**: https://developer.microsoft.com/graph/graph-explorer

### Related Projects
- **Microsoft.Identity.Web**: NuGet package for ASP.NET Core authentication
- **MSAL.NET**: Microsoft Authentication Library for .NET
- **Blazor Authentication Samples**: https://github.com/dotnet/blazor-samples

---

## Summary

The **Microsoft Entra ID Scaffolder** (`dotnet scaffold aspnet entra-id`) is a powerful tool for adding Microsoft Entra ID authentication to existing ASP.NET Core applications, particularly Blazor projects.

### Key Takeaways

✅ **For Existing Projects**: Adds auth to projects created without it  
✅ **Automated Setup**: Handles app registration, secrets, code generation, and configuration  
✅ **Azure CLI Based**: Uses your existing Azure login  
✅ **Auto-Installs Dependencies**: Automatically installs `dotnet msidentity` tool if needed  
✅ **.NET 10+ Only**: Requires .NET 10.0 or later  
✅ **Interactive or Command-Line**: Run with prompts or specify all options  
✅ **Blazor Optimized**: Best experience with Blazor Server and Blazor WebAssembly  
✅ **Production Ready**: Generates secure, best-practice authentication code  

### Quick Start Reminder

```bash
# 1. Prerequisites
az login
# Note: dotnet msidentity will be auto-installed by the scaffolder if needed

# 2. Add authentication to your Blazor project (.NET 10+ required)
dotnet scaffold aspnet entra-id \
  --username your@email.com \
  --project ./YourApp.csproj \
  --tenantId "your-tenant-id" \
  --use-existing-application false

# Or run interactively:
dotnet scaffold aspnet entra-id

# 3. Run and test
dotnet run
```

### When to Use This Tool

**Use `dotnet scaffold aspnet entra-id` when:**
- ✅ Adding auth to an existing Blazor project (.NET 10+)
- ✅ You want automated, guided setup with optional interactive prompts
- ✅ Working with Blazor Server or Blazor WebAssembly
- ✅ Your project targets .NET 10.0 or later

**Use `dotnet msidentity` directly when:**
- ✅ Creating new projects with `dotnet new --auth SingleOrg`
- ✅ Working with MVC, Razor Pages, or Web API projects
- ✅ Need more control over the authentication setup
- ✅ Working with Azure AD B2C
- ✅ Your project targets .NET 8 or earlier (the entra-id scaffolder is not available)

For questions or issues, refer to the troubleshooting section or check the official Microsoft documentation.

---

**Last Updated**: February 2026  
**Scaffolder**: `dotnet scaffold aspnet entra-id`  
**Minimum .NET Version**: .NET 10.0 (scaffolder only available in .NET 10+)  
**Underlying Tool**: `dotnet msidentity` (auto-installed if needed)  
**Supported Frameworks**: .NET 10.0+  
**Primary Project Types**: Blazor Server, Blazor WebAssembly
