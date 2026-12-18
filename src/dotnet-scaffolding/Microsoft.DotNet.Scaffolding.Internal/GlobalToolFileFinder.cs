using System.Reflection;

namespace Microsoft.DotNet.Scaffolding.Internal;

internal static class GlobalToolFileFinder
{
    internal static string? FindCodeModificationConfigFile(string fileName, Assembly executingAssembly, string? targetFrameworkFolder = null)
        => FindCodeModificationConfigFile(fileName, executingAssembly, targetFrameworkFolder ?? "net11.0", null, out _);

    internal static string? FindCodeModificationConfigFile(
        string fileName, Assembly executingAssembly, string targetFrameworkFolder, string? aspireFolder, out string lookupLocation)
    {
        var assemblyDirectory = Path.GetDirectoryName(executingAssembly.Location);
        lookupLocation = $"tool layout above '{assemblyDirectory ?? executingAssembly.Location}'";
        if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(assemblyDirectory))
        {
            return null;
        }

        var toolsFolderPath = FindFolderWithToolsFolder(assemblyDirectory);
        if (string.IsNullOrEmpty(toolsFolderPath))
        {
            return null;
        }

        string[] configFolders = aspireFolder is null
            ?
            [
                Path.Combine(toolsFolderPath, "Aspnet", "CodeModificationConfigs", targetFrameworkFolder),
                Path.Combine(toolsFolderPath, "AspNet", "CodeModificationConfigs", targetFrameworkFolder),
                Path.Combine(toolsFolderPath, "Aspire", targetFrameworkFolder, "CodeModificationConfigs"),
                Path.Combine(toolsFolderPath, "Templates", targetFrameworkFolder, "CodeModificationConfigs")
            ]
            :
            [
                Path.Combine(toolsFolderPath, "Aspire", targetFrameworkFolder, "CodeModificationConfigs", aspireFolder),
                Path.Combine(toolsFolderPath, "Aspire", "CodeModificationConfigs", targetFrameworkFolder, aspireFolder)
            ];
        lookupLocation = string.Join(", ", configFolders);
        foreach (var folder in configFolders)
        {
            var result = SearchForConfigFile(folder, fileName);
            if (result is not null)
            {
                return result;
            }
        }

        return null;
    }

    private static string? SearchForConfigFile(string configFolder, string fileName)
    {
        if (!Directory.Exists(configFolder))
        {
            return null;
        }

        // check for the file as a relative path (e.g., "subfolder/config.json")
        if (fileName.Contains(Path.DirectorySeparatorChar) || fileName.Contains(Path.AltDirectorySeparatorChar))
        {
            var fullPath = Path.Combine(configFolder, fileName);
            return File.Exists(fullPath) ? fullPath : null;
        }

        // Search for the file by name case-insensitively (Linux file systems are case-sensitive)
        return Directory.EnumerateFiles(configFolder, "*", SearchOption.AllDirectories)
            .FirstOrDefault(f => Path.GetFileName(f).Equals(fileName, StringComparison.OrdinalIgnoreCase));
    }

    private static string? FindFolderWithToolsFolder(string startPath)
    {
        DirectoryInfo? directory = new(startPath);
        while (directory != null)
        {
            if (Directory.Exists(Path.Combine(directory.FullName, "tools")))
            {
                return directory.FullName;
            }

            directory = directory.Parent;
        }

        return null;
    }
}
