# Security

Use local HTTP and casting on a trusted local network. Audio is served through a temporary local HTTP endpoint. Random URLs reduce accidental discovery but provide no authentication. Home Assistant bearer tokens are protected by Keychain on macOS and by Windows Data Protection on Windows. Use HTTPS with a trusted certificate for remote hubs. Authenticated API redirects are rejected. Discovery data is untrusted and cannot create credentials or native controls. See [PRIVACY.md](PRIVACY.md) for the data flow and certificate limitations.

Report a suspected vulnerability using the repository's **Security → Report a vulnerability** feature when available. If private reporting is unavailable, open an issue asking for a private contact method without including exploit details, credentials, audio, or personal network information.

This is an early release. It has not undergone an independent security audit. Keep operating system security protections enabled. Public macOS binaries should be Developer ID signed and notarized. Windows pull request installers are unsigned test builds. Review the source and build run before using a preview.
