using System.Management;
using Microsoft.Win32;

namespace Messiah.Core;

/// <summary>Whether Windows' firewall lets other computers reach a port a program opened.</summary>
internal enum Reach
{
    /// <summary>The rules could not be read.</summary>
    Unknown,
    /// <summary>Stopped on every kind of network.</summary>
    Blocked,
    /// <summary>Stopped on the network the computer is on now, but let in on another kind (private or public).</summary>
    Elsewhere,
    Open,
}

/// <summary>
/// Reads Windows' own firewall rules; changes nothing. When a rule is narrower than what can be judged here (only for
/// some addresses, a service, a person), a permission counts and a prohibition does not: better to say "open" too often.
/// </summary>
internal static class Firewall
{
    [Flags] public enum Profiles { None = 0, Domain = 1, Private = 2, Public = 4 }

    private const string Local = @"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy";
    private const string ByPolicy = @"SOFTWARE\Policies\Microsoft\WindowsFirewall";

    public static Reach Of(string image, int port, bool tcp = true)
    {
        try
        {
            var rules = new List<string>();
            foreach (var place in new[] { Local, ByPolicy })
            {
                using var k = Registry.LocalMachine.OpenSubKey(place + @"\FirewallRules");
                foreach (var name in k?.GetValueNames() ?? Array.Empty<string>())
                    if (k!.GetValue(name) is string rule)
                        rules.Add(rule);
            }
            if (rules.Count == 0)
                return Reach.Unknown;
            Profiles off = 0, letsAll = 0, letsNone = 0;
            foreach (var (profile, key, policyKey) in new[] { (Profiles.Domain, "DomainProfile", "DomainProfile"), (Profiles.Private, "StandardProfile", "PrivateProfile"), (Profiles.Public, "PublicProfile", "PublicProfile") })
            {
                if (Setting(key, policyKey, "EnableFirewall", 1) == 0) off |= profile;
                if (Setting(key, policyKey, "DefaultInboundAction", 1) == 0) letsAll |= profile;
                if (Setting(key, policyKey, "DoNotAllowExceptions", 0) == 1) letsNone |= profile;
            }
            return Judge(rules, image, port, tcp, Now(), off, letsAll, letsNone);
        }
        catch { return Reach.Unknown; }
    }

    private static int Setting(string key, string policyKey, string name, int normal)
    {
        foreach (var place in new[] { $@"{ByPolicy}\{policyKey}", $@"{ByPolicy}\{key}", $@"{Local}\{key}" })
        {
            using var k = Registry.LocalMachine.OpenSubKey(place);
            if (k?.GetValue(name) is int value)
                return value;
        }
        return normal;
    }

    /// <summary>The kinds of the networks that lead to a router now. None when there is no network.</summary>
    private static Profiles Now()
    {
        var here = Networks.Current().Select(n => n.Index).ToHashSet();
        var now = Profiles.None;
        using var search = new ManagementObjectSearcher(@"root\StandardCimv2", "SELECT InterfaceIndex, NetworkCategory FROM MSFT_NetConnectionProfile");
        foreach (ManagementObject o in search.Get())
            if (o["InterfaceIndex"] is uint i && here.Contains((int)i))
                now |= Convert.ToInt32(o["NetworkCategory"]) switch { 1 => Profiles.Private, 2 => Profiles.Domain, _ => Profiles.Public };
        return now;
    }

    internal static Reach Judge(IEnumerable<string> rules, string image, int port, bool tcp, Profiles now, Profiles off = 0, Profiles letsAll = 0, Profiles letsNone = 0)
    {
        Profiles allowed = 0, blocked = 0;
        foreach (var rule in rules)
            if (Matches(rule, image, port, tcp) is var (allow, profiles, narrow))
            {
                if (allow)
                    allowed |= profiles;
                else if (!narrow)
                    blocked |= profiles;
            }
        var open = off | (((allowed | letsAll) & ~blocked) & ~letsNone);
        if ((open & now) != 0)
            return Reach.Open;
        return (open & (Profiles.Private | Profiles.Public)) != 0 ? Reach.Elsewhere : Reach.Blocked;
    }

