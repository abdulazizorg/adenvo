# Contributing to Adenvo Frame

Bug reports, fixes and small, complete features are welcome.

## Report a bug

Open an issue with the steps to reproduce it, what you expected, what happened, your Windows version, and the FFmpeg
version shown at the bottom right of the editor. Remove private file names and footage before attaching anything.
Report security problems as described in [SECURITY.md](SECURITY.md).

## Make a change

1. For anything larger than a small fix, open an issue first so the approach can be agreed.
2. Set up the project with `setup.ps1` (see [docs/BUILDING.md](docs/BUILDING.md)).
3. Make the change on a branch and add a test that fails without it.
4. Run both test projects.
5. Open a pull request that says what changed, how you checked it, and what it does not cover.

## Rules the code relies on

- Every edit goes through the command engine in `Adenvo.Frame.Core`. It must validate its input and support undo.
- Preview and export must give the same picture and timing. Add a test when you touch either.
- Do not add a control until it changes the engine and is saved in the project.
- Use integer frames and `Rational` frame rates for timeline positions, not floating-point seconds.
- Keep decoding and rendering off the UI thread.
- Project files, scripts and media are untrusted input. Start processes with argument lists, never a shell string.
- When the project format changes, raise the schema version and test the migration.

Pin new packages in `Directory.Packages.props` and record their licence in
[docs/DEPENDENCIES.md](docs/DEPENDENCIES.md). Do not copy code whose licence is unknown or incompatible with Apache-2.0.
Update [docs/STATUS.md](docs/STATUS.md) when a feature's status changes.

Never commit API keys, passwords, personal media or project files.

Contributions are accepted under the [Apache License 2.0](LICENSE).
