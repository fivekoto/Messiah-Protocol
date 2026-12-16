namespace Messiah.Core;

/// <summary>
/// The public half of the release signing key, made by tools\Release keygen. Messiah installs an update only
/// when its manifest is signed with the private half, which never touches this repository.
/// </summary>
internal static class UpdateKey
{
    public const string Public = "MFkwEwYHKoZIzj0CAQYIKoZIzj0DAQcDQgAEJ8hg//JAlIGBNs60zSWhOAmoH84RFvZfjHNXtN4G7kON7GsTmg42wHTN1DtwRcph3AmdX7YJgjOM8/vNZ5kkiw==";
}
