# Security

Saddlebag handles your mail and your passwords, so security problems matter. Thanks for taking the time to report one.

## Reporting a problem

Please **don't** open a public issue. Report it privately instead, through GitHub:
[Report a vulnerability](https://github.com/MikeMc728/Saddlebag/security/advisories/new) (the Security tab, then
"Report a vulnerability").

Say what you found, how to reproduce it, and which version you used (Settings shows it). This is a hobby project, so a
reply may take a few days. Please give a reasonable time for a fix before you publish details.

## What's most important

- **Updates**: installed copies download new releases from GitHub and must refuse any installer not signed with the
  project's release key. Anything that gets round that check is serious.
- **Reading mail**: messages are shown in WebView2 with scripts off and remote content blocked until allowed. A message
  that runs script, loads remote content without permission, or reaches local files is a problem.
- **Stored secrets**: passwords and Microsoft sign-in tokens are encrypted with Windows DPAPI for the current Windows
  user. Anything that writes them out in plain text (files, logs, the command-line tool) is a problem.
- **Phishing warnings**: mail that should be flagged and isn't is worth reporting too, but publicly as an ordinary issue is fine.

## Supported versions

Only the latest release. Saddlebag updates itself, so fixes reach everyone through a new release.
