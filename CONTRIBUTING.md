# Contributing

Thanks for wanting to help. Saddlebag is a hobby project, looked after by one person in their spare time, so here's
what to expect.

Everyone taking part is expected to follow the [code of conduct](CODE_OF_CONDUCT.md).

## Bugs and ideas

- **Bugs**: open an [issue](https://github.com/MikeMc728/Saddlebag/issues). Say what you did, what happened and what you
  expected, plus your Saddlebag version (Settings shows it) and the kind of mail account (Gmail, Outlook.com, your own
  server, ...). A log from `%LOCALAPPDATA%\Saddlebag\logs` helps; check it for addresses and subjects you'd rather not
  share before you attach it.
- **Ideas**: an issue is welcome too, but Saddlebag is deliberately small. Features most people won't use, or that need
  a server or an account of their own, are unlikely to be added.
- **Security problems**: please don't open an issue; see [SECURITY.md](SECURITY.md).

## Pull requests

- **Open an issue first** for anything bigger than a small fix, so we can agree on it before you spend time on it.
- **Keep it small**: one fix or feature per pull request, with no unrelated tidying or reformatting.
- **Tests must pass**: `dotnet build Saddlebag.sln` with no warnings you added, and `dotnet test`. Add a test in
  `tests/Saddlebag.Core.Tests` when you fix a bug in `Saddlebag.Core`. GitHub runs both on every pull request and
  shows the result on it.
- **Match the code around you**: C#, .NET 10, WPF. Comments say *why*, not what.
- **Privacy stays as it is**: no telemetry, no new outside services, and no remote content in messages without the
  reader's say-so. Passwords and tokens never go into logs, files or the command-line tool's output.
- **No promises**: a pull request may be merged, changed or closed, and replies can take a while.

By sending a pull request you agree that your contribution is licensed under the project's [MIT licence](LICENSE).

## Building

See [Build](README.md#build) in the README. Releases are built and signed by the maintainer only: merging a pull
request never sends an update to anyone by itself.
