namespace Messiah.Core;

/// <summary>
/// The public half of the release signing key, made by tools\Release keygen. Messiah installs an update only
/// when its manifest is signed with the private half, which never touches this repository.
/// Empty: this build has no key and installs no updates.
/// </summary>
internal static class UpdateKey
{
    public const string Public = "";
}
