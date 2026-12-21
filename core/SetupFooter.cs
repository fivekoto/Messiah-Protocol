using System.Text;

namespace Messiah.Core;

/// <summary>
/// Where the signed release sits inside Messiah-Setup-&lt;version&gt;.exe: the installer program, then the zip, manifest.json
/// and manifest.sig, then a footer (three lengths and "MSETUP02"). A code signature (Authenticode) goes after all
/// of that, at the very end of the file: the footer is looked for just before it. Used by the guard and the installer.
/// </summary>
internal static class SetupFooter
{
    public const string Magic = "MSETUP02";
    public const int Size = 3 * 8 + 8;

    public static byte[] Make(long zip, long manifest, long sig)
    {
        var footer = new byte[Size];
        BitConverter.GetBytes(zip).CopyTo(footer, 0);
        BitConverter.GetBytes(manifest).CopyTo(footer, 8);
        BitConverter.GetBytes(sig).CopyTo(footer, 16);
        Encoding.ASCII.GetBytes(Magic).CopyTo(footer, 24);
        return footer;
    }

    /// <summary>Where the zip starts and how long the three parts are; null if this file carries no release.</summary>
    public static (long ZipAt, long Zip, long Manifest, long Sig)? Find(FileStream f)
    {
        var end = SignatureStart(f) ?? f.Length;
        // The signature starts on an 8-byte boundary: up to 7 zero bytes may stand between the footer and it.
        f.Seek(Math.Max(0, end - Size - 8), SeekOrigin.Begin);
        var tail = new byte[Math.Min(end, Size + 8)];
        f.ReadExactly(tail);
        var cut = tail.Length;
        while (cut > Size && tail[cut - 1] == 0 && tail.Length - cut < 7)
            cut--;
        if (cut < Size || Encoding.ASCII.GetString(tail, cut - 8, 8) != Magic)
            return null;
        var zip = BitConverter.ToInt64(tail, cut - Size);
        var manifest = BitConverter.ToInt64(tail, cut - Size + 8);
        var sig = BitConverter.ToInt64(tail, cut - Size + 16);
        var footerAt = end - (tail.Length - cut) - Size;
        var zipAt = footerAt - sig - manifest - zip;
        if (zip <= 0 || manifest is <= 0 or > 1 << 20 || sig is <= 0 or > 4096 || zipAt <= 0)
            return null;
        return (zipAt, zip, manifest, sig);
    }

    /// <summary>Where the Authenticode signature starts, if the file is signed and it is the last thing in it.</summary>
    private static long? SignatureStart(FileStream f)
    {
        try
        {
            var head = new byte[4096];
            f.Seek(0, SeekOrigin.Begin);
            var n = f.Read(head, 0, head.Length);
            if (n < 0x40 || head[0] != 'M' || head[1] != 'Z')
                return null;
            var pe = BitConverter.ToInt32(head, 0x3C);
            if (pe <= 0 || pe + 24 + 2 > n || BitConverter.ToUInt32(head, pe) != 0x00004550)
                return null;
            var optional = pe + 24;
            var magic = BitConverter.ToUInt16(head, optional);
            var directories = optional + (magic == 0x20B ? 112 : 96);
            var security = directories + 4 * 8;
            if (security + 8 > n)
                return null;
            var at = BitConverter.ToUInt32(head, security);
            var size = BitConverter.ToUInt32(head, security + 4);
            return at > 0 && size > 0 && at + (long)size == f.Length ? at : null;
        }
        catch { return null; }
    }
}
