# Signing the Windows installers

The installers are signed with the Certum "Open Source Code Signing in the cloud" certificate (SimplySign).
The private key stays in Certum's cloud; signing is done from GitHub Actions by [ssign](https://github.com/Le-Syl21/ssign)
(an independent, unofficial client of the SimplySign API; pinned to one version in the workflow).

## For every release

1. Publish the release as usual (a `vX.Y.Z` tag: `build.yml` attaches the unsigned installers).
2. Actions -> **Sign Windows installers** -> *Run workflow*, version `X.Y.Z`.
3. The job pauses for approval (environment `signing`): approve it. It signs both installers and replaces them in the release.

To only check that signing works, run it with *upload* switched off: the signed files stay as the workflow artifact.

## One-time setup (done)

- Secret `SIMPLYSIGN_OTPAUTH`: the `otpauth://` link from the SimplySign QR code (the secret behind the authenticator codes).
  Treat it like a private key: whoever has it can sign as us until the QR code is re-issued by Certum.
- Variable `CERTUM_EMAIL`: the SimplySign account e-mail.
- Environment `signing` with a required reviewer.

If the secret leaks: Certum panel -> the certificate -> "Odzyskaj dostęp", re-activate the app, replace the secret.

## Notes

- The certificate is valid until 2027-12-02; renew it before that.
- The timestamp (time.certum.pl) keeps the signature valid after the certificate expires.
- SmartScreen reputation builds up over time even for a signed file.
- The installer for Windows XP/Vista is signed with SHA-256 too; those systems cannot verify it, but still run the file.
