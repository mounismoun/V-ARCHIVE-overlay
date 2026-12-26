using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.RegularExpressions;

namespace VTrack.Archive;

internal interface IVault
{
    string? Load(int id, bool readOnly = false);
    void Put(int id, string token, bool readOnly = false);
    void Remove(int id, bool readOnly = false);
}
internal sealed class Vault : IVault
{
    const uint Generic = 1, LocalMachine = 2;
    static string Name(int id, bool readOnly) => "VTrack/V-ARCHIVE/" + (readOnly ? "read/" : "write/") + id;
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Credential
    {
        public uint Flags, Type;
        public string Target;
        public IntPtr Comment;
        public long FileTime;
        public uint Size;
        public IntPtr Blob;
        public uint Persist, Count;
        public IntPtr Attributes, Alias;
        public string Username;
    }
    [DllImport("advapi32", EntryPoint = "CredReadW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Read(string target, uint type, uint flags, out IntPtr result);
    [DllImport("advapi32", EntryPoint = "CredWriteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Write(ref Credential cred, uint flags);
    [DllImport("advapi32", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Delete(string name, uint type, uint flags);
    [DllImport("advapi32")] static extern void CredFree(IntPtr value);
    public string? Load(int id, bool readOnly = false)
    {
        if (!Read(Name(id, readOnly), Generic, 0, out var value))
        {
            var error = Marshal.GetLastWin32Error();
            if (error == 1168) return null;
            throw new Win32Exception(error);
        }
        try
        {
            var cred = Marshal.PtrToStructure<Credential>(value);
            return Marshal.PtrToStringUni(cred.Blob, (int)cred.Size / 2);
        }
        finally { CredFree(value); }
    }
    public static (int Id, string Token) Parse(string value)
    {
        var items = Regex.Split(value.Trim(), @"\s+");
        if (items.Length != 2 || !int.TryParse(items[0], out int id) || id <= 0 || !Valid(items[1]))
            throw new InvalidDataException("account.txt 형식을 확인해 주세요.");
        return (id, items[1]);
    }
    public static bool Valid(string token) => token.Length is >= 12 and <= 512 && token.All(c => c is >= '!' and <= '~');
    public void Put(int id, string token, bool readOnly = false)
    {
        if (!Valid(token) || id < 1) throw new InvalidDataException("인증키를 확인해 주세요.");
        var buffer = Marshal.StringToCoTaskMemUni(token);
        try
        {
            var cred = new Credential { Type = Generic, Target = Name(id, readOnly), Username = id.ToString(), Persist = LocalMachine, Size = (uint)token.Length * 2, Blob = buffer };
            if (!Write(ref cred, 0)) throw new Win32Exception();
        }
        finally { Marshal.ZeroFreeCoTaskMemUnicode(buffer); }
    }
    public void Remove(int id, bool readOnly = false)
    {
        if (!Delete(Name(id, readOnly), Generic, 0) && Marshal.GetLastWin32Error() != 1168) throw new Win32Exception();
    }
}
