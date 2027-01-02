<p align="center">
  <img src="docs/images/banner.svg" alt="Messiah: a watchful guard for Windows" width="100%">
</p>

<p align="center">
  <a href="https://github.com/fivekoto/Messiah-Protocol/releases/latest"><img alt="Latest release" src="https://img.shields.io/github/v/release/fivekoto/Messiah-Protocol?style=for-the-badge&color=4f9f80&label=release"></a>
  <img alt="Windows 10 and 11" src="https://img.shields.io/badge/Windows-10%20%7C%2011-5b8def?style=for-the-badge">
  <img alt=".NET 10" src="https://img.shields.io/badge/.NET-10-7b61d6?style=for-the-badge">
  <a href="LICENSE"><img alt="License GPL-3.0" src="https://img.shields.io/badge/license-GPL--3.0-e5a93c?style=for-the-badge"></a>
  <img alt="Bulgarian and English" src="https://img.shields.io/badge/language-BG%20%7C%20EN-e5675a?style=for-the-badge">
</p>

<p align="center">
  <a href="https://github.com/fivekoto/Messiah-Protocol/releases/latest"><b>⬇️ Download for Windows</b></a>
  &nbsp;·&nbsp; <a href="#-what-it-catches">What it catches</a>
  &nbsp;·&nbsp; <a href="#-how-it-works">How it works</a>
  &nbsp;·&nbsp; <a href="#-privacy">Privacy</a>
  &nbsp;·&nbsp; <a href="#-install">Install</a>
  &nbsp;·&nbsp; <a href="docs/guide.md">Guide</a>
</p>

---

**Messiah shows what is really happening on your computer.** A program that reads your documents and then quietly
sends data out. A script an AI agent ran that opened your keys. Something new that makes itself start with Windows. A
proxy or a hosts entry that redirects your traffic. When something like that happens, Messiah raises a **signal** that
answers three questions in plain words: **what happened, why it matters, what to do.**

It is **not an antivirus**. It does not hunt viruses by signature and never promises "clean". It watches what programs
*do*, which catches what an antivirus usually lets through because each single step is legal.

