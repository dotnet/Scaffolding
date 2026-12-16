// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.
using System;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.DotNet.Scaffolding.Core.Scaffolders;
using Microsoft.DotNet.Scaffolding.Core.Steps;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Microsoft.Extensions.Logging;
using Microsoft.DotNet.Tools.Scaffold.AspNet.Helpers;

namespace Microsoft.DotNet.Tools.Scaffold.AspNet.ScaffoldSteps.Settings
{
    /// <summary>
    /// Scaffold step to update Azure AD development configuration in appsettings.Development.json.
    /// </summary>
    internal class UpdateAppSettingsStep : ScaffoldStep
    {
        internal const string DefaultInstance = "https://login.microsoftonline.com/";
        internal const string DefaultCallbackPath = "/signin-oidc";
        internal const string AzureAdSectionName = "AzureAd";

        private static readonly string[] ManagedAzureAdKeys = ["Instance", "TenantId", "Domain", "ClientId", "CallbackPath"];

        /// <summary>
        /// Path to the project file.
        /// </summary>
        public required string ProjectPath { get; set; }
        /// <summary>
        /// Username for Azure AD configuration.
        /// </summary>
        public string? Username { get; set; }
        /// <summary>
        /// Azure AD application client ID.
        /// </summary>
        public string? ClientId { get; set; }
        /// <summary>
        /// Optional Azure AD domain. When omitted, intentional existing values are preserved.
        /// </summary>
        public string? Domain { get; set; }
        /// <summary>
        /// Azure AD instance URL.
        /// </summary>
        public string? Instance { get; set; }
        /// <summary>
        /// Azure AD tenant ID.
        /// </summary>
        public string? TenantId { get; set; }
        /// <summary>
        /// Callback path for authentication.
        /// </summary>
        public string? CallbackPath { get; set; }
        /// <summary>
        /// Indicates whether existing managed AzureAd values should be overwritten.
        /// </summary>
        public bool Overwrite { get; set; }

        private readonly ILogger _logger;
        private readonly IFileSystem _fileSystem;
        private readonly ITelemetryService _telemetryService;

        /// <summary>
        /// Constructor for UpdateAppSettingsStep.
        /// </summary>
        public UpdateAppSettingsStep(
            ILogger<UpdateAppSettingsStep> logger,
            IFileSystem fileSystem,
            ITelemetryService telemetryService)
        {
            _logger = logger;
            _fileSystem = fileSystem;
            _telemetryService = telemetryService;
        }

        /// <inheritdoc />
        public override Task<bool> ExecuteAsync(ScaffolderContext context, CancellationToken cancellationToken = default)
        {
            var succeeded = false;
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                succeeded = UpdateSettings(context);
                return Task.FromResult(succeeded);
            }
            finally
            {
                if (!succeeded)
                {
                    CleanupRegistration(context);
                }
            }
        }

        protected virtual void CleanupRegistration(ScaffolderContext context)
            => EntraRegistrationCleanup.TryCleanup(context, TenantId, Username, _logger);

