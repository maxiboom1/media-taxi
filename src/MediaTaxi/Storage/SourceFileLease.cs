using System.ComponentModel;
using System.Runtime.InteropServices;
using MediaTaxi.Domain;
using Microsoft.Win32.SafeHandles;

namespace MediaTaxi.Storage;

public sealed class SourceGenerationChangedException() : IOException("Source generation changed; the replacement was not moved or quarantined by the old job.");
public sealed class SourceIdentityException(string message) : IOException(message);

/// <summary>A short move lease denies writes/deletes and renames/deletes the verified handle itself.</summary>
public sealed class SourceFileLease : IDisposable
{
    public FileStream Stream { get; }
    public SourceGeneration Generation { get; }
    private SourceFileLease(FileStream stream, string path, SourceGeneration? expected)
    {
        Stream = stream;
        try
        {
            Generation = Describe(stream.SafeFileHandle, path);
            if (expected is not null && Generation != expected) throw new SourceGenerationChangedException();
        }
        catch { stream.Dispose(); throw; }
    }
    public static SourceFileLease Read(string path, SourceGeneration? expected = null) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read), path, expected);

    public static SourceFileLease Move(string path, SourceGeneration? expected = null)
    {
        if (!OperatingSystem.IsWindows()) throw new SourceIdentityException("Verified source movement requires Windows file identity support.");
        var handle = CreateFileW(path, 0x80010000, 1, IntPtr.Zero, 3, 0x00200000, IntPtr.Zero);
        if (handle.IsInvalid) { var error = Marshal.GetLastWin32Error(); handle.Dispose(); throw Error(error, "Cannot acquire source move lease"); }
        return new(new FileStream(handle, FileAccess.Read), path, expected);
    }
    public static SourceGeneration Capture(string path)
    {
        using var handle = File.OpenHandle(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite | FileShare.Delete);
        return Describe(handle, path);
    }
    public static SourceGeneration Describe(SafeFileHandle handle, string path)
    {
        if (!OperatingSystem.IsWindows() || !GetFileInformationByHandle(handle, out var basic))
            throw new SourceIdentityException("Storage cannot provide verified source file identity.");
        if ((basic.Attributes & (uint)FileAttributes.ReparsePoint) != 0) throw new SourceIdentityException("Source-file links are not supported.");
        string volume, id;
        if (GetFileInformationByHandleEx(handle, 18, out var extended, (uint)Marshal.SizeOf<FileIdInfo>()))
        { volume = extended.Volume.ToString("X16"); id = "128:" + extended.High.ToString("X16") + extended.Low.ToString("X16"); }
        else
        {
            var error = Marshal.GetLastWin32Error();
            if (error is not (1 or 50 or 87)) throw new SourceIdentityException("Storage could not query source file identity: " + new Win32Exception(error).Message);
            volume = basic.Volume.ToString("X16"); id = "64:" + basic.IndexHigh.ToString("X8") + basic.IndexLow.ToString("X8");
        }
        if (id.AsSpan(id.IndexOf(':') + 1).ContainsAnyExcept('0') == false) throw new SourceIdentityException("Storage returned an unusable source file ID.");
        var scope = Path.GetPathRoot(Path.GetFullPath(path))!.TrimEnd('\\', '/').ToUpperInvariant();
        return new(scope + "|" + volume, id, ((long)basic.SizeHigh << 32) | basic.SizeLow, Time(basic.Write), Time(basic.Creation));
    }
    public SourceGeneration Rename(string destination)
    {
        var bytes = System.Text.Encoding.Unicode.GetBytes(Path.GetFullPath(destination));
        var offset = IntPtr.Size == 8 ? 20 : 12;
        var data = Marshal.AllocHGlobal(offset + bytes.Length + 2);
        try
        {
            Marshal.Copy(new byte[offset + bytes.Length + 2], 0, data, offset + bytes.Length + 2); // No overwrite; terminate the Win32 path.
            Marshal.WriteInt32(data, offset - 4, bytes.Length); Marshal.Copy(bytes, 0, data + offset, bytes.Length);
            if (!SetFileInformationByHandle(Stream.SafeFileHandle, 3, data, (uint)(offset + bytes.Length + 2)))
                throw Error(Marshal.GetLastWin32Error(), "Could not rename verified source");
            var moved = Describe(Stream.SafeFileHandle, destination);
            if (Capture(destination) != moved) throw new SourceIdentityException("Renamed target does not identify the leased source.");
            return moved;
        }
        finally { Marshal.FreeHGlobal(data); }
    }
    public void Delete()
    {
        var flag = Marshal.AllocHGlobal(1);
        try { Marshal.WriteByte(flag, 1); if (!SetFileInformationByHandle(Stream.SafeFileHandle, 4, flag, 1)) throw Error(Marshal.GetLastWin32Error(), "Could not remove verified source"); }
        finally { Marshal.FreeHGlobal(flag); }
    }
    private static IOException Error(int code, string message) => new(message + ": " + new Win32Exception(code).Message, unchecked((int)(0x80070000u | (uint)code)));
    private static DateTimeOffset Time(FileTime value) => new(DateTime.FromFileTimeUtc(((long)value.High << 32) | value.Low));
    public void Dispose() => Stream.Dispose();
    [StructLayout(LayoutKind.Sequential)] private struct FileTime { public uint Low, High; }
    [StructLayout(LayoutKind.Sequential)] private struct BasicInfo
    { public uint Attributes; public FileTime Creation, Access, Write; public uint Volume, SizeHigh, SizeLow, Links, IndexHigh, IndexLow; }
    [StructLayout(LayoutKind.Sequential)] private struct FileIdInfo { public ulong Volume, Low, High; }
    [DllImport("kernel32.dll", CharSet = CharSet.Unicode, SetLastError = true)] private static extern SafeFileHandle CreateFileW(string path, uint access, uint share, IntPtr security, uint creation, uint flags, IntPtr template);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetFileInformationByHandle(SafeFileHandle handle, out BasicInfo info);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool GetFileInformationByHandleEx(SafeFileHandle handle, int infoClass, out FileIdInfo info, uint size);
    [DllImport("kernel32.dll", SetLastError = true)] private static extern bool SetFileInformationByHandle(SafeFileHandle handle, int infoClass, IntPtr info, uint size);
}