> [!NOTE]
> **Early preview.** Messiah works and is used every day, but it is young: expect some false alarms, and do not rely on
> it as your only protection. [Bug reports](https://github.com/fivekoto/Messiah-Protocol/issues) are welcome.

## 🔎 What it catches

<table>
  <tr><td width="50%">📤 <b>Data theft</b> · a "helper" that reads your documents or secrets, then sends them out</td><td width="50%">🤖 <b>AI agents and scripts</b> · Python, PowerShell or JavaScript run by agents, models or installers that nobody looked at</td></tr>
  <tr><td width="50%">🚀 <b>New ways to start</b> · Run entries, scheduled tasks, services, drivers, Winlogon, IFEO, WMI</td><td width="50%">🕵️ <b>Eavesdropping</b> · a new proxy, DNS server, hosts entry, root certificate or a fake Wi-Fi network</td></tr>
  <tr><td width="50%">🌐 <b>Known-bad addresses</b> · connections to networks on public block lists</td><td width="50%">📄 <b>Poisoned agent files</b> · <code>CLAUDE.md</code>, <code>AGENTS.md</code>, MCP lists that download and run code or hide text</td></tr>
  <tr><td width="50%">📡 <b>Scans from the internet</b> · someone asking a server on your PC for <code>.env</code>, keys and passwords</td><td width="50%">🧬 <b>Known-bad programs</b> · by fingerprint, with your own free key for a file-checking service</td></tr>
  <tr><td width="50%">🧩 <b>Browser extensions</b> · a new one, what it may do (read every site, take cookies), and when it gets more rights</td><td width="50%">📶 <b>New devices</b> · something new on your home network, with its name when it gives one</td></tr>
  <tr><td width="50%">🗑️ <b>Deleted projects</b> · a program that deletes many files from a project, on any disk, also through a link in a temporary folder</td><td width="50%">🚪 <b>Open doors</b> · a new open port and whether the firewall lets it in, or a door a program opened on the router</td></tr>
</table>

It also follows your files through other hands: packed by one program and sent by another, taken by a peer that connected
itself (peer-to-peer), or copied to a USB disk.

> [!NOTE]
> **What Messiah does not see:** what a single program does inside WSL or Docker (only their traffic as a whole); which keys you press or what you copy (only which program follows them, and not every way to do it), the older ways to take a screenshot, add-ons that read what you type in the browser; what is inside encrypted traffic; hidden code in a program that asks Windows about your computer; files
> hidden in a renamed or unusual archive before another program sends them; copying to a phone or to another computer at
> home. A program with administrator rights can stop any guard, Messiah too; it tells you when it was stopped.

You choose what pops up: only red signals, a balance, or everything. The rest is still recorded. Every rule can also be turned off. For the first days Messiah only **learns what is normal** on your computer and writes new
things down quietly; after that it raises only what is different.

## 🖼️ See it

<p align="center"><img src="docs/images/status.png" alt="Picture: your things in the middle of a table, the busiest programs around them, the newest red signal on the right and the line of time below" width="100%"><br><sub><b>Picture</b>: your things in the middle, the busiest programs around them, the internet beyond the edge. Pull the line of time back to see what happened earlier.</sub></p>

<table>
  <tr>
    <td width="50%"><img src="docs/images/signal.png" alt="A signal: python.exe is sending data out, with what happened, why it matters and what to do"><br><sub><b>A signal</b>: what happened, why it matters, what to do, and the buttons to do it.</sub></td>
    <td width="50%"><img src="docs/images/things.png" alt="Your things: passwords, personal files and guarded folders around the shield, with the programs that touched them"><br><sub><b>Your things</b>: press the shield to see who opened your passwords, files and guarded folders.</sub></td>
  </tr>
  <tr>
    <td colspan="2"><img src="docs/images/menu.png" alt="Menu: the same Messiah with every page in a menu on the left"><br><sub><b>Menu</b>: the same Messiah with every page in its place on the left. Choose the one that suits you and switch at any time.</sub></td>
  </tr>
</table>

**New to Messiah?** The [short guide](docs/guide.md) explains the colours, what to do when a signal comes and how to protect a
folder.

<sub>Shown with demo data. The window and the signals speak English and Bulgarian (Settings → Language and look).</sub>

## ⚙️ How it works

<p align="center"><img src="docs/images/how-it-works.svg" alt="Windows events go to the guard, the guard raises a signal, you decide" width="100%"></p>

- 🛡️ **The guard** (`core/`, `Messiah.Core.exe`) is a Windows service. It listens to the kernel's own event stream (ETW:
  processes, files, network) and to a few system settings, and keeps its findings in `C:\ProgramData\Messiah`,
  which only Windows itself and administrators can open. Any change that weakens the protection (turning a rule off, pausing or removing a guarded folder, letting a program in,
  lifting a block) needs administrator rights: Windows asks you first.
- 🪟 **The window** (`app/`, `Messiah.exe`) sits by the clock. It shows the signals, the story of each program, the
  devices on your network and what Windows does in the background. It has two looks, **Picture** and **Menu**, with the same
  signals, rules and settings. It talks to the guard over a local named pipe
  that answers only the installed window. The list of programs also shows who asked Windows for the serial number of the
  disk, the computer or the processor (only questions through WMI are seen; there are other ways).
- 🤖 **AI tools on one page**: what each AI tool did, together with everything it started: files read, changed and deleted by folder,
  whom it sent to (company and country), what it ran and which signals it raised. A tool Messiah does not know can be
  marked by you. Only counts and folder names are kept, for a month.
- 🪶 **Built to stay light**: the window keeps its web view only while it is open; the guard does its work in the
  background with as little memory as it can.

### 🪟 The Windows page

- **Starts with Windows**: sign-in entries, scheduled tasks, services and drivers, Winlogon and IFEO, with who signed
  each one, since when Messiah has seen it, what is new since you last looked, and one line on why when something looks
  wrong. An entry that is not Windows' or Messiah's own can be turned off with **Do not start it**: nothing is deleted,
  and **Start it again** brings it back.
- **In the background**: what Windows did on its own over the last 24 hours, hour by hour (updates, the built-in
  antivirus, indexing, sharing updates on the network, reports, maintenance, the Store, programs with no window), with
  how much was sent and where.
- **Important settings** (to read): hosts, proxy, DNS, trusted roots, browser extensions, antivirus exclusions.

<a id="privacy"></a>

## 🔒 Privacy

Messiah does not read the content of your traffic and sends nothing about you anywhere on its own.

