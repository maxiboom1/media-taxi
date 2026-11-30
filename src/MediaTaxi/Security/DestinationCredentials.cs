using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Serialization;

namespace MediaTaxi.Security;

public sealed class DestinationSecret(string username, string password)
{
    public string Username { get; } = username;
    [JsonIgnore] public string Password { get; } = password;
    public override string ToString() => "Protected destination credential";
}
public interface ICredentialStore
{
    DestinationSecret? Read(string target);
    void Write(string target, DestinationSecret secret);
    void Delete(string target);
}
public sealed class WindowsCredentialStore : ICredentialStore
{
    public static string Target(string config, string id) => "MediaTaxi/Destination/" + Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(Path.GetFullPath(config).ToUpperInvariant() + "\n" + id.ToUpperInvariant())));
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public uint Flags, Type;
        public string? TargetName, Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint Size; public IntPtr Blob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes; public string? Alias, Username;
    }
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, uint type, uint flags, out IntPtr credential);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Credential credential, uint flags);
    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")] private static extern void CredFree(IntPtr credential);
    private static void Platform() { if (!OperatingSystem.IsWindows()) throw new IOException("Destination credentials require Windows Credential Manager."); }
    public DestinationSecret? Read(string target)
    {
        Platform();
        if (!CredRead(target, 1, 0, out var pointer))
        { var error = Marshal.GetLastWin32Error(); if (error == 1168) return null; throw new IOException("Cannot read protected destination credentials.", new Win32Exception(error)); }
        try
        {
            var c = Marshal.PtrToStructure<Credential>(pointer);
            if(c.Size > 512 || c.Size%2 != 0) throw new IOException("Saved destination credential has an invalid format. Re-enter it in Settings.");
            return new(c.Username ?? "", Marshal.PtrToStringUni(c.Blob, checked((int)c.Size / 2)) ?? "");
        }
        finally { CredFree(pointer); }
    }
    public void Write(string target, DestinationSecret secret)
    {
        Platform();
        if (secret.Password.Length is < 1 or > 256 || secret.Password.Contains('\0')) throw new IOException("Destination password must contain 1–256 characters without null characters.");
        var pointer = Marshal.StringToCoTaskMemUni(secret.Password);
        try
        {
            var c = new Credential { Type = 1, TargetName = target, Username = secret.Username, Blob = pointer, Size = checked((uint)secret.Password.Length * 2), Persist = 2 };
            if (!CredWrite(ref c, 0)) throw new IOException("Cannot save protected destination credentials.", new Win32Exception(Marshal.GetLastWin32Error()));
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(pointer); }
    }
    public void Delete(string target)
    {
        Platform();
        if (!CredDelete(target, 1, 0) && Marshal.GetLastWin32Error() != 1168) throw new IOException("Cannot clear protected destination credentials.");
    }
}
