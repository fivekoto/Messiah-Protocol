# Messiah

A watchful guard for Windows. Messiah shows **what is happening on your computer** and raises a **signal** when
something looks wrong: a program that reads your files and then sends data out, a script that opens your keys,
a new way for something to start with Windows, a proxy or a hosts entry that redirects your traffic.

It is **not an antivirus**. It does not look for viruses by signature and never promises "clean". It watches what
programs *do*, which catches the things an antivirus usually lets through because each single step is legal:

- a "helper" program that quietly collects your documents;
- scripts (Python, PowerShell, JavaScript) run by AI agents, models or installers that nobody looked at;
- AI agents with access to the whole computer, well-meaning ones included;
- connections to known bad addresses, from public lists downloaded twice a day (nothing is sent; `Messiah.Core.exe bad-address <ip>` looks one up);
- known bad programs, by fingerprint, with your own free key for a public file-checking service (Settings → File check; only the SHA-256 is sent, never the file);
- new trusted root certificates (they allow reading HTTPS) and new browser extensions;
- scans from the internet: a server on this computer asked for `.env`, keys and passwords (one signal per scan);
- poisoned instruction files for coding agents (`CLAUDE.md`, `AGENTS.md`, agent settings and MCP lists): a command
  that downloads and runs code, hidden text, or a new command the agent will run by itself;
- changes that make eavesdropping possible (proxy, DNS, certificates, a fake Wi-Fi network);
- programs that make themselves start with Windows, or weaken its protection.

The **Windows** page shows:
- **Starts with Windows:** sign-in entries, scheduled tasks, services and drivers, Winlogon and IFEO, with who signed
  each one, since when Messiah has seen it, what is new since you last looked, and a mark with one line on why when
  something looks wrong (`Messiah.Core.exe startup` prints the same). An entry that is not Windows' or Messiah's own
  can be turned off ("Do not start it") the way Windows' own start-up list does it: nothing is deleted, and
  "Start it again" (or Settings → Measures) brings it back;
- **In the background:** what Windows did on its own over the last 24 hours, hour by hour (updates, Defender,
  indexing, sharing updates on the network, reports to Microsoft, maintenance, Store, Microsoft programs with no
  window), with how much was sent and where. Counted from events the guard already sees, kept for two days;
- **Important settings** (for reading only): hosts, proxy, DNS, trusted roots, browser extensions, Defender exclusions.

> **Status: early preview.** Messiah works and is used daily, but it is young: expect false alarms, and do not rely
> on it as your only protection. Bug reports are welcome.

## How it works

- **The guard** (`core/`, `Messiah.Core.exe`) is a Windows service. It listens to the kernel's own event stream
  (ETW: processes, files, network) and to a few system settings, and keeps its findings in
  `C:\ProgramData\Messiah`. Only administrators can change its settings.
- **The window** (`app/`, `Messiah.exe`) sits by the clock and shows signals, the story of each program, and
  the settings. It talks to the guard over a local named pipe that answers only the installed window.
- Every signal answers three questions: what happened, why it matters, what to do.
- The first days Messiah learns what is normal on this computer, then raises only what is different.
  Every rule can be turned off.
- Built to stay light: the window keeps its web view only while it is open.

## Privacy

