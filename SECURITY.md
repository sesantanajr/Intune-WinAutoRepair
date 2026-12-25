**English** · [Português (Brasil)](SECURITY.pt-BR.md)

# Security policy

## Supported versions

| Version | Supported |
|---|---|
| 1.2.x | Yes |
| 1.1.x | No, update to 1.2 |

Security fixes are released as a new 1.2.x version.

## Reporting a vulnerability

Do not open a public issue for a security problem. Report it privately through GitHub: [Security > Report a vulnerability](https://github.com/sesantanajr/Intune-WinAutoRepair/security/advisories/new).

Include the agent version, the Windows build, the policy configuration involved (an export of `HKLM\SOFTWARE\Policies\WinAutoRepair` without the uninstall password), the steps to reproduce and the impact you observed. You should get an acknowledgement within 7 days. Fixes are published as a new release, described in the [changelog](CHANGELOG.md) and in a GitHub security advisory.

## Threat model

WinAutoRepair is a Windows service that runs as LocalSystem on every managed device. The points below describe what it trusts and where its protection ends. The wiki page [Security](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Security) has the details.

**What runs as SYSTEM**

- The service, and the tools it starts by full path from `%SystemRoot%\System32`: `dism.exe`, `sfc.exe`, `cleanmgr.exe`, `chkdsk.exe` (only with **Check the file system first**), `msiexec.exe` (self-update only) and `taskkill.exe` (only when the Job Object cannot end a tool). Arguments are passed without a shell. The agent runs no PowerShell.
- The MSI custom actions `uninstall-check` and `cleanup-uninstall`, as deferred actions without impersonation.
- The agent opens no network port and sends no telemetry.

**What it trusts**

- `HKLM\SOFTWARE\Policies\WinAutoRepair`, written by Intune or Group Policy. Only SYSTEM and administrators can write it. Every value is still checked against a schema: numbers are clamped, malformed values fall back to defaults. The two settings that decide which code is installed are stricter: an update source or a signer thumbprint that cannot be right blocks every update until it is corrected.
- `HKLM\SOFTWARE\WinAutoRepair`, its own state key, writable only by SYSTEM and administrators.
- The self-update source configured by policy, but only for packages that pass every check below.
- Nothing from user profiles. The cleaner treats user-writable folders as hostile: it never follows a junction or symbolic link, and opens, checks and deletes each file through the same handle, so a link swapped in between cannot redirect the delete.

**Local controls**

- The execution mutex `Global\WinAutoRepair.Execution` has a SYSTEM and Administrators DACL; a mutex with that name created by another account is ignored, so a standard user cannot block maintenance.
- The service DACL denies the user-defined control right to interactive and service logons, so only SYSTEM and administrators can send the `trigger` and `update --now` control codes. `run`, `trigger`, `update` and `uninstall-check` exit with 5 when not elevated.
- `policy`, `status`, `history` and the logs never print the uninstall password.
- To know whether the device is in use, the agent asks Windows which sessions are signed in and unlocked. It does not record who is signed in or what they do.

**Self-update**

The update source is a code-execution path: the service installs what it downloads. A package is installed only when:

- it came over HTTPS with HTTPS-only redirects, or from the configured share or folder, and is at most 100 MB;
- it matches the SHA-256 the source publishes (manifest, `SHA256SUMS.txt` or a `.sha256` file), or, when the source publishes no hash, carries a valid Authenticode signature from the certificate pinned by thumbprint in the policy. A package with neither is rejected. When a thumbprint is set, the signature is checked in addition to the hash;
- its `UpgradeCode`, `ProductName` and `ProductVersion` identify the announced WinAutoRepair version;
- it is newer than the installed version, or equal to the pinned version. Downgrades are refused.

It is downloaded to `C:\Program Files\WinAutoRepair\Updates`, which only SYSTEM and Administrators can write; a junction in its place is refused. Authenticode is checked with `WinVerifyTrust` without revocation checks.

Limits: a hash published by the same source as the MSI does not protect against a compromised source that publishes both. The official releases are not Authenticode-signed; their integrity rests on the SHA-256 in the release, HTTPS and who can publish to this repository. Since 1.2.0 each release file also has a build provenance attestation, which ties it to the commit and the workflow that built it. The agent does not check it; you can, with the GitHub CLI: `gh attestation verify WinAutoRepair.msi --repo sesantanajr/Intune-WinAutoRepair`. If that is not enough for you, host your own source, pin a version per ring, and sign your own builds with a pinned thumbprint.

**Uninstall protection is not a security boundary**

The **Uninstall protection** policy stops users and tools that do not know the password from removing the agent through Windows Installer. It does not stop a local administrator, who can take ownership of the policy key, stop or delete the service, or remove the files. Other limits:

- The `sha256:` form is an unsalted SHA-256. Use a long random password.
- The plain password appears in the uninstall command of the Intune Win32 app, and can appear in command-line auditing (event 4688) on the device. Limit who can read the app and rotate the password after a mass removal.
- With Group Policy, the value is stored in `Registry.pol` on SYSVOL, which every authenticated user in the domain can read.
- The protection is fail-open: **Not configured**, **Disabled**, an empty password or a device that has not yet received the policy can be removed normally.
- Until the service has applied the policy once (at most 30 seconds after it arrives), the policy key keeps the permissions it inherits from `HKLM\SOFTWARE\Policies`.

## Hardening checklist

1. In production rings, use **Pin to version (empty = latest):** and move the pin after validation, or use an update source you control.
2. For your own builds, sign the MSI and set **Signer certificate thumbprint (optional):**.
3. On file shares used as update or repair sources, grant read to the devices and write only to administrators.
4. Use **Uninstall protection** with a `sha256:` value, and limit who can read the Win32 app and the profile in Intune.
5. Monitor events 1022 (uninstall blocked), 1033 (update failed) and 1034 (update package rejected).
