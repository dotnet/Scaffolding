// Copyright (c) Microsoft Corporation. All rights reserved.

using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

namespace Microsoft.DotNet.Scaffolding.Internal.Services;

/// <summary>
/// The default implementation of <see cref="IFileSystem"/>
/// used by product code. This just makes calls to methods in System.IO
/// </summary>
public class FileSystem : IFileSystem
{
    private static IFileSystem? _fileSystem;
    public static IFileSystem Instance => _fileSystem ??= new FileSystem();

    /// <inheritdoc />
    public bool FileExists(string path)
    {
        return File.Exists(path);
    }

    /// <inheritdoc />
    public bool DirectoryExists(string dirPath)
    {
        return Directory.Exists(dirPath);
    }

    /// <inheritdoc />
    public void CreateDirectory(string dirPath)
    {
        Directory.CreateDirectory(dirPath);
    }

    /// <inheritdoc />
    public string ReadAllText(string filePath)
    {
        return File.ReadAllText(filePath);
    }

    /// <inheritdoc />
    public void WriteAllText(string filePath, string content)
    {
        File.WriteAllText(filePath, content);
    }

    /// <inheritdoc />
    public void WriteAllTextRestricted(string filePath, string content)
    {
        FileStream stream;
        if (OperatingSystem.IsWindows())
        {
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!, FileSystemRights.FullControl, AccessControlType.Allow));
            stream = new FileInfo(filePath).Create(
                FileMode.CreateNew, FileSystemRights.FullControl, FileShare.None, 4096, FileOptions.None, security);
        }
        else
        {
            stream = new FileStream(filePath, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                Share = FileShare.None,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            });
        }

        using (stream)
        using (var writer = new StreamWriter(stream))
        {
            writer.Write(content);
        }
    }

    /// <inheritdoc />
    public void ReplaceFilePreservingPermissions(string sourcePath, string destinationPath, bool overwrite)
    {
        if (overwrite && File.Exists(destinationPath))
        {
            if (OperatingSystem.IsLinux())
            {
                LinuxFilePermissions.CopyForReplacement(sourcePath, destinationPath);
            }
            else if (!OperatingSystem.IsWindows())
            {
                File.SetUnixFileMode(sourcePath, File.GetUnixFileMode(destinationPath));
            }

            // ReplaceFile retains the destination's DACL on Windows. A rename does not.
            File.Replace(sourcePath, destinationPath, destinationBackupFileName: null);
        }
        else
        {
            File.Move(sourcePath, destinationPath);
        }
    }

    /// <inheritdoc />
    public string[] ReadAllLines(string filePath)
    {
        return File.ReadAllLines(filePath);
    }

    /// <inheritdoc />
    public void WriteAllLines(string filePath, string[] content)
    {
        File.WriteAllLines(filePath, content);
    }

    /// <inheritdoc />
    public Stream OpenFileStream(string path, FileMode mode, FileAccess access, FileShare share)
    {
        return new FileStream(path, mode, access, share);
    }

    /// <inheritdoc />
    public IEnumerable<string> EnumerateDirectories(string path, string searchPattern, SearchOption searchOption)
    {
        return Directory.EnumerateDirectories(path, searchPattern, searchOption);
    }

    /// <inheritdoc />
    public IEnumerable<string> EnumerateFiles(string path, string searchPattern, SearchOption searchOption)
    {
        return Directory.EnumerateFiles(path, searchPattern, searchOption);
    }

    /// <inheritdoc />
    public IEnumerable<string> EnumerateFiles(string path, string searchPattern, EnumerationOptions options)
    {
        return Directory.EnumerateFiles(path, searchPattern, options);
    }

    /// <inheritdoc />
    public void DeleteFile(string filePath)
    {
        File.Delete(filePath);
    }

    /// <inheritdoc />
    public void CopyFile(string sourcePath, string destinationPath, bool overwrite)
    {
        File.Copy(sourcePath, destinationPath, overwrite);
    }

    /// <inheritdoc />
    public void MoveFile(string sourcePath, string destinationPath, bool overwrite)
    {
        File.Move(sourcePath, destinationPath, overwrite);
    }

    /// <inheritdoc />
    public string GetTempPath()
    {
        return Path.GetTempPath();
    }

    /// <inheritdoc />
    public DateTime GetLastWriteTime(string filePath)
    {
        return File.GetLastWriteTime(filePath);
    }

    /// <inheritdoc />
    public string? GetFileVersion(string filePath)
    {
        return FileVersionInfo.GetVersionInfo(filePath)?.FileVersion;
    }

    /// <inheritdoc />
    public Version? GetAssemblyVersion(string filePath)
    {
        return AssemblyName.GetAssemblyName(filePath)?.Version;
    }

    public void MakeFileWritable(string path)
    {
        Debug.Assert(File.Exists(path));

        FileAttributes attributes = File.GetAttributes(path);
        if (attributes.HasFlag(FileAttributes.ReadOnly))
        {
            File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        }
    }

    public async Task AddFileAsync(string outputPath, Stream sourceStream)
    {
        using (var writeStream = new FileStream(outputPath, FileMode.Create, FileAccess.Write))
        {
            await sourceStream.CopyToAsync(writeStream);
        }
    }

    public void CreateDirectoryIfNotExists(string dirPath)
    {
        if (!DirectoryExists(dirPath))
        {
            CreateDirectory(dirPath);
        }
    }

    private static class LinuxFilePermissions
    {
        private const int AtFdcwd = -100;
        private const uint StatxGid = 0x10;
        private const int AclTypeAccess = 0x8000;
        private const uint UnchangedOwner = uint.MaxValue;

        [System.Runtime.Versioning.SupportedOSPlatform("linux")]
        public static void CopyForReplacement(string sourcePath, string destinationPath)
        {
            try
            {
                UnixFileMode mode = File.GetUnixFileMode(destinationPath);
                uint group = GetGroup(destinationPath);
                IntPtr acl = GetFileAcl(destinationPath, AclTypeAccess);
                if (acl == IntPtr.Zero)
                {
                    throw NativeError("read the access ACL of", destinationPath);
                }

                try
                {
                    if (GetGroup(sourcePath) != group && ChangeOwner(sourcePath, UnchangedOwner, group) != 0)
                    {
                        throw NativeError("set the owning group of", sourcePath);
                    }

                    // Replace the inherited access ACL before chmod can widen its mask.
                    if (SetFileAcl(sourcePath, AclTypeAccess, acl) != 0)
                    {
                        throw NativeError("set the access ACL of", sourcePath);
                    }

                    File.SetUnixFileMode(sourcePath, mode);
                    if (File.GetUnixFileMode(sourcePath) != mode)
                    {
                        throw new IOException($"Could not preserve Unix mode on '{sourcePath}'.");
                    }
                }
                finally
                {
                    FreeAcl(acl);
                }
            }
            catch (Exception ex) when (ex is DllNotFoundException or EntryPointNotFoundException)
            {
                throw new IOException($"Could not preserve Linux permission metadata for '{destinationPath}'.", ex);
            }
        }

        private static uint GetGroup(string path)
        {
            if (Statx(AtFdcwd, path, 0, StatxGid, out StatxBuffer result) != 0)
            {
                throw NativeError("read the owning group of", path);
            }

            if ((result.Mask & StatxGid) == 0)
            {
                throw new IOException($"statx did not return the owning group of '{path}'.");
            }

            return result.Gid;
        }

        private static IOException NativeError(string action, string path)
        {
            var error = new System.ComponentModel.Win32Exception(Marshal.GetLastPInvokeError());
            return new IOException($"Could not {action} '{path}': {error.Message}", error);
        }

        [StructLayout(LayoutKind.Explicit, Size = 256)]
        private struct StatxBuffer
        {
            [FieldOffset(0)]
            public uint Mask;

            [FieldOffset(24)]
            public uint Gid;
        }

        [DllImport("libc", EntryPoint = "statx", SetLastError = true)]
        private static extern int Statx(int dirfd, [MarshalAs(UnmanagedType.LPUTF8Str)] string path,
            int flags, uint mask, out StatxBuffer result);

        [DllImport("libc", EntryPoint = "chown", SetLastError = true)]
        private static extern int ChangeOwner([MarshalAs(UnmanagedType.LPUTF8Str)] string path, uint uid, uint gid);

        [DllImport("libacl.so.1", EntryPoint = "acl_get_file", SetLastError = true)]
        private static extern IntPtr GetFileAcl([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int type);

        [DllImport("libacl.so.1", EntryPoint = "acl_set_file", SetLastError = true)]
        private static extern int SetFileAcl([MarshalAs(UnmanagedType.LPUTF8Str)] string path, int type, IntPtr acl);

        [DllImport("libacl.so.1", EntryPoint = "acl_free")]
        private static extern int FreeAcl(IntPtr acl);
    }
}