        private bool UpdateSettings(ScaffolderContext context)
        {
            string? projectDirectory = Path.GetDirectoryName(ProjectPath);
            if (string.IsNullOrEmpty(projectDirectory))
            {
                projectDirectory = Directory.GetCurrentDirectory();
            }

            if (string.IsNullOrEmpty(ProjectPath) || !_fileSystem.DirectoryExists(projectDirectory))
            {
                _logger.LogError($"Invalid project path: {ProjectPath}");
                return false;
            }

            if (string.IsNullOrWhiteSpace(ClientId) || string.IsNullOrWhiteSpace(TenantId))
            {
                _logger.LogError("Both ClientId and TenantId are required to write AzureAd development settings.");
                return false;
            }

            string developmentSettingsPath = Path.Combine(projectDirectory, "appsettings.Development.json");

            try
            {
                JsonObject developmentSettings = ReadDevelopmentSettings(developmentSettingsPath);
                JsonObject generatedAzureAd = CreateAzureAdConfiguration(
                    Username,
                    TenantId,
                    ClientId,
                    Domain,
                    Instance,
                    CallbackPath);
                JsonNode? existingAzureAd = GetAzureAdSection(developmentSettings, out string azureAdSectionName);
                if (existingAzureAd is JsonObject existingAzureAdToValidate)
                {
                    EnsureUnambiguousManagedKeys(existingAzureAdToValidate);
                    PreserveUnspecifiedAzureAdValues(existingAzureAdToValidate, generatedAzureAd);
                }

                if (!Overwrite && existingAzureAd is JsonObject existingAzureAdObject)
                {
                    string? conflictingKey = GetFirstConflictingAzureAdKey(existingAzureAdObject, generatedAzureAd);
                    if (conflictingKey is not null)
                    {
                        LogConflict(conflictingKey);
                        return false;
                    }
                }
                else if (!Overwrite && existingAzureAd is not null)
                {
                    LogConflict("AzureAd");
                    return false;
                }

                context.Properties["CallbackPath"] = generatedAzureAd["CallbackPath"]!.ToString();

                string? legacyDomainProperty = null;
                if (string.IsNullOrWhiteSpace(Domain) &&
                    !string.IsNullOrEmpty(Username) && Username.Contains('@') &&
                    existingAzureAd is JsonObject azureAdWithDomain)
                {
                    string? domainProperty = FindPropertyName(azureAdWithDomain, "Domain", "The AzureAd section");
                    if (domainProperty is not null &&
                        azureAdWithDomain[domainProperty]?.ToString() == $"{Username}.onmicrosoft.com")
                    {
                        legacyDomainProperty = domainProperty;
                    }
                }

                if (existingAzureAd is JsonObject matchingAzureAd &&
                    legacyDomainProperty is null &&
                    HasMatchingManagedAzureAdSettings(matchingAzureAd, generatedAzureAd))
                {
                    _logger.LogInformation("No changes needed for AzureAd configuration in appsettings.Development.json.");
                    LogDevelopmentEnvironmentNotice();
                    return true;
                }

                JsonObject targetAzureAd = existingAzureAd as JsonObject ?? new JsonObject();
                if (legacyDomainProperty is not null)
                {
                    targetAzureAd.Remove(legacyDomainProperty);
                }

                foreach ((string key, JsonNode? value) in generatedAzureAd)
                {
                    // Update an existing key in place (keeping its casing) so the file never gets two keys that
                    // ASP.NET Core configuration would treat as duplicates.
                    string propertyName = FindPropertyName(targetAzureAd, key, "The AzureAd section") ?? key;
                    targetAzureAd[propertyName] = value?.DeepClone();
                }

                if (existingAzureAd is not JsonObject)
                {
                    developmentSettings[azureAdSectionName] = targetAzureAd;
                }

                var options = new JsonSerializerOptions { WriteIndented = true };
                WriteDevelopmentSettings(developmentSettingsPath, developmentSettings.ToJsonString(options));
                _logger.LogInformation($"Updated '{Path.GetFileName(developmentSettingsPath)}' with AzureAd development configuration.");
                LogDevelopmentEnvironmentNotice();
                return true;
            }
            catch (JsonException ex)
            {
                _logger.LogError($"Failed to parse appsettings.Development.json file at {developmentSettingsPath}: {ex.Message}");
            }
            catch (Exception ex)
            {
                _logger.LogError($"Failed to update appsettings.Development.json: {ex.Message}");
            }

            return false;
        }

        private JsonObject ReadDevelopmentSettings(string developmentSettingsPath)
        {
            if (!_fileSystem.FileExists(developmentSettingsPath))
            {
                _logger.LogInformation($"Creating new appsettings.Development.json file at {developmentSettingsPath}");
                return new JsonObject();
            }

            // An existing file is never treated as empty: a null or other non-object root fails here.
            return ParseDevelopmentSettings(_fileSystem.ReadAllText(developmentSettingsPath));
        }

        private void WriteDevelopmentSettings(string developmentSettingsPath, string content)
        {
            // A same-directory rename commits the complete file without truncating the existing settings.
            string temporaryPath = $"{developmentSettingsPath}.{Guid.NewGuid():N}.tmp";
            try
            {
                _fileSystem.WriteAllTextRestricted(temporaryPath, content);
                _fileSystem.ReplaceFilePreservingPermissions(temporaryPath, developmentSettingsPath, overwrite: true);
            }
            finally
            {
                try
                {
                    if (_fileSystem.FileExists(temporaryPath))
                    {
                        _fileSystem.DeleteFile(temporaryPath);
                    }
                }
                catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
                {
                    _logger.LogWarning($"Failed to delete temporary settings file '{temporaryPath}': {ex.Message}");
                }
            }
        }

        private void LogConflict(string key)
        {
            _logger.LogError(
                $"Conflicting AzureAd value for key '{key}' already exists in appsettings.Development.json. " +
                "Re-run with '--overwrite' to replace existing managed settings.");
        }

        private void LogDevelopmentEnvironmentNotice()
        {
            _logger.LogInformation("The generated AzureAd app registration and settings are intended for development environments.");
        }

        /// <summary>
        /// Parses an existing appsettings.Development.json file, accepting the comments and trailing commas that
        /// ASP.NET Core configuration accepts. Property names stay case-sensitive, so sections such as "Logging" and
        /// "logging" that ASP.NET Core treats as distinct keys are preserved. Managed AzureAd settings are matched
        /// case-insensitively by <see cref="GetAzureAdSection"/> and <see cref="EnsureUnambiguousManagedKeys"/>.
        /// </summary>
        /// <exception cref="JsonException">The JSON is malformed, or its root is not an object (including <c>null</c>),
        /// which ASP.NET Core configuration rejects.</exception>
        internal static JsonObject ParseDevelopmentSettings(string json)
        {
            JsonNode? parsedSettings = JsonNode.Parse(
                json,
                nodeOptions: null,
                documentOptions: new JsonDocumentOptions
                {
                    CommentHandling = JsonCommentHandling.Skip,
                    AllowTrailingCommas = true
                });

            if (parsedSettings is not JsonObject developmentSettings)
            {
                throw new JsonException("The root JSON value must be an object.");
            }

            return developmentSettings;
        }

