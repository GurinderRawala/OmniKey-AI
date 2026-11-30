using System;
using System.ComponentModel;
using System.IO;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace OmniKey.Windows.Diffs;

/// <summary>Checks the opened file's identity before reading any bytes.</summary>
internal static class WorkspaceFileReader
{
    private const uint OpenReparsePoint = 0x00200000;
    private const uint BackupSemantics = 0x02000000;

    internal static FileStream Open(string root, string file, FileShare share = FileShare.Read)
    {
        if (!OperatingSystem.IsWindows()) throw new IOException("Secure capture requires Windows file handles.");
        using var rootHandle = CreateFile(root, 0, 7, IntPtr.Zero, 3, BackupSemantics | OpenReparsePoint, IntPtr.Zero);
        Validate(rootHandle);
        string canonicalRoot = FinalPath(rootHandle).TrimEnd('\\') + "\\";
        var handle = CreateFile(file, 0x80000000, (uint)share, IntPtr.Zero, 3, OpenReparsePoint, IntPtr.Zero);
        try
        {
            Validate(handle);
            string canonicalFile = FinalPath(handle);
            if (!canonicalFile.StartsWith(canonicalRoot, StringComparison.OrdinalIgnoreCase))
                throw new IOException("Opened file is outside the capture root.");
            return new FileStream(handle, FileAccess.Read);
        }
        catch { handle.Dispose(); throw; }
    }

    private static void Validate(SafeFileHandle handle)
    {
        if (handle.IsInvalid || !GetFileInformationByHandleEx(handle, 9, out var info, (uint)Marshal.SizeOf<AttributeTag>()))
            throw new IOException("Cannot verify capture handle.", new Win32Exception(Marshal.GetLastWin32Error()));
        if ((info.Attributes & (uint)FileAttributes.ReparsePoint) != 0)
            throw new IOException("Linked capture objects are not supported.");
    }

    private static string FinalPath(SafeFileHandle handle)
    {
        var path = new StringBuilder(32768);
        uint length = GetFinalPathNameByHandle(handle, path, (uint)path.Capacity, 0);
        if (length == 0 || length >= path.Capacity) throw new IOException("Cannot resolve capture handle.");
        return path.ToString();
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct AttributeTag { public uint Attributes; public uint Tag; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CreateFileW")]
    private static extern SafeFileHandle CreateFile(string name, uint access, uint share, IntPtr security, uint disposition, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out AttributeTag info, uint size);
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "GetFinalPathNameByHandleW")]
    private static extern uint GetFinalPathNameByHandle(SafeFileHandle handle, StringBuilder path, uint size, uint flags);
}
