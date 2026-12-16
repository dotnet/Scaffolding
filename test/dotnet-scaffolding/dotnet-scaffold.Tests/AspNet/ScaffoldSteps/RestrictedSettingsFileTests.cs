// Licensed to the .NET Foundation under one or more agreements.
// The .NET Foundation licenses this file to you under the MIT license.

using System;
using System.IO;
using System.Runtime.Versioning;
using System.Security.AccessControl;
using System.Security.Principal;
using Microsoft.DotNet.Scaffolding.Internal.Services;
using Xunit;

namespace Microsoft.DotNet.Tools.Scaffold.Tests.AspNet.ScaffoldSteps;

public class RestrictedSettingsFileTests
{
    [SkippableTheory]
    [InlineData(0)]
    [InlineData(256)] // 0400
    [InlineData(384)] // 0600
    [InlineData(416)] // 0640
    [UnsupportedOSPlatform("windows")]
    public void AtomicReplacement_PreservesUnixMode(int mode)
    {
        Skip.If(OperatingSystem.IsWindows(), "Unix file modes require Unix.");
        string directory = CreateDirectory();
        string destination = Path.Combine(directory, "appsettings.Development.json");
        string source = Path.Combine(directory, "settings.new");
        try
        {
            File.WriteAllText(destination, "original secret");
            File.SetUnixFileMode(destination, (UnixFileMode)mode);
            var fileSystem = new FileSystem();
            fileSystem.WriteAllTextRestricted(source, "preserved secret and updated settings");
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(source));

            fileSystem.ReplaceFilePreservingPermissions(source, destination, overwrite: true);

            Assert.Equal((UnixFileMode)mode, File.GetUnixFileMode(destination));
            Assert.False(File.Exists(source));
            File.SetUnixFileMode(destination, UnixFileMode.UserRead | UnixFileMode.UserWrite);
            Assert.Equal("preserved secret and updated settings", File.ReadAllText(destination));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [SkippableFact]
    [UnsupportedOSPlatform("windows")]
    public void NewSettings_AreOwnerOnlyOnUnix()
    {
        Skip.If(OperatingSystem.IsWindows(), "Unix file modes require Unix.");
        string directory = CreateDirectory();
        try
        {
            var fileSystem = new FileSystem();
            string source = Path.Combine(directory, "settings.new");
            string destination = Path.Combine(directory, "appsettings.Development.json");
            fileSystem.WriteAllTextRestricted(source, "secret");
            fileSystem.ReplaceFilePreservingPermissions(source, destination, overwrite: true);
            Assert.Equal(UnixFileMode.UserRead | UnixFileMode.UserWrite, File.GetUnixFileMode(destination));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    [SkippableFact]
    public void AtomicReplacement_PreservesLinuxAccessAclInDefaultAclDirectory()
    {
        Skip.IfNot(OperatingSystem.IsLinux());
        if (OperatingSystem.IsLinux())
        {
            AssertLinuxReplacementPreservesPermissions(changeGroup: false);
        }
    }

    [SkippableFact]
    public void AtomicReplacement_PreservesLinuxOwningGroupWhenStagingGroupDiffers()
    {
        Skip.IfNot(OperatingSystem.IsLinux());
        if (OperatingSystem.IsLinux())
        {
            AssertLinuxReplacementPreservesPermissions(changeGroup: true);
        }
    }

    [System.Runtime.Versioning.SupportedOSPlatform("linux")]
    private static void AssertLinuxReplacementPreservesPermissions(bool changeGroup)
    {
        string directory = CreateDirectory();
        try
        {
            string destination = Path.Combine(directory, "destination.json");
            string staging = Path.Combine(directory, "staging.json");
            string uid = LinuxAclCommand("id", "-u").Output.Trim();
            string namedUser = uid == "0" ? "1" : "0";
            var setDefaultAcl = LinuxAclCommand("setfacl", "-m",
                $"d:u::rwx,d:u:{namedUser}:r--,d:g::---,d:m::r--,d:o::---", "--", directory);
            Skip.If(setDefaultAcl.ExitCode != 0 && setDefaultAcl.Error.Contains("Operation not supported", StringComparison.Ordinal),
                "The test directory does not support POSIX ACLs.");
            Assert.True(setDefaultAcl.ExitCode == 0, setDefaultAcl.Error);

            File.WriteAllText(destination, "old");
            LinuxAclCommand("setfacl", "-b", "--", destination);
            UnixFileMode mode = UnixFileMode.UserRead | UnixFileMode.UserWrite | UnixFileMode.GroupRead;
            File.SetUnixFileMode(destination, mode);

            using (var stream = new FileStream(staging, new FileStreamOptions
            {
                Mode = FileMode.CreateNew,
                Access = FileAccess.Write,
                UnixCreateMode = UnixFileMode.UserRead | UnixFileMode.UserWrite
            }))
            {
                stream.WriteByte((byte)'x');
            }

            string stagingGroup = LinuxAclCommand("stat", "-c", "%g", "--", staging).Output.Trim();
            if (changeGroup)
            {
                string[] groups = LinuxAclCommand("id", "-G").Output
                    .Split(new[] { ' ', '\n', '\r', '\t' }, StringSplitOptions.RemoveEmptyEntries);
                bool changedGroup = false;
                foreach (string group in uid == "0" ? new[] { stagingGroup == "0" ? "1" : "0" } : groups)
                {
                    if (group != stagingGroup &&
                        LinuxAclCommand("chgrp", group, "--", destination).ExitCode == 0)
                    {
                        changedGroup = true;
                        break;
                    }
                }

                Skip.IfNot(changedGroup, "The test process cannot assign a different owning group.");
            }

            string destinationGroup = LinuxAclCommand("stat", "-c", "%g", "--", destination).Output.Trim();
            if (changeGroup)
            {
                Assert.NotEqual(stagingGroup, destinationGroup);
            }

            string destinationAcl = LinuxAclCommand("getfacl", "-cpn", "--", destination).Output;
            Assert.DoesNotContain($"user:{namedUser}:", destinationAcl);
            Assert.Contains($"user:{namedUser}:r--", LinuxAclCommand("getfacl", "-cpn", "--", staging).Output);

            new Microsoft.DotNet.Scaffolding.Internal.Services.FileSystem()
                .ReplaceFilePreservingPermissions(staging, destination, overwrite: true);

            Assert.Equal("x", File.ReadAllText(destination));
            Assert.Equal(mode, File.GetUnixFileMode(destination));
            Assert.Equal(destinationAcl, LinuxAclCommand("getfacl", "-cpn", "--", destination).Output);
            Assert.Equal(destinationGroup, LinuxAclCommand("stat", "-c", "%g", "--", destination).Output.Trim());
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static (int ExitCode, string Output, string Error) LinuxAclCommand(string command, params string[] args)
    {
        var start = new System.Diagnostics.ProcessStartInfo(command)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.Environment["LC_ALL"] = "C";
        foreach (string arg in args)
        {
            start.ArgumentList.Add(arg);
        }

        System.Diagnostics.Process process;
        try
        {
            process = System.Diagnostics.Process.Start(start)!;
        }
        catch (System.ComponentModel.Win32Exception ex) when (ex.NativeErrorCode == 2)
        {
            Skip.If(true, $"The '{command}' command is required for this test.");
            throw;
        }

        using (process)
        {
            var output = process.StandardOutput.ReadToEndAsync();
            var error = process.StandardError.ReadToEndAsync();
            process.WaitForExit();
            string stderr = error.GetAwaiter().GetResult();
            if (command != "chgrp" && !(command == "setfacl" && args[0] == "-m"))
            {
                Assert.True(process.ExitCode == 0, $"{command}: {stderr}");
            }

            return (process.ExitCode, output.GetAwaiter().GetResult(), stderr);
        }
    }

    [SkippableFact]
    [SupportedOSPlatform("windows")]
    public void AtomicReplacement_PreservesExplicitWindowsDacl()
    {
        Skip.IfNot(OperatingSystem.IsWindows(), "Windows DACLs require Windows.");
        string directory = CreateDirectory();
        try
        {
            string destination = Path.Combine(directory, "appsettings.Development.json");
            string source = Path.Combine(directory, "settings.new");
            File.WriteAllText(destination, "original secret");
            var security = new FileSecurity();
            security.SetAccessRuleProtection(isProtected: true, preserveInheritance: false);
            security.AddAccessRule(new FileSystemAccessRule(
                WindowsIdentity.GetCurrent().User!, FileSystemRights.Read | FileSystemRights.Write | FileSystemRights.Delete,
                AccessControlType.Allow));
            new FileInfo(destination).SetAccessControl(security);
            string originalDacl = new FileInfo(destination).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access);
            var fileSystem = new FileSystem();
            fileSystem.WriteAllTextRestricted(source, "preserved secret and updated settings");
            FileSecurity sourceSecurity = new FileInfo(source).GetAccessControl();
            Assert.True(sourceSecurity.AreAccessRulesProtected);
            var rule = Assert.IsType<FileSystemAccessRule>(Assert.Single(sourceSecurity.GetAccessRules(true, true, typeof(SecurityIdentifier))));
            Assert.Equal(WindowsIdentity.GetCurrent().User, rule.IdentityReference);
            Assert.Equal(AccessControlType.Allow, rule.AccessControlType);

            fileSystem.ReplaceFilePreservingPermissions(source, destination, overwrite: true);

            Assert.Equal(originalDacl, new FileInfo(destination).GetAccessControl().GetSecurityDescriptorSddlForm(AccessControlSections.Access));
            Assert.Equal("preserved secret and updated settings", File.ReadAllText(destination));
            Assert.False(File.Exists(source));
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static string CreateDirectory()
    {
        string directory = Path.Combine(Directory.GetCurrentDirectory(), $"RestrictedSettings-{Guid.NewGuid():N}");
        Directory.CreateDirectory(directory);
        return directory;
    }
}
