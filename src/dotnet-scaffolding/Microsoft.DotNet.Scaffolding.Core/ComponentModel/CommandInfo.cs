// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Microsoft.DotNet.Scaffolding.Core.ComponentModel;

/// <summary>
/// Represents the information about a command that components should initialize and return
/// (serialized as JSON to stdout) when the 'get-commands' operation is invoked.
/// </summary>
internal class CommandInfo
{
    /// <summary>
    /// Gets the unique name of the command.
    /// </summary>
    public required string Name { get; init; }

    /// <summary>
    /// Gets the display name of the command, suitable for UI or help output.
    /// </summary>
    public required string DisplayName { get; init; }

    /// <summary>
    /// Gets the list of categories this command belongs to, for grouping in UI.
    /// </summary>
    public required List<string> DisplayCategories { get; init; }

    /// <summary>
    /// Gets or sets the built-in CLI command group (such as 'aspnet' or 'aspire') used to execute this command.
    /// A <see langword="null"/> value means the command is executed by invoking its external tool.
    /// </summary>
    [JsonConverter(typeof(CommandGroupJsonConverter))]
    public string? CommandGroup { get; set; }

    /// <summary>
    /// Gets or sets the lowest .NET major version of a target project that the command supports.
    /// A <see langword="null"/> value means the command is not restricted by target framework.
    /// </summary>
    [JsonConverter(typeof(LenientInt32JsonConverter))]
    public int? MinimumDotNetVersion { get; set; }

    /// <summary>
    /// The metadata contract version emitted by commands generated through Microsoft.DotNet.Scaffolding.Core.
    /// </summary>
    internal const int CurrentScaffoldMetadataVersion = 1;

    /// <summary>
    /// Gets or sets the metadata contract version the command opts into.
    /// Third-party commands must set this to opt into contract fields such as <see cref="MinimumDotNetVersion"/>.
    /// </summary>
    [JsonConverter(typeof(LenientInt32JsonConverter))]
    public int? ScaffoldMetadataVersion { get; set; }

    /// <summary>
    /// Gets or sets the description of the command.
    /// </summary>
    public string? Description { get; set; }

    /// <summary>
    /// Gets the parameters accepted by this command.
    /// </summary>
    public required Parameter[] Parameters { get; init; }
}

// Third-party tools may emit unrelated values under these names, which must not break their discovery.
internal sealed class LenientInt32JsonConverter : JsonConverter<int?>
{
    public override int? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.Number && reader.TryGetInt32(out int version))
        {
            return version;
        }

        reader.Skip();
        return null;
    }

    public override void Write(Utf8JsonWriter writer, int? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteNumberValue(value.Value);
        }
    }
}

internal sealed class CommandGroupJsonConverter : JsonConverter<string?>
{
    public override string? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
    {
        if (reader.TokenType == JsonTokenType.String)
        {
            return reader.GetString();
        }

        if (reader.TokenType != JsonTokenType.Null)
        {
            reader.Skip();
        }

        return null;
    }

    public override void Write(Utf8JsonWriter writer, string? value, JsonSerializerOptions options)
    {
        if (value is null)
        {
            writer.WriteNullValue();
        }
        else
        {
            writer.WriteStringValue(value);
        }
    }
}
