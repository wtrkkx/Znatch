using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text;

namespace Znatch;

// Secrets (the Claude API key) live in Windows Credential Manager: encrypted for this Windows user (DPAPI),
// never in a Znatch file and never in plain text on disk.
public static class Secrets
{
    public const string ApiKey = "Znatch/ClaudeApiKey";

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Credential
    {
        public int Flags, Type;
        public string TargetName;
        public string? Comment;
        public System.Runtime.InteropServices.ComTypes.FILETIME LastWritten;
        public int CredentialBlobSize;
        public IntPtr CredentialBlob;
        public int Persist, AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias, UserName;
    }

    const int Generic = 1, PersistLocalMachine = 2;

    [DllImport("advapi32.dll", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWrite(ref Credential c, int flags);
    [DllImport("advapi32.dll", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredRead(string target, int type, int flags, out IntPtr c);
    [DllImport("advapi32.dll", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDelete(string target, int type, int flags);
    [DllImport("advapi32.dll")]
    static extern void CredFree(IntPtr p);

    public static bool Set(string target, string secret)
    {
        var bytes = Encoding.Unicode.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(bytes.Length);
        try
        {
            Marshal.Copy(bytes, 0, blob, bytes.Length);
            var c = new Credential
            {
                Type = Generic, TargetName = target, UserName = Environment.UserName, Persist = PersistLocalMachine,
                CredentialBlob = blob, CredentialBlobSize = bytes.Length,
            };
            return CredWrite(ref c, 0);
        }
        finally
        {
            Array.Clear(bytes);
            Marshal.FreeHGlobal(blob);
        }
    }

    public static string? Get(string target)
    {
        if (!CredRead(target, Generic, 0, out var p)) return null;
        try
        {
            var c = Marshal.PtrToStructure<Credential>(p);
            return c.CredentialBlobSize == 0 ? null : Marshal.PtrToStringUni(c.CredentialBlob, c.CredentialBlobSize / 2);
        }
        finally { CredFree(p); }
    }

    public static bool Has(string target) => Get(target) != null;

    public static void Delete(string target) => CredDelete(target, Generic, 0);

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        const string t = "Znatch/SelfCheck";
        Debug.Assert(Set(t, "zażółć-123") && Get(t) == "zażółć-123", "a secret comes back from Credential Manager");
        Delete(t);
        Debug.Assert(Get(t) == null, "a deleted secret is gone");
    }
}
