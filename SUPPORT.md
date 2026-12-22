# Getting help

Saddlebag is a hobby project with no support desk, but most problems have a quick answer below. If yours isn't here,
open an [issue](https://github.com/MikeMc728/Saddlebag/issues/new/choose) (a reply may take a while).

## Common problems

**"Windows protected your PC" when installing**
The installer isn't code-signed yet, so SmartScreen doesn't know it. Choose **More info**, then **Run anyway**.

**Gmail won't sign in**
Gmail needs an [app password](https://myaccount.google.com/apppasswords) instead of your normal password, and app
passwords need 2-Step Verification turned on for the Google account. Paste the 16-letter app password into Saddlebag.

**Outlook.com or Hotmail: mail comes in, but sending fails with "535 Authentication unsuccessful"**
Microsoft has turned off sending through apps other than its own for some personal Outlook.com accounts, and there's no
setting to turn it back on. Clear the sending server in Accounts to make the account receive-only; replies then go
from another of your accounts.

**Microsoft 365 (work or school): "Need admin approval"**
Your organisation only lets its users approve apps it trusts. Ask your IT department to approve Saddlebag, or use
another mail program for that account.

**Clicking an email address on a website opens another program**
Windows only lets you choose your mail app yourself. In Saddlebag, open Menu > Settings > Default mail app and click
**Choose in Windows Settings**, then pick Saddlebag for MAILTO (email links) and .eml (saved emails).

**Pictures in a message don't show**
Remote images are blocked on purpose, because they're often used to track when you open a mail. Allow them for that
message, or for everything from that sender.

**Moving to a new PC**
Passwords are encrypted for your Windows user on your PC, so they can't be copied. Install Saddlebag on the new PC
and set up the accounts again; mail on the server (IMAP) comes back by itself. See
[Your data](README.md#your-data) for what's stored where.

**"Reconnecting…" under an account**
The connection dropped (the internet went down, or the PC woke from sleep). Saddlebag retries by itself and usually
gets back within seconds. If it can't reach the server for a few minutes, the line turns red and says since when.

**"Mailbox 90% full" under an account**
The server says the mailbox is nearly out of space; hover over the line for the figures. Once it's full, new mail
bounces back to the people sending it. Delete or archive old mail with big attachments, or ask your provider for
more space.

**A new theme didn't change anything**
Themes apply when Saddlebag starts: use **Restart now** in Settings.

**Updates**
Saddlebag checks GitHub for a new release when it starts, every hour, and when you switch back to it after a while. When there is one, a notification says
so and **Update** appears in the bottom corner. Click either to see what's changed, then **Update and restart**. Each
download is checked against the project's signature first, and after the restart a notification confirms the update.

**Uninstalling**
Use Settings > Apps in Windows. Your mail, accounts and settings stay in `%LOCALAPPDATA%\Saddlebag`; delete that
folder too to remove everything.

## Still stuck?

- **Something's broken**: open a [bug report](https://github.com/MikeMc728/Saddlebag/issues/new?template=bug_report.yml).
  The log in `%LOCALAPPDATA%\Saddlebag\logs` usually shows what went wrong; paste the relevant lines, minus anything
  private.
- **An idea**: open an [idea](https://github.com/MikeMc728/Saddlebag/issues/new?template=feature_request.yml).
- **A security problem**: report it privately, as [SECURITY.md](SECURITY.md) explains.
