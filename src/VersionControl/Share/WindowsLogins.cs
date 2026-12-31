using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace VersionControl.Share;

/// <summary>
/// The logins that Windows keeps (Control Panel, Credential Manager), under the names that Git for Windows gives them:
/// whoever has signed in with that need not do it again.
/// </summary>
internal static class WindowsLogins
{
    private const int Generic = 1, ThisComputer = 2;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Entry
    {
        public int Flags, Type;
        [MarshalAs(UnmanagedType.LPWStr)] public string TargetName;
        [MarshalAs(UnmanagedType.LPWStr)] public string? Comment;
        public long LastWritten;
        public int Size;
        public IntPtr Blob;
        public int Persist, AttributeCount;
        public IntPtr Attributes;
        [MarshalAs(UnmanagedType.LPWStr)] public string? TargetAlias;
        [MarshalAs(UnmanagedType.LPWStr)] public string? UserName;
    }

    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredRead(string target, int type, int flags, out IntPtr entry);
    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredWrite(ref Entry entry, int flags);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool CredDelete(string target, int type, int flags);
    [DllImport("advapi32.dll")]
    private static extern void CredFree(IntPtr entry);

    private static IEnumerable<string> Names(string host, string? user)
    {
        if (!string.IsNullOrEmpty(user)) yield return "git:" + host.Replace("://", $"://{Uri.EscapeDataString(user)}@", StringComparison.Ordinal);
        yield return "git:" + host;
    }

    public static string? Read(string host, string? user)
    {
        if (!OperatingSystem.IsWindows()) return null;
        foreach (var name in Names(host, user))
        {
            if (!CredRead(name, Generic, 0, out var at)) continue;
            try
            {
                var entry = Marshal.PtrToStructure<Entry>(at);
                if (entry.Size <= 0 || user != null && entry.UserName != user) continue;
                var bytes = new byte[entry.Size];
                Marshal.Copy(entry.Blob, bytes, 0, bytes.Length);
                return entry.UserName + ":" + Encoding.Unicode.GetString(bytes);
            }
            finally { CredFree(at); }
        }
        return null;
    }

    public static void Write(string host, string login)
    {
        if (!OperatingSystem.IsWindows()) return;
        var at = login.IndexOf(':');
        var bytes = Encoding.Unicode.GetBytes(login[(at + 1)..]);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var entry = new Entry { Type = Generic, TargetName = "git:" + host, UserName = login[..at], Blob = blob, Size = bytes.Length, Persist = ThisComputer };
            CredWrite(ref entry, 0); // if it does not work, the user is asked again next time
        }
        finally { Marshal.FreeHGlobal(blob); }
    }

    /// <summary>Removes a login that was refused, and no other.</summary>
    public static void Remove(string host, string login)
    {
        if (!OperatingSystem.IsWindows()) return;
        foreach (var name in Names(host, login[..login.IndexOf(':')]))
            if (Read(host, login[..login.IndexOf(':')]) == login) CredDelete(name, Generic, 0);
    }
}
