// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
using Newtonsoft.Json;
using Newtonsoft.Json.Linq;

namespace Microsoft.DotNet.Scaffolding.Shared.ProjectModel
{
    internal static class ProjectModelHelper
    {
        public static string GetShortTfm(string tfmMoniker)
        {
            string shortTfm = string.Empty;
            if (!string.IsNullOrEmpty(tfmMoniker))
            {
                tfmMoniker = tfmMoniker.Replace(" ", "");
                //NuGet.Frameworks.NuGetFramework.GetShortFolderName() is giving invalid results on .NET tfms. Will use a dictionary for now
                ShortTfmDictionary.TryGetValue(tfmMoniker, out shortTfm);
            }
            return shortTfm;
        }

        public static string GetProjectAssetsFile(IProjectContext projectInformation)
        {
            string projectFolder = Path.GetDirectoryName(projectInformation.ProjectFullPath);
            if (!string.IsNullOrEmpty(projectFolder))
            {
                return Path.Combine(projectFolder, "obj", "project.assets.json");
            }
            return string.Empty;
        }

        internal static string SelectProjectAssetsFile(IProjectContext projectInformation, string extensionsPath, string assetsFile, ILogger logger)
        {
            string selectedPath = assetsFile;
            if (!File.Exists(selectedPath))
            {
                string extensionsAssetsFile = string.IsNullOrEmpty(extensionsPath)
                    ? null
                    : Path.Combine(extensionsPath, "project.assets.json");
                string defaultAssetsFile = GetProjectAssetsFile(projectInformation);
                if (File.Exists(extensionsAssetsFile))
                {
                    selectedPath = extensionsAssetsFile;
                }
                else if (File.Exists(defaultAssetsFile))
                {
                    selectedPath = defaultAssetsFile;
                }
                else
                {
                    logger.LogMessage($"No assets file found for '{projectInformation.ProjectFullPath}'. Keeping '{assetsFile}'.", LogMessageLevel.Trace);
                    return assetsFile;
                }
            }

            logger.LogMessage($"Using assets file '{selectedPath}' for '{projectInformation.ProjectFullPath}'.", LogMessageLevel.Trace);
            return selectedPath;
        }

        internal static (string ExtensionsPath, string AssetsFile) ResolveProjectPaths(string projectPath, string msbuildOutput, ILogger logger)
        {
            string projectDirectory = Path.GetDirectoryName(Path.GetFullPath(projectPath));
            string defaultExtensionsPath = Path.Combine(projectDirectory, "obj");
            JObject properties = null;
            for (int start = msbuildOutput?.IndexOf('{') ?? -1; start >= 0; start = msbuildOutput.IndexOf('{', start + 1))
            {
                try
                {
                    using var reader = new JsonTextReader(new StringReader(msbuildOutput[start..]));
                    if (JObject.Load(reader)["Properties"] is JObject candidate)
                    {
                        properties = candidate;
                        break;
                    }
                }
                catch (JsonException)
                {
                    // This brace may be part of a diagnostic; look for the next candidate.
                }
            }

            if (properties is null && !string.IsNullOrWhiteSpace(msbuildOutput))
            {
                logger.LogMessage($"Could not read MSBuild properties for '{projectPath}'.", LogMessageLevel.Trace);
            }

            // Outer builds of multi-targeted projects leave ProjectAssetsFile empty; keep it next to the resolved extensions path.
            string extensionsPath = ResolveProperty("MSBuildProjectExtensionsPath", defaultExtensionsPath);
            string assetsFile = ResolveProperty("ProjectAssetsFile", Path.Combine(extensionsPath, "project.assets.json"));
            return (extensionsPath, assetsFile);

            string ResolveProperty(string name, string fallback)
            {
                if (properties?[name] is JValue { Value: string path } && !string.IsNullOrWhiteSpace(path))
                {
                    try
                    {
                        return Path.GetFullPath(path, projectDirectory);
                    }
                    catch (Exception ex) when (ex is ArgumentException or PathTooLongException)
                    {
                        logger.LogMessage($"Invalid MSBuild property '{name}' for '{projectPath}': {ex.Message}", LogMessageLevel.Trace);
                    }
                }

                logger.LogMessage($"Could not resolve '{name}' for '{projectPath}'. Using '{fallback}'.", LogMessageLevel.Trace);
                return fallback;
            }
        }

        internal static Dictionary<string, string> ShortTfmDictionary = new Dictionary<string, string>()
        {
            { ".NETCoreApp,Version=v3.1", "netcoreapp3.1" },
            { ".NETCoreApp,Version=v5.0", "net5.0" },
            { ".NETCoreApp,Version=v6.0", "net6.0" },
            { ".NETCoreApp,Version=v2.1", "netcoreapp2.1" },
            { ".NETCoreApp,Version=v7.0", "net7.0" },
            { ".NETCoreApp,Version=v8.0", "net8.0" },
            { ".NETCoreApp,Version=v9.0", "net9.0" },
            { ".NETCoreApp,Version=v10.0", "net10.0" },
            { ".NETCoreApp,Version=v11.0", "net11.0" },
        };

        internal static bool IsTfmPreRelease(string tfm)
        {
            return tfm.Equals("net11.0", StringComparison.OrdinalIgnoreCase);
        }

        internal static string GetManifestResource(Assembly assembly, string shortResourceName)
        {
            string jsonText = string.Empty;
            var resourceNames = assembly.GetManifestResourceNames();
            var resourceName = resourceNames?.FirstOrDefault(x => x.EndsWith(shortResourceName));
            if (assembly != null && !string.IsNullOrEmpty(resourceName))
            {
                using (Stream stream = assembly.GetManifestResourceStream(resourceName))
                using (StreamReader reader = new StreamReader(stream))
                {
                    jsonText = reader.ReadToEnd();
                }
            }

            return jsonText;
        }
    }
}
