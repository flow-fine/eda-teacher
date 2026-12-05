using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

sealed class Vault(string prefix)
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    struct Credential
    {
        public uint Flags, Type;
        public string Target;
        public IntPtr Comment;
        public long Written;
        public uint Size;
        public IntPtr Blob;
        public uint Persist, AttributeCount;
        public IntPtr Attributes, Alias, User;
    }
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredReadW(string target, uint type, uint flags, out IntPtr ptr);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredWriteW(ref Credential cred, uint flags);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredDeleteW(string target, uint type, uint flags);
    [DllImport("advapi32", CharSet = CharSet.Unicode, SetLastError = true)]
    static extern bool CredEnumerateW(string filter, uint flags, out uint count, out IntPtr array);
    [DllImport("advapi32")] static extern void CredFree(IntPtr ptr);
    const int Missing = 1168;
    static void CheckMissing() { int code = Marshal.GetLastWin32Error(); if (code != Missing) throw new Win32Exception(code); }
    public string[] Ids()
    {
        if (!CredEnumerateW(prefix + "*", 0, out var count, out var array)) { CheckMissing(); return []; }
        try
        {
            return Enumerable.Range(0,(int)count)
                .Select(i => Marshal.PtrToStructure<Credential>(Marshal.ReadIntPtr(array,i * IntPtr.Size)).Target)
                .Where(target => target.StartsWith(prefix,StringComparison.Ordinal))
                .Select(target => target[prefix.Length..]).Where(id => Guid.TryParseExact(id,"N",out _)).ToArray();
        }
        finally { CredFree(array); }
    }
    public void Remove(string id) { if (!CredDeleteW(prefix + id,1,0)) CheckMissing(); }
    public void Put(string id, string key)
    {
        var bytes = Encoding.UTF8.GetBytes(key);
        var pin = GCHandle.Alloc(bytes, GCHandleType.Pinned);
        try
        {
            var c = new Credential { Type = 1, Target = prefix + id, Persist = 2,
                Blob = pin.AddrOfPinnedObject(), Size = (uint)bytes.Length };
            if (!CredWriteW(ref c,0)) throw new Win32Exception(Marshal.GetLastWin32Error());
        }
        finally { CryptographicOperations.ZeroMemory(bytes); pin.Free(); }
    }
    public string? Get(string id)
    {
        if (!CredReadW(prefix + id,1,0,out var ptr)) { CheckMissing(); return null; }
        try
        {
            var c = Marshal.PtrToStructure<Credential>(ptr);
            var bytes = new byte[c.Size];
            try { Marshal.Copy(c.Blob,bytes,0,bytes.Length); return Encoding.UTF8.GetString(bytes); }
            finally { CryptographicOperations.ZeroMemory(bytes); Marshal.Copy(bytes,0,c.Blob,bytes.Length); }
        }
        finally { CredFree(ptr); }
    }
}
