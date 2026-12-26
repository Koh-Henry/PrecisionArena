using System;
using System.Collections.Generic;
using System.IO;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace PrecisionArena.ClientCore;

/// <summary>Walk only fixed package paths. Keep Windows ancestors open without delete sharing through DLL unload.</summary>
internal sealed class PackageDirectory : IDisposable
{
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;
    private readonly List<SafeFileHandle> _directories = new();
    public string Root { get; }

    public PackageDirectory(string root)
    {
        Root = Path.GetFullPath(root);
        if (OperatingSystem.IsWindows() && (Root.StartsWith('\\') || new DriveInfo(Root).DriveType != DriveType.Fixed))
            throw new IOException("Expected a local installation.");
        try
        {
            var ancestors = new Stack<string>();
            for (var dir = new DirectoryInfo(Root); dir is not null; dir = dir.Parent)
                ancestors.Push(dir.FullName);
            foreach (var directory in ancestors) Hold(directory);
        }
        catch
        {
            Dispose();
            throw;
        }
    }

    public void HoldLibrary() => Hold(Path.Combine(Root, PackageManifest.Library));

    private void Hold(string directory)
    {
        if (OperatingSystem.IsWindows())
            _directories.Add(OpenLocal(directory, directoryOnly: true));
        else
            RequireRegular(File.GetAttributes(directory), true);
    }

    public FileStream Read(string relative)
    {
        string path = Path.Combine(Root, relative);
        if (OperatingSystem.IsWindows())
            return new FileStream(OpenLocal(path, directoryOnly: false), FileAccess.Read);
        RequireRegular(File.GetAttributes(path), false);
        return File.OpenRead(path);
    }

    private static SafeFileHandle OpenLocal(string path, bool directoryOnly)
    {
        const uint genericRead = 0x80000000;
        const uint openExisting = 3;
        var handle = CreateFileW(path, directoryOnly ? 0 : genericRead,
            directoryOnly ? FileShare.ReadWrite : FileShare.Read, 0, openExisting,
            OpenReparsePoint | (directoryOnly ? BackupSemantics : 0), 0);
        if (handle.IsInvalid)
        {
            int error = Marshal.GetLastPInvokeError();
            handle.Dispose();
            if (error is 2 or 3) throw new FileNotFoundException();
            throw new IOException("Cannot safely open a package path.");
        }

        try
        {
            RequireRegular(File.GetAttributes(handle), directoryOnly);
            return handle;
        }
        catch
        {
            handle.Dispose();
            throw;
        }
    }

    private static void RequireRegular(FileAttributes attributes, bool directory)
    {
        if ((attributes & (FileAttributes.ReparsePoint | FileAttributes.Directory | FileAttributes.Device))
            != (directory ? FileAttributes.Directory : 0))
            throw new IOException("Unexpected package path type.");
    }

    public void Dispose()
    {
        foreach (var handle in _directories) handle.Dispose();
    }

    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, ExactSpelling = true, SetLastError = true)]
    private static extern SafeFileHandle CreateFileW(string path, uint access, FileShare share, nint security,
        uint disposition, uint flags, nint template);
}
