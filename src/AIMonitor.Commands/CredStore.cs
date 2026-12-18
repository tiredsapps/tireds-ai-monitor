using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace AIMonitor.Services.Workspace;

/// <summary>A password kept in Windows Credential Manager (a "generic" credential of the user's own Windows account, encrypted by
/// Windows). Only the safe Workspace's account password is kept here; it is never shown or written to a log.</summary>
public static class CredStore
{
    public const string Prefix = "credman:";
    public static bool IsRef(string s) => s.StartsWith(Prefix, StringComparison.OrdinalIgnoreCase);
    public static string Target(string credRef) => credRef[Prefix.Length..];

    public static void Write(string target, string user, string password)
    {
        var blob = Encoding.Unicode.GetBytes(password);
        var p = Marshal.AllocHGlobal(blob.Length);
        try
        {
            Marshal.Copy(blob, 0, p, blob.Length);
            var c = new CREDENTIAL
            {
                Type = CRED_TYPE_GENERIC, TargetName = target, UserName = user, CredentialBlob = p, CredentialBlobSize = (uint)blob.Length,
                Persist = CRED_PERSIST_LOCAL_MACHINE, Comment = "Tired's AI Monitor: the safe Workspace account's password",
            };
            if (!CredWrite(ref c, 0)) throw new Win32Exception(Marshal.GetLastWin32Error(), "Couldn't save the Workspace password in Windows Credential Manager");
        }
        finally { Marshal.Copy(new byte[blob.Length], 0, p, blob.Length); Marshal.FreeHGlobal(p); Array.Clear(blob); }
    }

    /// <summary>The password, or null when there is no such credential.</summary>
    public static string? Read(string target)
    {
        if (!CredRead(target, CRED_TYPE_GENERIC, 0, out var p)) return null;
        try
        {
            var c = Marshal.PtrToStructure<CREDENTIAL>(p);
            return c.CredentialBlobSize == 0 ? "" : Marshal.PtrToStringUni(c.CredentialBlob, (int)c.CredentialBlobSize / 2);
        }
        finally { CredFree(p); }
    }

    public static bool Exists(string target)
    {
        if (!CredRead(target, CRED_TYPE_GENERIC, 0, out var p)) return false;
        CredFree(p);
        return true;
    }

    public static void Delete(string target) { CredDelete(target, CRED_TYPE_GENERIC, 0); }

    const uint CRED_TYPE_GENERIC = 1, CRED_PERSIST_LOCAL_MACHINE = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct CREDENTIAL
    {
        public uint Flags, Type;
        public string TargetName, Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public uint CredentialBlobSize;
        public IntPtr CredentialBlob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias, UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredWrite(ref CREDENTIAL c, uint flags);
    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredRead(string target, uint type, uint flags, out IntPtr cred);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)] static extern bool CredDelete(string target, uint type, uint flags);
    [DllImport("advapi32.dll")] static extern void CredFree(IntPtr p);
}