    /// <summary>What an active rule for incoming connections says about this program and port, or null if it is about something else.</summary>
    private static (bool Allow, Profiles Profiles, bool Narrow)? Matches(string rule, string image, int port, bool tcp)
    {
        bool active = false, incoming = false, anyPort = true, thisPort = false, narrow = false;
        bool? allow = null;
        string? app = null, family = null;
        Profiles profiles = 0;
        foreach (var part in rule.Split('|'))
        {
            var at = part.IndexOf('=');
            if (at < 0)
                continue;
            var value = part[(at + 1)..];
            switch (part[..at])
            {
                case "Action": allow = !value.Equals("Block", StringComparison.OrdinalIgnoreCase); break;
                case "Active": active = value.Equals("TRUE", StringComparison.OrdinalIgnoreCase); break;
                case "Dir": incoming = value.Equals("In", StringComparison.OrdinalIgnoreCase); break;
                case "Protocol": if (value != (tcp ? "6" : "17") && value != "256") return null; break;
                case "Profile": profiles |= Enum.TryParse<Profiles>(value, true, out var one) ? one : 0; break;
                case "App": app = value; break;
                case "PFN": family = value; break;
                case "AppPkgId": narrow = true; family ??= ""; break;
                case "LPort" or "LPort2_10" or "LPort2_20" or "LPort2_24" or "LPort2_29": anyPort = false; thisPort |= Port(value, port); break;
                case "Svc" or "LUOwn" or "LUAuth" or "RUAuth" or "RMauth" or "IF" or "IFType" or "RPort" or "RPort2_10": narrow = true; break;
                // Windows' own, only for a screen or a device paired over Wi-Fi Direct: not for the others on the network.
                case var name when name.StartsWith("TTK") || value.StartsWith("Ply2", StringComparison.OrdinalIgnoreCase): return null;
                case var name when name.StartsWith("RA") || name.StartsWith("LA"): narrow = true; break;
            }
        }
        if (!active || !incoming || allow == null || !(anyPort || thisPort))
            return null;
        if (app != null && !SameProgram(app, image))
            return null;
        // A rule for a Store program is about that program only, also when it names no file.
        if (family != null && !family.Equals(FamilyOf(image), StringComparison.OrdinalIgnoreCase))
            return null;
        return (allow.Value, profiles == 0 ? Profiles.Domain | Profiles.Private | Profiles.Public : profiles, narrow);
    }

    private static bool Port(string value, int port)
    {
        var dash = value.IndexOf('-');
        if (dash > 0 && int.TryParse(value[..dash], out var from) && int.TryParse(value[(dash + 1)..], out var to))
            return port >= from && port <= to;
        if (int.TryParse(value, out var one))
            return one == port;
        // Words for ports Windows hands out itself.
        return value.Equals("RPC-EPMap", StringComparison.OrdinalIgnoreCase) ? port == 135 : value.Equals("RPC", StringComparison.OrdinalIgnoreCase) && port >= 49152;
    }

    private static bool SameProgram(string app, string image) =>
        Environment.ExpandEnvironmentVariables(app).Equals(image, StringComparison.OrdinalIgnoreCase);

    /// <summary>"Maker.App_1.2.3.0_x64__hash" in WindowsApps belongs to the family "Maker.App_hash".</summary>
    private static string? FamilyOf(string image)
    {
        const string store = @"\WindowsApps\";
        var at = image.IndexOf(store, StringComparison.OrdinalIgnoreCase);
        if (at < 0)
            return null;
        var parts = image[(at + store.Length)..].Split('\\')[0].Split('_');
        return parts.Length < 3 ? null : parts[0] + "_" + parts[^1];
    }
}
