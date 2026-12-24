using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;

namespace Markio.Ui;

/// <summary>密码放在 Windows 的凭据管理器里，跟着登录的用户走，别的账号看不到。</summary>
internal sealed partial class Credentials : ISecretStore
{
    private const int Generic = 1;
    private const int KeptOnThisMachine = 2;
    private const int NotFound = 1168;

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct Credential
    {
        public int Flags, Type;
        public string TargetName;
        public string? Comment;
        public long LastWritten;
        public int BlobSize;
        public IntPtr Blob;
        public int Persist, AttributeCount;
        public IntPtr Attributes;
        public string? TargetAlias;
        public string UserName;
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CredReadW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Read(string target, int type, int flags, out IntPtr credential);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CredWriteW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Write(ref Credential credential, int flags);

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true, EntryPoint = "CredDeleteW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool Delete(string target, int type, int flags);

    [DllImport("advapi32.dll", EntryPoint = "CredFree")]
    private static extern void Free(IntPtr credential);

    private static string Target(string name) => $"Markio/{name}";

    public string? Secret(string name)
    {
        if (!Read(Target(name), Generic, 0, out var found))
        {
            return Marshal.GetLastWin32Error() is NotFound ? null : throw Failed("打不开了，请重新填一次", TroubleCode.BadCredentials);
        }
        try
        {
            var credential = Marshal.PtrToStructure<Credential>(found);
            var data = new byte[credential.BlobSize];
            if (data.Length > 0) Marshal.Copy(credential.Blob, data, 0, data.Length);
            return Encoding.UTF8.GetString(data);
        }
        finally
        {
            Free(found);
        }
    }

    public void Set(string name, string? secret)
    {
        if (string.IsNullOrEmpty(secret))
        {
            if (!Delete(Target(name), Generic, 0) && Marshal.GetLastWin32Error() is not NotFound) throw Failed("删不掉");
            return;
        }
        var data = Encoding.UTF8.GetBytes(secret);
        var blob = Marshal.AllocHGlobal(data.Length);
        try
        {
            Marshal.Copy(data, 0, blob, data.Length);
            var credential = new Credential { Type = Generic, TargetName = Target(name), BlobSize = data.Length, Blob = blob, Persist = KeptOnThisMachine, UserName = "Markio" };
            if (!Write(ref credential, 0)) throw Failed("换不进去");
        }
        finally
        {
            Marshal.Copy(new byte[data.Length], 0, blob, data.Length);
            Marshal.FreeHGlobal(blob);
        }
    }

    private static Trouble Failed(string what, TroubleCode code = TroubleCode.Other) => new(code, $"存着的密码{what}：{new Win32Exception(Marshal.GetLastWin32Error()).Message}");
}