- Messiah does not read the content of your traffic and sends nothing about you anywhere on its own.
- Once a day it asks GitHub whether there is a new release (see [Updates](#updates)). This can be turned off.
- Twice a day it downloads public lists of known-bad network addresses from their publishers, to compare with the
  addresses programs connect to. Nothing is sent; the comparison happens on this computer. This is the rule
  "bad-address" and can be turned off.
- Only if you add your own key for an online file-reputation service: the SHA-256 hash of an unsigned program (never
  the file) is looked up there.
- The optional **advisor** explains a signal with an AI model of your choice: a local model on this computer or
  network, or Claude (Anthropic). With Claude, the facts are shown to you first, your user and computer names are
  removed, and nothing is sent until you press **Send**. Keys are stored encrypted for your Windows user (DPAPI).
- The optional **MCP server** (`Messiah.exe --mcp`) gives an AI tool read-only access to Messiah's findings. It is
  off by default and needs a token you create in the settings.

## Requirements

- Windows 10 or 11, 64-bit
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) to build
- Microsoft Edge WebView2 Runtime (already part of Windows 11)

## Install

Download **Messiah-Setup-<version>.exe** from the [newest release](https://github.com/fivekoto/Messiah-Protocol/releases/latest)
and run it. It asks for administrator rights, checks that the package inside is signed with Messiah's release key and
that every file matches (and the guard checks it all again), then puts the guard and the window in
`C:\Program Files\Messiah`, registers the service "Messiah", starts the window at sign-in and adds Messiah to
Installed apps. Running a newer installer over an installed Messiah updates it; data and settings stay.

Releases are built by GitHub from this repository's source and code-signed through SignPath (see
[Code signing policy](#code-signing-policy)); until the first signed release, Windows SmartScreen may say "Windows
protected your PC": choose **More info → Run anyway**. To check an installer without installing:

```powershell
& "C:\Program Files\Messiah\Core\Messiah.Core.exe" check-setup .\Messiah-Setup-<version>.exe
```

To remove Messiah, use **Installed apps** (or `"C:\Program Files\Messiah\Core\Messiah.Core.exe" uninstall`). A window
asks whether to delete Messiah's data in `C:\ProgramData\Messiah`; by default the data stays. Programs whose internet
Messiah cut get it back; entries turned off with "Do not start it" stay off (Windows' Task Manager turns them on).

## Build from source

```powershell
powershell -ExecutionPolicy Bypass -File Build.ps1
powershell -ExecutionPolicy Bypass -File core\Install-Service.ps1
```

`Install-Service.ps1` installs what `Build.ps1` built (run it again to update; `-Remove` removes it, data stays).

The window is in Bulgarian and English.

## Updates

Messiah updates itself only from the releases of this repository, and only with your click:

- Once a day the guard reads the latest release's `manifest.json`, which lists every file with its SHA-256, and
  `manifest.sig`, its signature. A release not signed with the author's release key, or not newer than the
  installed version, is ignored. The public half of the key is built into Messiah (`core/UpdateKey.cs`); the private
  half never touches this repository.
- When you press **Install**, the guard downloads the files into its own folder (only SYSTEM and administrators can
  write there), checks every hash, then the new guard replaces the files and starts. If it does not start, the old
  files are put back. The guard stops for about ten seconds while this happens.
- A copy you build yourself has no key unless you make one, so it does not update itself.

To check a downloaded release by hand:

```powershell
& "C:\Program Files\Messiah\Core\Messiah.Core.exe" verify <folder with manifest.json, manifest.sig and the zip>
```

To check the agent files of a repository you just cloned, before an agent reads them:

```powershell
& "C:\Program Files\Messiah\Core\Messiah.Core.exe" agent-files <folder>
```

Each release holds the zip, `manifest.json`, `manifest.sig` and, on the newest one, `Messiah-Setup-<version>.exe`. The last
five releases are kept.

## Tests

`core/tests` holds end-to-end tests that **really trigger** the signals, with harmless stand-ins: a fake data thief
that works only on its own dummy files and sends to this computer, a test Run entry, a scheduled task, a proxy
setting and a hosts line. Each test undoes its changes at the end.

> Read a test before you run it. They need administrator rights and change system settings for a few seconds;
> if a test is stopped halfway, some of those changes may stay and must be undone by hand.

## Making a release (maintainer)

```powershell
dotnet run --project tools\Release -- keygen E:\messiah-release.key      # once: the signing key, kept offline
powershell -ExecutionPolicy Bypass -File Release.ps1 -Version 2.1.0 -Key E:\messiah-release.key
```

`Release.ps1` sets the version, commits and tags it and pushes. GitHub then builds the release from that tag
([`.github/workflows/release.yml`](.github/workflows/release.yml)), has SignPath sign `Messiah.exe` and
`Messiah.Core.exe`, and puts the zip and `manifest.json` in a draft release. `Release.ps1` downloads them, checks every
file against the manifest and signs `manifest.json` with the release key on the maintainer's computer; only
`manifest.sig` goes to GitHub. GitHub checks it, builds the installer, has SignPath sign it and publishes the
release. The notes are `dist\notes-<version>.md` if it exists, otherwise the commit titles since the last release.
`-Local` builds, signs and checks everything on this computer and publishes nothing.

## Code signing policy

Free code signing provided by [SignPath.io](https://about.signpath.io), certificate by
[SignPath Foundation](https://signpath.org).

- The signed programs (`Messiah.exe`, `Messiah.Core.exe`, `Messiah-Setup-<version>.exe`) are built by GitHub Actions
  from this repository's source, by the workflow in `.github/workflows/release.yml`. Nothing built elsewhere is signed.
- Committers and reviewers: [fivekoto](https://github.com/fivekoto). Changes from anyone else come as pull requests
  and are reviewed before they are merged.
- Approvers: [fivekoto](https://github.com/fivekoto). Every signing request is approved by hand.
- Privacy: this program will not transfer any information to other networked systems unless specifically requested
  by the user or the person installing or operating it. What it contacts on its own, and how to turn each off, is
  listed under [Privacy](#privacy).

Besides the code signature, every release's `manifest.json` is signed with Messiah's own release key, and Messiah
installs and updates only what that signature covers (see [Updates](#updates)).

## License

[GPL-3.0](LICENSE). Messiah comes with no warranty, as the license says.

`core/oui.txt` (network card makers by address prefix) is derived from the public IEEE registry.

## Security

Found a weakness in Messiah itself? Please report it privately, see [SECURITY.md](SECURITY.md).
