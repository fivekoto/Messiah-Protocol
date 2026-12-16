// The release tool. Not part of Messiah, never shipped.
//
//   dotnet run --project tools\Release -- keygen <key file>
//       Makes the release signing key. The private half goes to <key file>, locked with a password you choose;
//       keep it off this computer (a USB stick, and a second copy somewhere safe). The public half is written
//       to core\UpdateKey.cs, so every Messiah built from now on trusts only releases signed with this key.
//
//   dotnet run --project tools\Release -- pack <key file> <version> <out folder>
//       Packs the built files (run Build.ps1 first) into Messiah-<version>.zip and writes manifest.json, which
//       lists every file with its SHA-256, and manifest.sig, the signature of manifest.json.

using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

var root = FindRoot();
try
{
    return args.FirstOrDefault() switch
    {
        "keygen" when args.Length == 2 => KeyGen(args[1]),
        "pack" when args.Length == 4 => Pack(args[1], args[2], args[3]),
        _ => Usage(),
    };
}
catch (Exception ex) when (ex is IOException or CryptographicException or InvalidDataException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("Error: " + ex.Message);
    return 1;
}

int Usage()
{
    Console.Error.WriteLine("Usage: keygen <key file> | pack <key file> <version> <out folder>");
    return 2;
}

int KeyGen(string keyFile)
{
    if (File.Exists(keyFile))
        throw new IOException($"{keyFile} already exists. A new key would make every installed Messiah refuse your releases.");
    var password = ReadSecret("Password for the key (at least 12 characters): ");
    if (password.Length < 12)
        throw new InvalidDataException("The password is too short.");
    if (ReadSecret("Again: ") != password)
        throw new InvalidDataException("The passwords differ.");

    using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    var pem = key.ExportEncryptedPkcs8PrivateKeyPem(password,
        new PbeParameters(PbeEncryptionAlgorithm.Aes256Cbc, HashAlgorithmName.SHA256, 600_000));
    File.WriteAllText(keyFile, pem);
    var pub = Convert.ToBase64String(key.ExportSubjectPublicKeyInfo());
    File.WriteAllText(Path.Combine(root, "core", "UpdateKey.cs"), $$"""
        namespace Messiah.Core;

        /// <summary>
        /// The public half of the release signing key, made by tools\Release keygen. Messiah installs an update only
        /// when its manifest is signed with the private half, which never touches this repository.
        /// </summary>
        internal static class UpdateKey
        {
            public const string Public = "{{pub}}";
        }

        """);
    Console.WriteLine($"Private key: {Path.GetFullPath(keyFile)}");
    Console.WriteLine("Public key written to core\\UpdateKey.cs. Commit that file.");
    Console.WriteLine("Now move the private key off this computer and keep a second copy. Without it and its password");
    Console.WriteLine("no update can be made; with them, anyone can make one. The password is stored nowhere.");
    return 0;
}

int Pack(string keyFile, string version, string outDir)
{
    if (!Regex.IsMatch(version, @"^\d+\.\d+\.\d+$"))
        throw new InvalidDataException("The version must look like 2.1.0.");
    var trusted = Regex.Match(File.ReadAllText(Path.Combine(root, "core", "UpdateKey.cs")), "Public = \"([^\"]*)\"").Groups[1].Value;
    if (trusted.Length == 0)
        throw new InvalidDataException("core\\UpdateKey.cs has no key. Run keygen first.");

    // What goes where: the installer's layout under C:\Program Files\Messiah.
    var files = new List<(string Name, string From)>
    {
        (@"Core\Messiah.Core.exe", Path.Combine(root, @"core\publish\Messiah.Core.exe")),
        (@"Core\oui.txt", Path.Combine(root, @"core\oui.txt")),
        ("Messiah.exe", Path.Combine(root, @"app\publish\Messiah.exe")),
    };
    var ui = Path.Combine(root, @"app\publish\ui");
    if (!Directory.Exists(ui))
        throw new IOException("app\\publish\\ui is missing. Run Build.ps1 first.");
    foreach (var f in Directory.EnumerateFiles(ui, "*", SearchOption.AllDirectories).Order())
        files.Add(("ui\\" + Path.GetRelativePath(ui, f), f));
    foreach (var (name, from) in files)
        if (!File.Exists(from))
            throw new IOException($"{from} is missing. Run Build.ps1 first.");
    foreach (var exe in files.Where(f => f.Name.EndsWith(".exe")))
    {
        var built = FileVersionInfo.GetVersionInfo(exe.From).FileVersion ?? "";
        if (!built.StartsWith(version + "."))
            throw new InvalidDataException($"{exe.Name} is version {built}, not {version}. Set <Version> in both projects and build again.");
    }

    var password = ReadSecret("Password for the key: ");
    using var key = ECDsa.Create();
    key.ImportFromEncryptedPem(File.ReadAllText(keyFile), password);
    if (Convert.ToBase64String(key.ExportSubjectPublicKeyInfo()) != trusted)
        throw new InvalidDataException("This key is not the one in core\\UpdateKey.cs. Installed copies would refuse the release.");

    Directory.CreateDirectory(outDir);
    var zipName = $"Messiah-{version}.zip";
    var zipPath = Path.Combine(outDir, zipName);
    File.Delete(zipPath);
    using (var zip = ZipFile.Open(zipPath, ZipArchiveMode.Create))
        foreach (var (name, from) in files)
            zip.CreateEntryFromFile(from, name.Replace('\\', '/'), CompressionLevel.Optimal);

    var manifest = new
    {
        product = "Messiah",
        version,
        published = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ"),
        zip = zipName,
        zipSha256 = Sha256(zipPath),
        zipSize = new FileInfo(zipPath).Length,
        files = files.Select(f => new { path = f.Name, sha256 = Sha256(f.From), size = new FileInfo(f.From).Length }),
    };
    var bytes = JsonSerializer.SerializeToUtf8Bytes(manifest, new JsonSerializerOptions { WriteIndented = true });
    File.WriteAllBytes(Path.Combine(outDir, "manifest.json"), bytes);
    var sig = key.SignData(bytes, HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
    File.WriteAllText(Path.Combine(outDir, "manifest.sig"), Convert.ToBase64String(sig));
    Console.WriteLine($"Signed {files.Count} files: {zipPath} ({new FileInfo(zipPath).Length / 1048576} MB), manifest.json, manifest.sig");
    return 0;
}

static string Sha256(string path)
{
    using var s = File.OpenRead(path);
    return Convert.ToHexString(SHA256.HashData(s));
}

static string ReadSecret(string prompt)
{
    Console.Write(prompt);
    if (Console.IsInputRedirected)
    {
        Console.WriteLine();
        return Console.ReadLine() ?? "";
    }
    var sb = new StringBuilder();
    while (true)
    {
        var k = Console.ReadKey(intercept: true);
        if (k.Key == ConsoleKey.Enter)
            break;
        if (k.Key == ConsoleKey.Backspace)
        {
            if (sb.Length > 0)
                sb.Length--;
        }
        else if (!char.IsControl(k.KeyChar))
            sb.Append(k.KeyChar);
    }
    Console.WriteLine();
    return sb.ToString();
}

static string FindRoot()
{
    for (var dir = new DirectoryInfo(AppContext.BaseDirectory); dir != null; dir = dir.Parent)
        if (File.Exists(Path.Combine(dir.FullName, "Build.ps1")))
            return dir.FullName;
    throw new IOException("Run this from the Messiah folder.");
}
