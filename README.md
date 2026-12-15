# Messiah

A watchful guard for Windows. Messiah shows **what is happening on your computer** and raises a **signal** when
something looks wrong: a program that reads your files and then sends data out, a script that opens your keys,
a new way for something to start with Windows, a proxy or a hosts entry that redirects your traffic.

It is **not an antivirus**. It does not look for viruses by signature and never promises "clean". It watches what
programs *do*, which catches the things an antivirus usually lets through because each single step is legal:

- a "helper" program that quietly collects your documents;
- scripts (Python, PowerShell, JavaScript) run by AI agents, models or installers that nobody looked at;
- AI agents with access to the whole computer, well-meaning ones included;
- changes that make eavesdropping possible (proxy, DNS, certificates, a fake Wi-Fi network);
- programs that make themselves start with Windows, or weaken its protection.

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

- Messiah does not read the content of your traffic and sends nothing anywhere on its own.
- The optional **advisor** explains a signal with an AI model of your choice: a local model on this computer or
  network, or Claude (Anthropic). With Claude, the facts are shown to you first, your user and computer names are
  removed, and nothing is sent until you press **Send**. Keys are stored encrypted for your Windows user (DPAPI).
- The optional **MCP server** (`Messiah.exe --mcp`) gives an AI tool read-only access to Messiah's findings. It is
  off by default and needs a token you create in the settings.

## Requirements

- Windows 10 or 11, 64-bit
- [.NET 9 SDK](https://dotnet.microsoft.com/download/dotnet/9.0) to build
- Microsoft Edge WebView2 Runtime (already part of Windows 11)

## Build and install

```powershell
powershell -ExecutionPolicy Bypass -File Build.ps1
powershell -ExecutionPolicy Bypass -File core\Install-Service.ps1
```

The installer asks for administrator rights. It puts the guard and the window in `C:\Program Files\Messiah`,
registers the service "Messiah" and starts the window at sign-in. Run it again to update.

To remove (your data stays in `C:\ProgramData\Messiah`):

```powershell
powershell -ExecutionPolicy Bypass -File core\Install-Service.ps1 -Remove
```

The window is in Bulgarian and English.

## Tests

`core/tests` holds end-to-end tests that **really trigger** the signals, with harmless stand-ins: a fake data thief
that works only on its own dummy files and sends to this computer, a test Run entry, a scheduled task, a proxy
setting and a hosts line. Each test undoes its changes at the end.

> Read a test before you run it. They need administrator rights and change system settings for a few seconds;
> if a test is stopped halfway, some of those changes may stay and must be undone by hand.

## License

[GPL-3.0](LICENSE). Messiah comes with no warranty, as the license says.

`core/oui.txt` (network card makers by address prefix) is derived from the public IEEE registry.

## Security

Found a weakness in Messiah itself? Please report it privately, see [SECURITY.md](SECURITY.md).
