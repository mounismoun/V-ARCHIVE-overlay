using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Text.RegularExpressions;
using VTrack.Storage;

namespace VTrack.Archive;

// Only the DPAPI blob is persisted. Its optional entropy also binds it to a profile.
internal sealed class Vault(Store store)
{
    public static (int Id, string Token) Parse(string value)
    {
        var items = Regex.Split(value.Trim().TrimStart('\uFEFF'), @"\s+");
        if (items.Length != 2 || !items[0].All(char.IsAsciiDigit) || !int.TryParse(items[0], out int id) || id <= 0 || !Valid(items[1]))
            throw new InvalidDataException("account.txt 형식을 확인해 주세요.");
        return (id, items[1]);
    }
    public static (int Id, string Token) ReadFile(string file)
    {
        using var stream = new FileStream(file,FileMode.Open,FileAccess.Read,FileShare.Read);
        if (stream.Length is < 12 or > 4096) throw new InvalidDataException("account.txt 형식을 확인해 주세요.");
        using var reader = new StreamReader(stream,Encoding.UTF8,true);
        return Parse(reader.ReadToEnd());
    }
    public static bool Valid(string token) => token.Length is >= 12 and <= 512 && token.All(c => c is >= '!' and <= '~');
    static byte[] Entropy(int id) => Encoding.UTF8.GetBytes($"VTrack/V-ARCHIVE/{id}");
    public string? Load(int id)
    {
        if (id <= 0 || store.ProtectedKey(id) is not { } blob) return null;
        try
        {
            var raw = ProtectedData.Unprotect(blob,Entropy(id),DataProtectionScope.CurrentUser);
            try
            {
                var token = Encoding.UTF8.GetString(raw);
                return Valid(token) ? token : null;
            }
            finally { CryptographicOperations.ZeroMemory(raw); }
        }
        catch (CryptographicException) { return null; }
    }
    public void Put(int id, string token)
    {
        if (!Valid(token) || id < 1) throw new InvalidDataException("인증 파일을 확인해 주세요.");
        var raw = Encoding.UTF8.GetBytes(token);
        try
        {
            var data = ProtectedData.Protect(raw,Entropy(id),DataProtectionScope.CurrentUser);
            store.SaveKey(id,data);
            if (Load(id) != token) throw new InvalidDataException("인증 파일을 안전하게 저장할 수 없습니다.");
        }
        finally { CryptographicOperations.ZeroMemory(raw); }
    }

    // v0.3 stored the write credential in Credential Manager. Never use its lookup token.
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
    [DllImport("advapi32", EntryPoint = "CredDeleteW", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool Delete(string name, uint type, uint flags);
    [DllImport("advapi32")] static extern void CredFree(IntPtr value);
    public bool Migrate(int id)
    {
        if (id <= 0) return false;
        if (store.ProtectedKey(id) != null) return Load(id) != null;
        string target = $"VTrack/V-ARCHIVE/write/{id}";
        if (!Read(target,1,0,out var value)) return false;
        try
        {
            var cred = Marshal.PtrToStructure<Credential>(value);
            string? token = Marshal.PtrToStringUni(cred.Blob, (int)cred.Size / 2);
            if (token == null || !Valid(token)) return false;
            Put(id,token);
            Delete(target,1,0);
            Delete($"VTrack/V-ARCHIVE/read/{id}",1,0);
            return true;
        }
        finally { CredFree(value); }
    }
}
