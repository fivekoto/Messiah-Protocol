using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.AccessControl;
using System.Security.Principal;

/// <summary>Asks Windows whether this program would be allowed something by these rights. Nothing on the disk is touched.</summary>
internal static class AccessOf
{
    public static bool Me(FileSystemSecurity rights, uint want)
    {
        if (!DuplicateToken(WindowsIdentity.GetCurrent().Token, 2, out var token))
            throw new Win32Exception();
        var privileges = new byte[256];
        var length = privileges.Length;
        if (!AccessCheck(rights.GetSecurityDescriptorBinaryForm(), token, want, new[] { 0x120089, 0x120116, 0x1200A0, 0x1F01FF }, privileges, ref length, out _, out var allowed))
            throw new Win32Exception();
        return allowed;
    }

    /// <summary>Changes the rights of one folder and of nothing inside it, which Windows' newer calls never do.</summary>
    public static void OnlyThis(string path, string rights)
    {
        var s = new DirectorySecurity();
        s.SetSecurityDescriptorSddlForm(rights, AccessControlSections.Access);
        if (!SetFileSecurity(path, 4, s.GetSecurityDescriptorBinaryForm()))
            throw new Win32Exception();
    }

    [DllImport("advapi32.dll", CharSet = CharSet.Unicode, SetLastError = true)]
    private static extern bool SetFileSecurity(string path, int what, byte[] rights);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool DuplicateToken(nint token, int level, out nint copy);

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool AccessCheck(byte[] rights, nint token, uint want, int[] mapping, byte[] privileges, ref int length, out uint granted, out bool allowed);
}
