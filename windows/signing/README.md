# Signing the Windows installers

The installers are built unsigned by CI (`.github/workflows/build.yml`). After a release is published, they are signed
by hand with the Certum certificate "Open Source Code Signing in the cloud" (SimplySign) and replaced in the release.
The private key stays in Certum's cloud and needs a one-time code from the phone for every signing session, so this step
cannot run unattended in CI.

## One-time setup (Windows PC or VM)
1. Install **SimplySign Desktop** (certum.eu > SimplySign) and log in with the SimplySign account e-mail; the certificate then
   appears in the Windows certificate store (current user > Personal).
2. Install the **Windows SDK** (only "Windows SDK Signing Tools for Desktop Apps" is needed) and **GitHub CLI** (`gh auth login`).

## For each release
1. Tag `vX.Y.Z`, wait for the *Build installers* run to attach the installers to the release.
2. Log in to SimplySign Desktop (code from the phone), then:
   ```
   powershell -ExecutionPolicy Bypass -File windows\signing\sign-release.ps1 -Version X.Y.Z
   ```
   It downloads both Windows installers (x64 and the XP/Vista one), signs them (SHA-256, time-stamped by Certum), verifies
   the signatures and replaces the files in the release. `-NoUpload` only signs and keeps the files in the temp folder.

## Notes
- The publisher name shown by Windows is the certificate subject: "Open Source Developer Dmitrii Peregon".
- The timestamp keeps the signature valid after the certificate expires (365 days; renew with Certum).
- SmartScreen's reputation builds up with downloads; a new certificate may still show a warning for a while.
- Windows XP cannot verify SHA-256 signatures: the legacy installer is signed too, but XP will show it as before.
