# Pilot acceptance checklist

Status: not executed on actual Windows 10/11 endpoints or a Microsoft Intune tenant.

Use disposable VMs with snapshots, not production machines. Use an isolated Intune device group. Record OS build, platform, UTC/local timestamps, policy and log files. No intentional corruption of system files is necessary.

| Test | Expected evidence |
|---|---|
| Import ADMX and en-US ADML | Available, no namespace or presentation errors |
| Assign device policy | Successful MDM profile and matching native HKLM values |
| Install and detect | Win32 success; task principal SYSTEM and 5-minute + boot triggers |
| Disabled / Not Configured | No new operation; existing servicing allowed to finish |
| Invalid days, invalid time | No servicing; error in log |
| SFC only, DISM only | Only selected utility runs |
| DISM + SFC | DISM precedes SFC; raw stdout and CBS reviewed |
| Cleanmgr with thumbnails only | Reserved StateFlags4871 only; no excluded category run; compare before/after free space |
| Reboot before scheduled time | No duplicate of completed prior slot |
| VM off during scheduled time | Due maintenance starts after power on |
| Reboot while maintenance runs | Unconfirmed stage retried; previously confirmed stages not repeated |
| Simulated exit 3010 in a test harness | No reboot initiated; next boot resumes |
| Simulated nonzero exit in test harness | Error log; retry not before 60 minutes |
| Concurrent starts | Task IgnoreNew / mutex; no duplicate repair |
| IME log directory absent | Logs in protected Program Files fallback |
| Non-admin user | Cannot modify engine/state; verify IME logs ACL |
| GPO application | HKLM settings match; no conflict with Intune |
| Upgrade / uninstall when idle | Files and task correctly updated/removed, logs retained |
| Upgrade / uninstall while running | No forced termination or replacement of in-use scripts |
| Windows 10 and Windows 11 | Each OS/build validated separately, including laptop power/sleep |
| Unassigned / removed policy | No new operation after registry policy removal |

Check servicing exit codes against native output; do not treat them as proof of repair. Review source availability for DISM under corporate WSUS/Windows Update policies. Test cleanup categories separately on the actual builds and with sufficient free disk space. Take screenshots of actual Intune import, configuration, device status, task properties and sample logs for publication after redacting device/user/tenant identifiers.
