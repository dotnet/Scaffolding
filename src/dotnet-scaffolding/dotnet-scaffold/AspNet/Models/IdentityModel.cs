// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using Microsoft.DotNet.Tools.Scaffold.AspNet.Common;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.Models;

/// <summary>
/// Represents the model for Identity scaffolding, containing user, context, and output information.
/// </summary>
internal class IdentityModel
{
    /// <summary>
    /// Gets the database context information.
    /// </summary>
    public required DbContextInfo DbContextInfo { get; init; }
    /// <summary>
    /// Gets the project information.
    /// </summary>
    public required ProjectInfo ProjectInfo { get; init; }
    /// <summary>
    /// Gets the namespace for Identity related code.
    /// </summary>
    public required string IdentityNamespace { get; init; }
    /// <summary>
    /// Gets or sets the namespace for Identity layout files.
    /// </summary>
    public string? IdentityLayoutNamespace { get; set; }
    /// <summary>
    /// Gets or sets the name of the user class.
    /// </summary>
    public required string UserClassName { get; internal set; }
    /// <summary>
    /// Gets or sets the namespace of the user class.
    /// </summary>
    public required string UserClassNamespace { get; internal set; }
    /// <summary>
    /// Gets or sets a value indicating whether the user class must be generated because the project does not already define it.
    /// </summary>
    public bool GenerateUserClass { get; set; }
    /// <summary>
    /// Gets a value indicating whether the user class is declared in a named namespace that can be imported.
    /// </summary>
    public bool HasUserClassNamespace => !string.IsNullOrEmpty(UserClassNamespace);
    /// <summary>
    /// Gets a value indicating whether templates that already import Microsoft.AspNetCore.Identity need an additional using for the user class.
    /// </summary>
    public bool ImportUserClassNamespace => HasUserClassNamespace &&
        !string.Equals(UserClassNamespace, Constants.Identity.IdentityUserNamespace, StringComparison.Ordinal);
    /// <summary>
    /// Gets or sets the namespace for the DbContext.
    /// </summary>
    public string? DbContextNamespace { get; set; }
    /// <summary>
    /// Gets or sets the base output path for generated files.
    /// </summary>
    public required string BaseOutputPath { get; set; }
    /// <summary>
    /// Gets or sets a value indicating whether to overwrite existing files.
    /// </summary>
    public bool Overwrite { get; set; }
    /// <summary>
    /// Gets or sets a value indicating whether the target project is a Razor Pages project.
    /// Used to determine the correct layout path in _ViewStart.cshtml.
    /// </summary>
    public bool IsRazorPages { get; set; }
    /// <summary>
    /// Gets or sets whether interactive server components are registered.
    /// </summary>
    public bool UsesInteractiveServer { get; set; }
    /// <summary>
    /// Gets or sets whether interactive WebAssembly components are registered.
    /// </summary>
    public bool UsesInteractiveWebAssembly { get; set; }
    /// <summary>
    /// Gets or sets the Blazor WebAssembly client project path.
    /// </summary>
    public string? BlazorWebAssemblyClientProjectPath { get; set; }
    /// <summary>
    /// Gets or sets the global Blazor render mode.
    /// </summary>
    public string? BlazorRenderMode { get; set; }
}
