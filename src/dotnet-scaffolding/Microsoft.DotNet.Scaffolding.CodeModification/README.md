# Microsoft.DotNet.Scaffolding.CodeModification
Microsoft.DotNet.Scaffolding.CodeModification is a library designed to assist .NET developers in modifying and generating code as part of scaffolding operations in a dotnet-scaffold compatible scaffolder.
- CodeModificationStep : an implementation of Microsoft.DotNet.Scaffolding.Core.Steps.ScaffoldStep. To be used as part of the scaffolder builder.

Text replacement already-applied checks (`Block` and `CheckBlock`) ignore HTML comments in `.html`, `.razor`, and `.cshtml` files, and Razor comments in `.razor` and `.cshtml` files. Replacement matches are located in active content and applied at the corresponding offsets in the original text, preserving commented-out alternatives. Non-markup behavior is unchanged.
HTML comment markers inside quoted attributes and script, style, textarea, or title content are treated as literal text. Unclosed comments retain the existing behavior and are not masked.
String literals and C# comments inside Razor `@code`, `@functions`, and `@{ ... }` blocks and explicit `@(...)` expressions do not change the markup scanner's state.

For example : 
```csharp
var builder = Host.CreateScaffoldBuilder();
var newScaffolder = builder.AddScaffolder("scaffolder");
newScaffolder.WithCategory("Custom")
    .WithDescription("Project for scaffolding.")
    .WithOption(projectOption)
    .WithStep<CodeModificationStep>(config =>
    {
        //context includes processed commandline information.
        var context = config.Context;
        //ScaffoldStep for initializing required properties
        var step = config.Step;
        step.Property = PropertyValue;
    });