**English** · [Português (Brasil)](CONTRIBUTING.pt-BR.md)

# Contributing

Thanks for taking the time to improve WinAutoRepair.

## Reporting problems

Open an [issue](https://github.com/sesantanajr/Intune-WinAutoRepair/issues/new/choose) with the agent version, the Windows build, how the policies are delivered and the relevant part of `WinAutoRepair.log`. Remove device, user and tenant names first. Security problems go through the [security policy](SECURITY.md), not through issues.

## Changing the code

The repository builds on Windows with the .NET 10 SDK:

```powershell
dotnet test tests\WinAutoRepair.Core.Tests
.\tools\Build-Release.ps1 -OutputDirectory .\dist
```

`Build-Release.ps1` produces the MSI, the `.intunewin` package, the ADMX/ADML files, the ZIP files, the self-update manifest and `SHA256SUMS.txt`. On Windows the unit tests run twice, on .NET Framework 4.8 (the runtime of the agent) and on .NET 10; on Linux and macOS they run on .NET 10 only. The end-to-end tests in `tests/Integration.Windows.Tests.ps1` install the MSI and change the machine, so they only run in CI on a disposable GitHub-hosted runner.

A few rules keep the agent predictable on managed devices:

- The agent never shows a window, never prompts and never restarts the device.
- Everything it does is controlled by the ten ADMX policies. A new setting needs an ADMX element, an ADML label and help text, a default and range in `PolicyModel.cs`, a unit test, a regenerated `docs/POLICIES.md` (`python3 tools/New-PolicyReference.py`) and an update to the wiki page of that policy. [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) has the full list.
- Cleanup only deletes what a cleanup group describes. Anything that cannot be rebuilt by Windows or an application stays.
- PowerShell scripts must run in Windows PowerShell 5.1 as SYSTEM and pass PSScriptAnalyzer with the settings in this repository.
- A fix comes with a test that fails without it.

Pull requests run the unit tests, build the MSI and run the end-to-end tests as SYSTEM on Windows Server 2025 (build 26100) and on Windows 11 on Arm. They install the published 1.1.0 first and let it update itself. A separate job checks that the MSI refuses to install on Windows Server 2022.

Larger decisions are recorded in [docs/decisions](docs/decisions), for example [why the agent is written in C#](docs/decisions/0001-csharp-or-rust.md).
