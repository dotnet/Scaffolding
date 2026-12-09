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
            var candidateFolders = GetCandidateConfigFolders(searchRoot, tfmFolder).ToList();

            foreach (var configFolder in candidateFolders)
            {
                var result = SearchDirectConfigFile(configFolder, fileName);
                if (result != null)
                {
                    return result;
                }
            }

            foreach (var configFolder in candidateFolders)
            {
                var result = SearchNestedConfigFile(configFolder, fileName);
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
            "Aspnet",
            "AspNet"
        };

        foreach (var folderName in folderNames)
        {
            yield return Path.Combine(searchRoot, folderName, "CodeModificationConfigs", tfmFolder);
            yield return Path.Combine(searchRoot, folderName, "Templates", tfmFolder, "CodeModificationConfigs");
        }

        yield return Path.Combine(searchRoot, "Aspire", tfmFolder, "CodeModificationConfigs");
        yield return Path.Combine(searchRoot, "Templates", tfmFolder, "CodeModificationConfigs");
    }

    private static string? SearchDirectConfigFile(string configFolder, string fileName)
    {
        if (!Directory.Exists(configFolder))
        {
            return null;
        }

        var resolvedConfigFolder = ResolveActualPath(configFolder);
        if (resolvedConfigFolder is null)
        {
            return null;
        }

        if (fileName.Contains(Path.DirectorySeparatorChar) || fileName.Contains(Path.AltDirectorySeparatorChar))
        {
            var fullPath = Path.Combine(resolvedConfigFolder, fileName);
            return File.Exists(fullPath) ? fullPath : null;
        }

        var exactMatch = Directory.EnumerateFiles(resolvedConfigFolder, "*", SearchOption.TopDirectoryOnly)
            .FirstOrDefault(f => Path.GetFileName(f).Equals(fileName, StringComparison.Ordinal));
        if (exactMatch is not null)
        {
            return exactMatch;
        }

        return Directory.EnumerateFiles(resolvedConfigFolder, "*", SearchOption.TopDirectoryOnly)
            .FirstOrDefault(f => Path.GetFileName(f).Equals(fileName, StringComparison.OrdinalIgnoreCase));
    }

    private static string? SearchNestedConfigFile(string configFolder, string fileName)
    {
        if (!Directory.Exists(configFolder))
        {
            return null;
        }

        if (fileName.Contains(Path.DirectorySeparatorChar) || fileName.Contains(Path.AltDirectorySeparatorChar))
        {
            return null;
        }

        var resolvedConfigFolder = ResolveActualPath(configFolder);
        if (resolvedConfigFolder is null)
        {
            return null;
        }

        return Directory.EnumerateFiles(resolvedConfigFolder, "*", SearchOption.AllDirectories)
            .Where(f => Path.GetFileName(f).Equals(fileName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(f => Path.GetRelativePath(resolvedConfigFolder, f).Count(ch => ch == Path.DirectorySeparatorChar || ch == Path.AltDirectorySeparatorChar))
            .ThenBy(f => f, StringComparer.OrdinalIgnoreCase)
            .FirstOrDefault();
    }

    private static string? ResolveActualPath(string path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            return null;
        }

        if (Directory.Exists(path))
        {
            return new DirectoryInfo(path).FullName;
        }

        var root = Path.GetPathRoot(path);
        var current = root ?? string.Empty;
        var segments = path.Split(new[] { Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar }, StringSplitOptions.RemoveEmptyEntries);

        foreach (var segment in segments)
        {
            if (string.IsNullOrEmpty(current))
            {
                current = segment;
                continue;
            }

            if (!Directory.Exists(current))
            {
                return null;
            }

            var matching = Directory.EnumerateFileSystemEntries(current)
                .Where(entry => string.Equals(Path.GetFileName(entry), segment, StringComparison.OrdinalIgnoreCase))
                .ToList();

            if (matching.Count == 0)
            {
                return null;
            }

            current = matching[0];
        }

        return Directory.Exists(current) ? current : null;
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
