using System.Net.Http;
using System.Text.RegularExpressions;

namespace Messiah;

/// <summary>
/// Has a password been in a known leak? The page makes the password's fingerprint and gives only its first five
/// characters to this class; about a thousand fingerprints that begin so come back, and the page looks for its own
/// among them. Neither the password nor its fingerprint is ever here, on the disk or on the way.
/// </summary>
internal static partial class Leaked
{
    private const string Service = "https://api.pwnedpasswords.com/range/";

    [GeneratedRegex("^[0-9A-F]{5}$")]
    private static partial Regex Five();

    [GeneratedRegex("^[0-9A-F]{35}:[0-9]+$")]
    private static partial Regex Row();

    /// <summary>The address to ask; anything but five characters is refused, so nothing longer can slip out.</summary>
    internal static string Address(string start) =>
        Five().IsMatch(start) && start.Length == 5 ? Service + start : throw new ArgumentException("only five characters of a fingerprint");

    /// <summary>An answer that is not a list must not pass for "not found".</summary>
    internal static string[] Rows(string answer)
    {
        var rows = answer.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return rows.Length > 0 && rows.All(r => Row().IsMatch(r)) ? rows : throw new InvalidDataException("not a list");
    }

    public static async Task<string[]> Ask(string start)
    {
        var address = Address(start);
        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false, UseCookies = false }) { Timeout = TimeSpan.FromSeconds(20), MaxResponseContentBufferSize = 1_000_000 };
        using var ask = new HttpRequestMessage(HttpMethod.Get, address);
        ask.Headers.Add("Add-Padding", "true"); // made-up rows are mixed in, so that the size of the answer tells nothing
        ask.Headers.Add("User-Agent", "Messiah");
        using var answer = await http.SendAsync(ask);
        answer.EnsureSuccessStatusCode();
        return Rows(await answer.Content.ReadAsStringAsync());
    }
}
