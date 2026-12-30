using System.Runtime.InteropServices;
using System.Text;

namespace Messiah.Core;

internal static class Native
{
    private const uint ProcessQueryLimited = 0x1000;
    private const uint ProcessTerminate = 0x0001;

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern IntPtr OpenProcess(uint access, bool inherit, int pid);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool CloseHandle(IntPtr h);

    [DllImport("kernel32.dll", SetLastError = true, CharSet = CharSet.Unicode)]
    private static extern bool QueryFullProcessImageName(IntPtr h, int flags, StringBuilder name, ref int size);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool TerminateProcess(IntPtr h, uint code);

    public static string ImagePath(int pid)
    {
        var h = OpenProcess(ProcessQueryLimited, false, pid);
        if (h == IntPtr.Zero)
            return "";
        try
        {
            var sb = new StringBuilder(1024);
            var size = sb.Capacity;
            return QueryFullProcessImageName(h, 0, sb, ref size) ? sb.ToString(0, size) : "";
        }
        finally { CloseHandle(h); }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool GetProcessTimes(IntPtr process, out long created, out long exited, out long kernel, out long user);

    /// <summary>When a process really started; null when Windows does not tell.</summary>
    public static DateTime? StartedAt(int pid)
    {
        var h = OpenProcess(ProcessQueryLimited, false, pid);
        if (h == IntPtr.Zero)
            return null;
        try { return GetProcessTimes(h, out var created, out _, out _, out _) && created > 0 ? DateTime.FromFileTime(created) : null; }
        finally { CloseHandle(h); }
    }

    /// <summary>False only when Windows says there is no such process; one that may not be asked is running.</summary>
    public static bool Running(int pid)
    {
        const int noSuchProcess = 87; // ERROR_INVALID_PARAMETER
        var h = OpenProcess(ProcessQueryLimited, false, pid);
        if (h == IntPtr.Zero)
            return Marshal.GetLastWin32Error() != noSuchProcess;
        // Someone may still hold an ended process: it has an exit code.
        var ended = GetExitCodeProcess(h, out var code) && code != 259;
        CloseHandle(h);
        return !ended;
    }

    [DllImport("kernel32.dll")]
    private static extern bool GetExitCodeProcess(IntPtr process, out uint code);

    [DllImport("ntdll.dll")]
    private static extern int NtQueryInformationProcess(IntPtr process, int kind, IntPtr buffer, int size, out int needed);

    /// <summary>The whole command line, from the process itself; "" when it is gone or may not be asked.</summary>
    public static string CommandLine(int pid)
    {
        const int commandLineInformation = 60;
        var h = OpenProcess(ProcessQueryLimited, false, pid);
        if (h == IntPtr.Zero)
            return "";
        var buffer = IntPtr.Zero;
        try
        {
            NtQueryInformationProcess(h, commandLineInformation, IntPtr.Zero, 0, out var size);
            if (size is <= 16 or > 200_000)
                return "";
            buffer = Marshal.AllocHGlobal(size);
            if (NtQueryInformationProcess(h, commandLineInformation, buffer, size, out _) != 0)
                return "";
            // UNICODE_STRING: the length in bytes, then (on 64-bit) at 8 the address of the text, inside this buffer.
            var bytes = (ushort)Marshal.ReadInt16(buffer);
            var text = Marshal.ReadIntPtr(buffer, 8);
            return text == IntPtr.Zero ? "" : Marshal.PtrToStringUni(text, bytes / 2);
        }
        finally
        {
            if (buffer != IntPtr.Zero)
                Marshal.FreeHGlobal(buffer);
            CloseHandle(h);
        }
    }

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool ReadProcessMemory(IntPtr process, IntPtr at, byte[] into, IntPtr size, out IntPtr read);

    /// <summary>The folder a process works in, without the last "\"; "" when it is gone or may not be asked.</summary>
    public static string WorkingFolder(int pid)
    {
        const uint readMemory = 0x10;
        if (IntPtr.Size != 8)
            return "";
        var h = OpenProcess(ProcessQueryLimited | readMemory, false, pid);
        if (h == IntPtr.Zero)
            return "";
        var buffer = Marshal.AllocHGlobal(48);
        try
        {
            // Basic information → the block of the process → its parameters → the current folder.
            if (NtQueryInformationProcess(h, 0, buffer, 48, out _) != 0 ||
                Read(Marshal.ReadIntPtr(buffer, 8) + 0x20, 8) is not { } block || Read((IntPtr)BitConverter.ToInt64(block) + 0x38, 16) is not { } text)
                return "";
            var bytes = BitConverter.ToUInt16(text);
            return bytes > 0 && Read((IntPtr)BitConverter.ToInt64(text, 8), bytes) is { } path ? Encoding.Unicode.GetString(path).TrimEnd('\\') : "";
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
            CloseHandle(h);
        }

        byte[]? Read(IntPtr at, int size)
        {
            var into = new byte[size];
            return at.ToInt64() > 0xffff && ReadProcessMemory(h, at, into, size, out var read) && read.ToInt64() == size ? into : null;
        }
    }

    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool OpenProcessToken(IntPtr process, uint access, out IntPtr token);
    [DllImport("advapi32.dll", SetLastError = true)]
    private static extern bool GetTokenInformation(IntPtr token, int kind, out int value, int size, out int needed);

    /// <summary>Does the process run with administrator rights (after the Windows prompt)? When unsure: no.</summary>
    public static bool Elevated(int pid)
    {
        var h = OpenProcess(ProcessQueryLimited, false, pid);
        if (h == IntPtr.Zero)
            return false;
        try
        {
            if (!OpenProcessToken(h, 0x8 /* query */, out var token))
                return false;
            try { return GetTokenInformation(token, 20 /* elevation */, out var on, sizeof(int), out _) && on != 0; }
            finally { CloseHandle(token); }
        }
        finally { CloseHandle(h); }
    }

    public static bool Kill(int pid)
    {
        var h = OpenProcess(ProcessTerminate, false, pid);
        if (h == IntPtr.Zero)
            return false;
        try { return TerminateProcess(h, 1); }
        finally { CloseHandle(h); }
    }

    // --- Listening TCP ports with their owner -----------------------------------------------------

    [DllImport("iphlpapi.dll", SetLastError = true)]
    private static extern uint GetExtendedTcpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);

    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRowV4 { public uint State, LocalAddr, LocalPort, RemoteAddr, RemotePort, Pid; }

    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRowV6
    {
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] LocalAddr;
        public uint LocalScope, LocalPort;
        [MarshalAs(UnmanagedType.ByValArray, SizeConst = 16)] public byte[] RemoteAddr;
        public uint RemoteScope, RemotePort, State, Pid;
    }

    /// <summary>Ports open to the network (not only to this computer), with the owning process.</summary>
    public static List<(int Port, int Pid, string Address)> Listeners()
    {
        var result = new List<(int, int, string)>();
        Read(2, Marshal.SizeOf<TcpRowV4>(), p =>
        {
            var row = Marshal.PtrToStructure<TcpRowV4>(p);
            var ip = new System.Net.IPAddress(row.LocalAddr);
            if (!System.Net.IPAddress.IsLoopback(ip))
                result.Add((Port(row.LocalPort), (int)row.Pid, ip.ToString()));
        });
        Read(23, Marshal.SizeOf<TcpRowV6>(), p =>
        {
            var row = Marshal.PtrToStructure<TcpRowV6>(p);
            var ip = new System.Net.IPAddress(row.LocalAddr);
            if (!System.Net.IPAddress.IsLoopback(ip))
                result.Add((Port(row.LocalPort), (int)row.Pid, ip.ToString()));
        });
        return result;
    }

    /// <summary>UDP ports open to the network, with the owning process.</summary>
    public static List<(int Port, int Pid, string Address)> UdpPorts()
    {
        var result = new List<(int, int, string)>();
        foreach (var (af, row, portAt) in new[] { (2, 12, 4), (23, 28, 20) }) // address, (scope,) port, process
        {
            const int ownerTable = 1; // UDP_TABLE_OWNER_PID
            var size = 0;
            GetExtendedUdpTable(IntPtr.Zero, ref size, false, af, ownerTable, 0);
            if (size == 0)
                continue;
            size += 4096; // ports come and go between the two calls
            var buf = Marshal.AllocHGlobal(size);
            try
            {
                if (GetExtendedUdpTable(buf, ref size, false, af, ownerTable, 0) != 0)
                    continue;
                for (int i = 0, at = 4, count = Marshal.ReadInt32(buf); i < count; i++, at += row)
                {
                    var address = new byte[af == 2 ? 4 : 16];
                    Marshal.Copy(buf + at, address, 0, address.Length);
                    var ip = new System.Net.IPAddress(address);
                    if (!System.Net.IPAddress.IsLoopback(ip))
                        result.Add((Port((uint)Marshal.ReadInt32(buf + at + portAt)), Marshal.ReadInt32(buf + at + portAt + 4), ip.ToString()));
                }
            }
            finally { Marshal.FreeHGlobal(buf); }
        }
        return result;
    }

    [DllImport("iphlpapi.dll")]
    private static extern uint GetExtendedUdpTable(IntPtr table, ref int size, bool sort, int af, int tableClass, uint reserved);

    private static int Port(uint raw) => (int)(((raw & 0xFF) << 8) | ((raw >> 8) & 0xFF));

    private static void Read(int af, int rowSize, Action<IntPtr> each)
    {
        const int listenerTable = 3; // TCP_TABLE_OWNER_PID_LISTENER
        var size = 0;
        GetExtendedTcpTable(IntPtr.Zero, ref size, false, af, listenerTable, 0);
        if (size == 0)
            return;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetExtendedTcpTable(buf, ref size, false, af, listenerTable, 0) != 0)
                return;
            var count = Marshal.ReadInt32(buf);
            var row = buf + 4;
            for (var i = 0; i < count; i++, row += rowSize)
                each(row);
        }
        finally { Marshal.FreeHGlobal(buf); }
    }

    // --- Authenticode signature --------------------------------------------------------------------

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustFileInfo
    {
        public uint cbStruct;
        [MarshalAs(UnmanagedType.LPWStr)] public string path;
        public IntPtr hFile, knownSubject;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WinTrustData
    {
        public uint cbStruct;
        public IntPtr policyCallbackData, sipClientData;
        public uint uiChoice, revocationChecks, unionChoice;
        public IntPtr file;
        public uint stateAction;
        public IntPtr stateData, urlReference;
        public uint provFlags, uiContext;
        public IntPtr signatureSettings;
    }

    [DllImport("wintrust.dll", CharSet = CharSet.Unicode)]
    private static extern int WinVerifyTrust(IntPtr hwnd, ref Guid action, ref WinTrustData data);

    private static Guid VerifyV2 = new("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");

    /// <summary>Who signed the file, if the signature is valid; null when unsigned or broken. Offline only.</summary>
    public static string? Signer(string path)
    {
        var info = new WinTrustFileInfo { cbStruct = (uint)Marshal.SizeOf<WinTrustFileInfo>(), path = path };
        var infoPtr = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(info, infoPtr, false);
            var data = new WinTrustData
            {
                cbStruct = (uint)Marshal.SizeOf<WinTrustData>(),
                uiChoice = 2,            // no UI
                revocationChecks = 0,    // no revocation lookups (no network)
                unionChoice = 1,         // file
                file = infoPtr,
                stateAction = 1,         // verify
                provFlags = 0x1000 | 0x10, // cache-only URL retrieval, no revocation check
            };
            var ok = WinVerifyTrust(new IntPtr(-1), ref VerifyV2, ref data) == 0;
            data.stateAction = 2;        // close
            WinVerifyTrust(new IntPtr(-1), ref VerifyV2, ref data);
            if (!ok)
                return null;
#pragma warning disable SYSLIB0057
            using var cert = new System.Security.Cryptography.X509Certificates.X509Certificate2(
                System.Security.Cryptography.X509Certificates.X509Certificate.CreateFromSignedFile(path));
#pragma warning restore SYSLIB0057
            var name = cert.GetNameInfo(System.Security.Cryptography.X509Certificates.X509NameType.SimpleName, false);
            return string.IsNullOrWhiteSpace(name) ? "подписана" : name;
        }
        catch { return null; }
        finally
        {
            Marshal.DestroyStructure<WinTrustFileInfo>(infoPtr);
            Marshal.FreeHGlobal(infoPtr);
        }
    }

    // --- ARP table (IPv4 neighbours) ------------------------------------------------------------------

    [DllImport("iphlpapi.dll")]
    private static extern int GetIpNetTable(IntPtr table, ref int size, bool sort);

    /// <summary>IPv4 neighbours this computer knows: interface index, IP, MAC (dynamic and static entries).</summary>
    public static List<(int Index, string Ip, string Mac)> Neighbours()
    {
        var list = new List<(int, string, string)>();
        var size = 0;
        GetIpNetTable(IntPtr.Zero, ref size, false);
        if (size <= 0)
            return list;
        var buf = Marshal.AllocHGlobal(size);
        try
        {
            if (GetIpNetTable(buf, ref size, false) != 0)
                return list;
            var count = Marshal.ReadInt32(buf);
            const int rowSize = 24; // index 4, len 4, mac 8, addr 4, type 4
            for (var i = 0; i < count; i++)
            {
                var row = buf + 4 + i * rowSize;
                var index = Marshal.ReadInt32(row);
                var len = Marshal.ReadInt32(row, 4);
                var type = Marshal.ReadInt32(row, 20);
                if (len != 6 || type is not (3 or 4))
                    continue;
                var mac = new byte[6];
                Marshal.Copy(row + 8, mac, 0, 6);
                if (mac.All(b => b == 0) || mac.All(b => b == 0xFF) || (mac[0] & 1) == 1)
                    continue; // empty, broadcast, multicast
                var ip = new System.Net.IPAddress((uint)Marshal.ReadInt32(row, 16)).ToString();
                list.Add((index, ip, string.Join("-", mac.Select(b => b.ToString("X2")))));
            }
        }
        finally { Marshal.FreeHGlobal(buf); }
        return list;
    }

    [DllImport("iphlpapi.dll")]
    private static extern int GetIpNetTable2(ushort family, out IntPtr table);
    [DllImport("iphlpapi.dll")]
    private static extern void FreeMibTable(IntPtr table);

    /// <summary>IPv4 neighbours that answered within the last seconds, not the ones Windows only remembers.</summary>
    public static List<(int Index, string Ip, string Mac)> Reachable()
    {
        var list = new List<(int, string, string)>();
        if (GetIpNetTable2(2, out var table) != 0)
            return list;
        try
        {
            const int rowSize = 88; // address 28, index 4, luid 8, card 32, its length 4, state 4, flags 4, time 4
            var count = Marshal.ReadInt32(table);
            for (var i = 0; i < count; i++)
            {
                var row = table + 8 + i * rowSize;
                if (Marshal.ReadInt32(row, 76) != 5 || Marshal.ReadInt32(row, 72) != 6)
                    continue;
                var mac = new byte[6];
                Marshal.Copy(row + 40, mac, 0, 6);
                if (mac.All(b => b == 0) || (mac[0] & 1) == 1)
                    continue;
                list.Add((Marshal.ReadInt32(row, 28), new System.Net.IPAddress((uint)Marshal.ReadInt32(row, 4)).ToString(),
                    string.Join("-", mac.Select(b => b.ToString("X2")))));
            }
        }
        finally { FreeMibTable(table); }
        return list;
    }

    // --- Wi-Fi: the current connection ------------------------------------------------------------------

    [DllImport("wlanapi.dll")]
    private static extern int WlanOpenHandle(int version, IntPtr reserved, out int negotiated, out IntPtr handle);
    [DllImport("wlanapi.dll")]
    private static extern int WlanCloseHandle(IntPtr handle, IntPtr reserved);
    [DllImport("wlanapi.dll")]
    private static extern int WlanEnumInterfaces(IntPtr handle, IntPtr reserved, out IntPtr list);
    [DllImport("wlanapi.dll")]
    private static extern int WlanQueryInterface(IntPtr handle, ref Guid iface, int opcode, IntPtr reserved, out int size, out IntPtr data, IntPtr type);
    [DllImport("wlanapi.dll")]
    private static extern void WlanFreeMemory(IntPtr memory);

    public sealed record WifiLink(string Ssid, string Bssid, int Auth, int Cipher);

    /// <summary>Why the last WifiLinks could not read a connection (Windows may require location access), or null.</summary>
    public static string? WifiError;

    /// <summary>The Wi-Fi networks this computer is connected to right now (one per wireless card).</summary>
    public static List<WifiLink> WifiLinks()
    {
        var links = new List<WifiLink>();
        WifiError = null;
        if (WlanOpenHandle(2, IntPtr.Zero, out _, out var h) != 0)
            return links;
        try
        {
            if (WlanEnumInterfaces(h, IntPtr.Zero, out var list) != 0)
                return links;
            try
            {
                var n = Marshal.ReadInt32(list);
                for (var i = 0; i < n; i++)
                {
                    var item = list + 8 + i * 532;
                    var guid = Marshal.PtrToStructure<Guid>(item);
                    var state = Marshal.ReadInt32(item, 16 + 512);
                    if (state != 1) // connected
                        continue;
                    var code = WlanQueryInterface(h, ref guid, 7, IntPtr.Zero, out _, out var a, IntPtr.Zero);
                    if (code != 0)
                    {
                        WifiError = code == 5
                            ? T("Windows не дава името и точката на Wi-Fi без разрешение за местоположение (Настройки → Поверителност → Местоположение).")
                            : T($"грешка {code}");
                        continue;
                    }
                    try
                    {
                        var ssidLen = Math.Min(32, Marshal.ReadInt32(a, 520));
                        var ssid = new byte[ssidLen];
                        Marshal.Copy(a + 524, ssid, 0, ssidLen);
                        var bssid = new byte[6];
                        Marshal.Copy(a + 560, bssid, 0, 6);
                        links.Add(new WifiLink(Encoding.UTF8.GetString(ssid),
                            string.Join("-", bssid.Select(b => b.ToString("X2"))),
                            Marshal.ReadInt32(a, 596), Marshal.ReadInt32(a, 600)));
                    }
                    finally { WlanFreeMemory(a); }
                }
            }
            finally { WlanFreeMemory(list); }
        }
        finally { WlanCloseHandle(h, IntPtr.Zero); }
        return links;
    }

    // --- Remote Desktop sessions ---------------------------------------------------------------------------

    [DllImport("wtsapi32.dll")]
    private static extern bool WTSEnumerateSessions(IntPtr server, int reserved, int version, out IntPtr sessions, out int count);
    [DllImport("wtsapi32.dll")]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int session, int infoClass, out IntPtr buffer, out int bytes);
    [DllImport("wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    public sealed record RemoteSession(int Id, string User, string Client, string Address);

    /// <summary>Active sessions that came in over Remote Desktop.</summary>
    public static List<RemoteSession> RdpSessions()
    {
        var found = new List<RemoteSession>();
        if (!WTSEnumerateSessions(IntPtr.Zero, 0, 1, out var buf, out var count))
            return found;
        try
        {
            var size = IntPtr.Size == 8 ? 24 : 12;
            for (var i = 0; i < count; i++)
            {
                var id = Marshal.ReadInt32(buf + i * size);
                var state = Marshal.ReadInt32(buf + i * size + IntPtr.Size * 2);
                if (state != 0 || Query(id, 16, b => Marshal.ReadInt16(b)) != 2) // active, RDP protocol
                    continue;
                var user = Query(id, 5, b => Marshal.PtrToStringUni(b) ?? "") ?? "";
                var domain = Query(id, 7, b => Marshal.PtrToStringUni(b) ?? "") ?? "";
                var client = Query(id, 10, b => Marshal.PtrToStringUni(b) ?? "") ?? "";
                var address = Query(id, 14, b =>
                {
                    var family = Marshal.ReadInt32(b);
                    var bytes = new byte[20];
                    Marshal.Copy(b + 4, bytes, 0, 20);
                    return family == 2 ? $"{bytes[2]}.{bytes[3]}.{bytes[4]}.{bytes[5]}" : "";
                }) ?? "";
                found.Add(new RemoteSession(id, domain.Length > 0 ? domain + "\\" + user : user, client, address));
            }
        }
        finally { WTSFreeMemory(buf); }
        return found;
    }

    private static T? Query<T>(int session, int infoClass, Func<IntPtr, T> read)
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, session, infoClass, out var b, out var bytes) || b == IntPtr.Zero)
            return default;
        try { return bytes > 0 ? read(b) : default; }
        finally { WTSFreeMemory(b); }
    }
}
