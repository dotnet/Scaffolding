using System.Reflection;

namespace Microsoft.DotNet.Scaffolding.Internal;

internal static class GlobalToolFileFinder
{
    internal static string? FindCodeModificationConfigFile(string fileName, Assembly executingAssembly, string? targetFrameworkFolder = null)
    {
        var assemblyDirectory = Path.GetDirectoryName(executingAssembly?.Location);
        if (string.IsNullOrEmpty(fileName) || string.IsNullOrEmpty(assemblyDirectory))
        {
            return null;
        }

        var toolsFolderPath = FindFolderWithToolsFolder(assemblyDirectory);
        var searchRoots = GetSearchRoots(assemblyDirectory, toolsFolderPath);

        // Use provided target framework folder or default to net11.0
        var tfmFolder = targetFrameworkFolder ?? "net11.0";

        foreach (var searchRoot in searchRoots)
        {
            foreach (var configFolder in GetCandidateConfigFolders(searchRoot, tfmFolder))
            {
                var result = SearchForConfigFile(configFolder, fileName);
                if (result != null)
                {
                    return result;
                }
            }
        }

        return null;
    }

    private static IEnumerable<string> GetSearchRoots(string assemblyDirectory, string? toolsFolderPath)
    {
        var searchRoots = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        void AddRoot(string? root)
        {
            if (!string.IsNullOrWhiteSpace(root) && Directory.Exists(root))
            {
                searchRoots.Add(root);
            }
        }

        AddRoot(assemblyDirectory);
        AddRoot(toolsFolderPath);

        var currentDirectory = new DirectoryInfo(assemblyDirectory);
        while (currentDirectory is not null)
        {
            AddRoot(currentDirectory.FullName);
            currentDirectory = currentDirectory.Parent;
        }

        return searchRoots;
    }

    private static IEnumerable<string> GetCandidateConfigFolders(string searchRoot, string tfmFolder)
    {
        var folderNames = new[]
        {
            "AspNet",
            "Aspnet"
        };

        foreach (var folderName in folderNames)
        {
            yield return Path.Combine(searchRoot, folderName, "CodeModificationConfigs", tfmFolder);
            yield return Path.Combine(searchRoot, folderName, "Templates", tfmFolder, "CodeModificationConfigs");
        }

        yield return Path.Combine(searchRoot, "Aspire", tfmFolder, "CodeModificationConfigs");
        yield return Path.Combine(searchRoot, "Templates", tfmFolder, "CodeModificationConfigs");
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
