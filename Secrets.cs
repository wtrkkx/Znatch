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

    // one credential holds 2560 bytes (1280 characters); a longer secret (a sign-in token) goes in parts: target, target#1, …
    const int Part = 1200;

    public static bool Set(string target, string secret)
    {
        Delete(target);
        for (int i = 0, n = 0; i < Math.Max(secret.Length, 1); i += Part, n++)
            if (!SetOne(n == 0 ? target : $"{target}#{n}", secret.Substring(i, Math.Min(Part, secret.Length - i)))) { Delete(target); return false; }
        return true;
    }

    static bool SetOne(string target, string secret)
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
        if (GetOne(target) is not { } first) return null;
        var sb = new StringBuilder(first);
        for (int n = 1; GetOne($"{target}#{n}") is { } more; n++) sb.Append(more);
        return sb.ToString();
    }

    static string? GetOne(string target)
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

    public static void Delete(string target)
    {
        CredDelete(target, Generic, 0);
        for (int n = 1; CredDelete($"{target}#{n}", Generic, 0); n++) { }
    }

    [Conditional("DEBUG")]
    public static void SelfCheck()
    {
        const string t = "Znatch/SelfCheck";
        Debug.Assert(Set(t, "zażółć-123") && Get(t) == "zażółć-123", "a secret comes back from Credential Manager");
        var longOne = new string('x', 3000) + "koniec";
        Debug.Assert(Set(t, longOne) && Get(t) == longOne, "a long secret (a sign-in token) comes back whole");
        Set(t, "krótki");
        Debug.Assert(Get(t) == "krótki", "a shorter one replaces all the parts");
        Delete(t);
        Debug.Assert(Get(t) == null, "a deleted secret is gone"); 
    }
}
