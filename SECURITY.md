# Security

## Report a vulnerability

Please do not describe a vulnerability in a public issue. Use **Security › Report a vulnerability** on this repository's
GitHub page. If that button is not available, open an issue that only asks the maintainer for a private contact.

Include the affected version or commit, the steps to reproduce the problem and its impact. Do not attach private media.

Adenvo Frame is in early development, so only the latest commit on `main` receives fixes.

## Design

- The application code makes no network requests and stores no credentials.
- Project files, `.adenvo` packages and scripts are validated as untrusted input. Packages are checked for unsafe paths,
  unlisted files, and size or checksum mismatches.
- Adenvo Script only runs editing commands. It cannot start programs, open files or use the network.
- FFmpeg runs as a separate process started with an argument list, and media paths use the `file:` protocol.

FFmpeg decodes the media you import, so keep it up to date and be careful with files from people you do not trust.
