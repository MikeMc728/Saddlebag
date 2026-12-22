# Saddlebag

[![Build and test](https://github.com/MikeMc728/Saddlebag/actions/workflows/build.yml/badge.svg)](https://github.com/MikeMc728/Saddlebag/actions/workflows/build.yml)

A mail client for Windows 10 and 11 (C#, WPF, .NET 10), written to replace Thunderbird in my household.
It's a personal project shared as is: it works well for its author, but it has had few users, and there's no promise of support.

![Saddlebag in its Mac-style theme: folders on the left, the message list in the middle and an open message on the right](docs/screenshots/mac.png)

<sub>Screenshots show made-up demo mail.</sub>

## Install

Download `Saddlebag-Setup-<version>.msi` from [Releases](https://github.com/MikeMc728/Saddlebag/releases) and run it.
No admin rights are needed: it installs for your Windows user only, into `%LOCALAPPDATA%\Programs\Saddlebag`.
Saddlebag then updates itself from new releases, and only installs a download that carries the project's signature.

The installer isn't code-signed, so Windows SmartScreen may say "Windows protected your PC" the first time. Choose
**More info**, then **Run anyway**.

Uninstall it from Settings > Apps. Your mail, accounts and settings are kept (see [Your data](#your-data)); delete that
folder as well to remove everything.

## What it does

- **IMAP accounts**: any provider with IMAP and SMTP. Background sync, plus IMAP IDLE so new mail arrives within seconds.
  A dropped connection reconnects quietly, and a mailbox that's 90% full gets a warning before new mail starts bouncing.
  - **Outlook.com, Hotmail and Microsoft 365**: "Sign in with Microsoft" in your browser. No password is stored.
    Microsoft has turned off sending through apps other than its own for some personal Outlook.com accounts. On those,
    mail comes in but sending is refused ("535 Authentication unsuccessful"). Leave the sending server blank to make
    the account receive-only; replies then go from another of your accounts.
  - **Gmail**: needs an [app password](https://myaccount.google.com/apppasswords), which requires 2-Step Verification on the Google account.
- **Reading safely**: mail is shown in a locked-down WebView2 with scripts off. Remote images (and the trackers in them) stay blocked until you allow them, per message or per sender.
- **Phishing warnings**: a bar on mail whose sender fails its domain's checks, or whose links lead somewhere other than they say.
- **Writing**: rich text, signatures, templates, send later, and undo send.
- **Organising**: rules (run in Saddlebag, or on the server through Sieve where it offers ManageSieve), snooze, archive, saved searches, conversation grouping, and full-text search across all accounts.
- **Contacts**: address books, autocomplete, vCard import and export, and two-way sync with a CardDAV server.
- **Thunderbird import**: accounts, saved passwords, address books, remembered addresses and filters.
- **Moving to a new address**: a checklist of everyone who writes to your old address, so you know whom to tell.
- **Backups**: a daily zip of your accounts (without passwords), settings, rules and contacts, to a folder you choose.
- **Fits into Windows**: can be your default mail app (email links on websites open a new message in Saddlebag), opens
  saved emails (.eml) from File Explorer, offers "Write a message" and "Get mail" when you right-click it on the
  taskbar, and lists its keyboard shortcuts under F1.
- **Looks**: 12 themes, from Windows 2000 to Windows 11 and Mac-style (see below).

## Themes

Pick one in Settings, which offers to restart Saddlebag to apply it. The Windows 11 themes also let you pick an accent
colour, or follow the one set in Windows.

| | |
| --- | --- |
| ![Mac-style dark](docs/screenshots/mac-dark.png) **Mac-style (dark)** | ![Windows 11 dark](docs/screenshots/dark.png) **Windows 11 dark** (the default) |
| ![Windows 11 light](docs/screenshots/light.png) **Windows 11 light** | ![Windows 10](docs/screenshots/win10.png) **Windows 10** |
| ![Windows 7](docs/screenshots/win7.png) **Windows 7** | ![Windows XP](docs/screenshots/xp.png) **Windows XP (blue)** |
| ![Windows 2000](docs/screenshots/win2000.png) **Windows 2000** | ![Mac-style light](docs/screenshots/mac.png) **Mac-style (light)** |

Also: Windows 11 following Windows' own light or dark setting, Windows 8, and Windows XP in olive green and silver.
The Mac-style themes use the [Inter](https://rsms.me/inter/) font, as Apple's own font may not be used outside Apple's platforms.

## Status and support

Saddlebag is a hobby project, built for one household and shared in case it's useful to someone else.

- It's young: expect rough edges, and keep your mail on the server (IMAP) rather than only in Saddlebag.
- Stuck? [SUPPORT.md](SUPPORT.md) has answers to the common problems.
- Bug reports are welcome as [issues](https://github.com/MikeMc728/Saddlebag/issues), but there's no promise of a fix or a reply.
- Want to help? See [CONTRIBUTING.md](CONTRIBUTING.md).
- Found a security problem? Please don't open an issue: see [SECURITY.md](SECURITY.md).
- It comes with no warranty (see the [licence](LICENSE)).

## Your data

Each Windows user has their own accounts and mail in `%LOCALAPPDATA%\Saddlebag`:

| File | What |
| --- | --- |
| `messages\ab\cd\<sha256>.eml` | the mail itself: one plain `.eml` file per message, stored once and never changed |
| `index.db` | SQLite index of folders, flags, threads and search (can be rebuilt from the mail and the servers) |
| `accounts.json` | account settings (no passwords) |
| `secrets.json` | passwords, encrypted with Windows DPAPI for this Windows user on this PC |
| `microsoft-signin.bin` | Microsoft sign-in tokens, encrypted the same way |
| `settings.json` | layout, theme and other preferences |
| `logs\` | monthly log files |

Passwords can't be read on another PC or by another Windows user, so set up accounts again after moving.
**Portable mode**: put an empty `portable.txt` next to `Saddlebag.exe`, and data goes in a `Data` folder beside it.

**Privacy**: Saddlebag has no telemetry. Besides your mail servers, it only contacts:

- GitHub, to check for updates;
- your contacts server, if you turn on contacts sync;
- Microsoft, when you sign in with a Microsoft account;
- a newsletter's unsubscribe address, when you choose to unsubscribe.

## Build

Needs the .NET 10 SDK on Windows.

```powershell
dotnet build Saddlebag.sln
dotnet test
dotnet run --project src/Saddlebag.App
```

`tools/Saddlebag.Cli` is a command-line tool for testing and troubleshooting (`accounts`, `test <account>`, `sync`,
`folders`, `search`, `tb-analyze`, …). It never prints passwords.

The screenshots come from a throwaway data folder filled with made-up mail. To make them again:

```powershell
$env:SADDLEBAG_DATA = "$env:TEMP\saddlebag-demo"   # an empty folder; your own data is never touched
dotnet run --project tools/Saddlebag.Cli -- demo-seed
# then start the app with SADDLEBAG_SHOWCASE=<file.png> (and SADDLEBAG_SHOWCASE_OPEN=<subject>):
# it opens that message, saves a picture of the window and closes.
```

### Microsoft sign-in in your own build

"Sign in with Microsoft" needs a Microsoft app registration's client ID: a public ID, not a secret. Official
releases have one built in. For your own build, register an app at [entra.microsoft.com](https://entra.microsoft.com):

1. Go to App registrations, then New registration.
2. For account types, choose "Accounts in any organizational directory and personal Microsoft accounts".
3. For the redirect URI, choose "Public client/native (mobile & desktop)" and enter `http://localhost`.
4. Put the Application (client) ID in `MicrosoftAuth.BuiltInClientId`, or in `"MicrosoftClientId"` in `settings.json`.

You don't need to add any API permissions: Saddlebag asks for IMAP and SMTP access when you sign in.

### Releases (maintainer)

`tools/release.ps1` builds the app and the installer (WiX, in `installer/`). It then signs the installer with the release
key, which is kept outside the repository; installed copies trust only that key (`Updater.ReleaseKey`). With
`-Install` it installs the result on this PC. With `-Publish` it pushes and creates a GitHub release, which needs the
[GitHub CLI](https://cli.github.com). Adding `-Winget` then sends the new version to winget
(`packaging/winget` holds the manifest templates; needs [wingetcreate](https://github.com/microsoft/winget-create)).

## Layout

- `src/Saddlebag.Core`: storage (`BlobStore`, `MailIndex`), sync (`ImapSyncer`, `SyncService`, `MailActions`), rules, import, rendering, security.
- `src/Saddlebag.App`: the WPF app.
- `tests/Saddlebag.Core.Tests`: unit tests.
- `installer/`: the Windows installer.
- `tools/`: command-line tool and scripts.

## Licence

[MIT](LICENSE). The bundled Inter font is under the [SIL Open Font License](src/Saddlebag.App/Fonts/Inter-LICENSE.txt).