        /// <summary>
        /// Returns the AzureAd section, matched case-insensitively as ASP.NET Core configuration does.
        /// </summary>
        /// <param name="developmentSettings">The parsed development settings.</param>
        /// <param name="sectionName">The existing section name, or "AzureAd" when the section is missing.</param>
        /// <exception cref="JsonException">A flattened managed key is present, more than one section name matches,
        /// or the file has duplicate property names.</exception>
        internal static JsonNode? GetAzureAdSection(JsonObject developmentSettings, out string sectionName)
        {
            foreach (string key in ManagedAzureAdKeys)
            {
                string? flattenedName = FindPropertyName(developmentSettings, $"{AzureAdSectionName}:{key}", "The file");
                if (flattenedName is not null)
                {
                    throw new JsonException(
                        $"The file contains the flattened managed key '{flattenedName}'. " +
                        $"Move this value into a single '{AzureAdSectionName}' object as '{key}' before running the scaffolder.");
                }
            }

            sectionName = FindPropertyName(developmentSettings, AzureAdSectionName, "The file") ?? AzureAdSectionName;
            return developmentSettings[sectionName];
        }

        /// <summary>
        /// Verifies that each managed AzureAd key appears at most once, ignoring case.
        /// </summary>
        /// <exception cref="JsonException">A managed key appears more than once with different casing.</exception>
        internal static void EnsureUnambiguousManagedKeys(JsonObject azureAd)
        {
            foreach (string key in ManagedAzureAdKeys)
            {
                FindPropertyName(azureAd, key, "The AzureAd section");
            }
        }

        /// <summary>
        /// Returns the name of the property that matches <paramref name="name"/> case-insensitively, or null.
        /// </summary>
        /// <exception cref="JsonException">More than one property matches, so the value to use is ambiguous, or the
        /// object has duplicate property names.</exception>
        private static string? FindPropertyName(JsonObject jsonObject, string name, string location)
        {
            string? match = null;
            try
            {
                foreach ((string propertyName, _) in jsonObject)
                {
                    if (!string.Equals(propertyName, name, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (match is not null)
                    {
                        throw new JsonException(
                            $"{location} contains both '{match}' and '{propertyName}', which differ only by letter case. " +
                            "Keep one of them and run the scaffolder again.");
                    }

                    match = propertyName;
                }
            }
            catch (ArgumentException ex)
            {
                throw new JsonException($"{location} contains duplicate property names: {ex.Message}", ex);
            }

            return match;
        }

        internal static JsonObject CreateAzureAdConfiguration(
            string? username,
            string? tenantId,
            string? clientId,
            string? domain = null,
            string? instance = null,
            string? callbackPath = null)
        {
            var configuration = new JsonObject
            {
                ["Instance"] = !string.IsNullOrWhiteSpace(instance) ? instance : DefaultInstance,
                ["TenantId"] = tenantId,
                ["ClientId"] = clientId,
                ["CallbackPath"] = !string.IsNullOrWhiteSpace(callbackPath) ? callbackPath : DefaultCallbackPath
            };

            if (!string.IsNullOrWhiteSpace(domain))
            {
                configuration["Domain"] = domain;
            }

            return configuration;
        }

        private void PreserveUnspecifiedAzureAdValues(JsonObject existingAzureAd, JsonObject generatedAzureAd)
        {
            if (string.IsNullOrEmpty(Instance) &&
                GetManagedValue(existingAzureAd, "Instance") is JsonNode existingInstance &&
                !string.IsNullOrEmpty(existingInstance.ToString()))
            {
                generatedAzureAd["Instance"] = existingInstance.DeepClone();
            }

            if (string.IsNullOrEmpty(CallbackPath) &&
                GetManagedValue(existingAzureAd, "CallbackPath") is JsonNode existingCallbackPath &&
                !string.IsNullOrEmpty(existingCallbackPath.ToString()))
            {
                generatedAzureAd["CallbackPath"] = existingCallbackPath.DeepClone();
            }
        }

        internal static string? GetFirstConflictingAzureAdKey(
            JsonObject existingAzureAd,
            JsonObject generatedAzureAd)
        {
            foreach ((string key, JsonNode? value) in generatedAzureAd)
            {
                JsonNode? existingNode = GetManagedValue(existingAzureAd, key);
                string? existingValue = existingNode?.ToString();
                if (!string.IsNullOrEmpty(existingValue) &&
                    !JsonNode.DeepEquals(existingNode, value))
                {
                    return key;
                }
            }

            return null;
        }

        private static bool HasMatchingManagedAzureAdSettings(
            JsonObject existingAzureAd,
            JsonObject generatedAzureAd)
        {
            foreach ((string key, JsonNode? value) in generatedAzureAd)
            {
                if (!JsonNode.DeepEquals(GetManagedValue(existingAzureAd, key), value))
                {
                    return false;
                }
            }

            return true;
        }

        private static JsonNode? GetManagedValue(JsonObject azureAd, string key)
        {
            string? propertyName = FindPropertyName(azureAd, key, "The AzureAd section");
            return propertyName is null ? null : azureAd[propertyName];
        }
    }
}