| What | When | Can be turned off |
|---|---|---|
| Asks GitHub if there is a new release ([Updates](#-updates-and-signatures)) | once a day, and when you open the window (at most once an hour) | ✅ Settings → Update |
| Downloads public lists of known-bad network addresses; the comparison happens on your PC, nothing is sent | twice a day | ✅ the rule `bad-address` |
| Downloads two public lists: whose each address is ([iptoasn.com](https://iptoasn.com/)) and which sites track ([EasyPrivacy](https://easylist.to/) by The EasyList authors); the lookup happens on your PC, nothing is sent | once a week | ✅ Settings → Updates |
| Finds out who your internet provider is: a few tiny packets towards 1.1.1.1 that are meant to run out inside the provider's network | once a day | ✅ Settings → Updates |
| Downloads the public list of known data leaks ([Have I Been Pwned](https://haveibeenpwned.com/), CC BY 4.0); your sites are compared with it on your PC, nothing is sent | once a day, only if you marked a site; also when you open that page | ✅ remove your sites |
| Sends an e-mail address of yours to [XposedOrNot](https://xposedornot.com/) to see which leaks it is in | only when you press **Check**; once a day for one you asked to be remembered | ✅ **Forget it** |
| Looks up the SHA-256 of an unsigned program (never the file) with a file-checking service | only if you add your own key | ✅ remove the key |
| Downloads a model (3–16 GB, from Hugging Face: Gemma by [Google](https://huggingface.co/google), or Qwen prepared by [Unsloth](https://huggingface.co/unsloth)) and the program that loads it ([llama.cpp](https://github.com/ggml-org/llama.cpp)); each file must match a fingerprint written in Messiah | only when you press **Download** or choose a model file | ✅ nothing is downloaded by itself |
| **Advisor**: explains a signal with an AI model running on your PC or in your home network (LM Studio, Ollama, KoboldCpp, llama.cpp), or one that Messiah loads itself and frees after 5 quiet minutes or when you close the window. Messiah has no connection to any AI on the internet | only when you ask | ✅ off by default |

Keys are stored encrypted for your Windows user (DPAPI). Other programs cannot read what Messiah records: the folder is
closed to them, and the guard answers only the window of Messiah.

The **Traffic** page counts how much each program sent and received, never what. The **Load** page shows which programs and
Windows services keep the processor busy, also while you are away. All records stay on this PC and old ones
are removed once a day: logs after 30 days, program stories and minor signals after 90 days, yellow and red signals after
a year, traffic after 13 months, processor load after 31 days. When each program sent, received and touched your files is kept in
pieces of five minutes for eight days, so that you can look back.

<a id="install"></a>

## 📦 Install

1. Download **`Messiah-Setup-<version>.exe`** from the [newest release](https://github.com/fivekoto/Messiah-Protocol/releases/latest).
2. Run it. It asks for administrator rights and checks that the package inside is signed with Messiah's release key
   and that every file matches; the guard checks it all once more.
3. Click **Install**. The guard and the window go to `C:\Program Files\Messiah`, the service "Messiah" starts, the window
   starts when you sign in, and Messiah appears in **Installed apps**.

Running a newer installer over an installed Messiah updates it; data and settings stay.

> [!TIP]
> Messiah has no Windows code-signing certificate yet, so Windows says "unknown publisher" and SmartScreen may say
> "Windows protected your PC": choose **More info → Run anyway**. Download it only from this page. What protects the
> contents meanwhile is described under [Code signing](#code-signing-policy).

**Requirements:** Windows 10 or 11, 64-bit, and the Microsoft Edge WebView2 Runtime (already part of Windows 11).

**To remove Messiah**, use **Installed apps**. A window asks whether to delete its data in `C:\ProgramData\Messiah`; by
default the data stays. Models you downloaded stay too, in `%LOCALAPPDATA%\Messiah` or `Messiah models` on the drive with the most room: delete the folder by hand. Programs whose internet Messiah cut get it back; entries turned off with "Do not start it" stay
off (Windows' Task Manager turns them on).

## 🔄 Updates and signatures

Messiah updates itself only from the releases of this repository, and only when you click **Install**:

- Once a day the guard reads the newest release's `manifest.json`, which lists every file with its SHA-256, and
  `manifest.sig`, its signature. A release not signed with the author's release key, or not newer than the installed
  version, is ignored. The public half of the key is built into Messiah (`core/UpdateKey.cs`); the private half never
  touches this repository or GitHub.
- The guard downloads the files into its own folder (only SYSTEM and administrators can write there), checks every
  hash, then the new guard replaces the files and starts. If it does not start, the old files are put back.
- A copy you build yourself has no key unless you make one, so it does not update itself.

Each release holds the zip, `manifest.json`, `manifest.sig` and, on the newest one, `Messiah-Setup-<version>.exe`.
The last five releases are kept.

<details>
<summary><b>🧰 Command line</b></summary>

All commands are run with `"C:\Program Files\Messiah\Core\Messiah.Core.exe"`. Those that read what
Messiah has recorded or downloaded (`startup`, `bad-address`, `owners`) need a terminal opened as administrator:

| Command | What it does |
|---|---|
| `verify <folder>` | checks a downloaded release (manifest.json, manifest.sig and the zip) |
| `check-setup <Messiah-Setup-x.exe>` | checks an installer without installing |
| `agent-files <folder>` | checks the agent files of a repository you just cloned, before an agent reads them |
| `startup` | lists everything that starts with Windows, with a mark when something looks wrong |
| `device-names` | lists the devices on your network with the names they give |
| `bad-address <ip>` | looks an address up in the downloaded block lists |
| `owners <ip or name>` | says whose an address is, or whether a site is on the tracking list |
| `uninstall` | removes Messiah (as administrator) |

</details>

<details>
<summary><b>🛠️ Build from source</b></summary>

Needs the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0). Only for building: the installer carries what
it needs, so people who use Messiah install nothing else. (The SDK's zip unpacked in `\dotnet10` on the same drive works too.)

```powershell
powershell -ExecutionPolicy Bypass -File Build.ps1
powershell -ExecutionPolicy Bypass -File core\Install-Service.ps1
```

`Install-Service.ps1` installs what `Build.ps1` built (run it again to update; `-Remove` removes it, data stays).

</details>

<details>
<summary><b>🧪 Tests</b></summary>

Quick checks of the guard's decisions, with made-up events (no rights needed, nothing is watched or changed); they
also run before every release:

```powershell
dotnet run --project tools\Tests
```

`core/tests` holds end-to-end tests that **really trigger** the signals, with harmless stand-ins: a fake data thief that
works only on its own dummy files and sends to this computer, a test Run entry, a scheduled task, a proxy setting and
a hosts line. Each test undoes its changes at the end.

> [!WARNING]
> Read a test before you run it. They need administrator rights and change system settings for a few seconds; if a
> test is stopped halfway, some of those changes may stay and must be undone by hand.

</details>

<details>
<summary><b>🚢 Making a release (maintainer)</b></summary>

```powershell
dotnet run --project tools\Release -- keygen E:\messiah-release.key      # once: the signing key, kept offline
powershell -ExecutionPolicy Bypass -File Release.ps1 -Version 2.1.0 -Key E:\messiah-release.key
```

`Release.ps1` sets the version, commits and tags it and pushes. GitHub then builds the release from that tag
([`.github/workflows/release.yml`](.github/workflows/release.yml)) and puts the zip and `manifest.json` in a draft release. `Release.ps1` downloads them, checks every
file against the manifest and signs `manifest.json` with the release key on the maintainer's computer; only
`manifest.sig` goes to GitHub. GitHub checks it, builds the installer and publishes the release.
The workflow can also have the programs code-signed through SignPath; without its settings that step is skipped.
The notes are `dist\notes-<version>.md` if it exists, otherwise the commit titles since the last release. `-Local`
builds, signs and checks everything on this computer and publishes nothing.

</details>

## Code signing policy

Messiah's programs do **not** have a Windows code signature (Authenticode) yet: such a certificate is given to a
verified person or organisation, and the project does not have one so far. What there is today:

- **Built in the open.** `Messiah.exe`, `Messiah.Core.exe` and `Messiah-Setup-<version>.exe` are built by GitHub Actions
  from this repository's source, by the workflow in `.github/workflows/release.yml`.
- **Signed with Messiah's own key.** Every release's `manifest.json` is signed with a release key kept off GitHub.
  Messiah installs and updates only what that signature covers (see
  [Updates and signatures](#-updates-and-signatures)). Windows does not know this key, so it still says "unknown
  publisher".
- **Reviewed.** Committer, reviewer and release approver: [fivekoto](https://github.com/fivekoto). Changes from anyone
  else come as pull requests and are reviewed before they are merged.
- **Private.** What Messiah contacts on its own, and how to turn each off, is listed under [Privacy](#-privacy).

## 📜 License and security

[GPL-3.0](LICENSE). Messiah comes with no warranty, as the license says. `core/oui.txt` (network card makers by address
prefix) is derived from the public IEEE registry.

Found a weakness in Messiah itself? Please report it privately, see [SECURITY.md](SECURITY.md).
