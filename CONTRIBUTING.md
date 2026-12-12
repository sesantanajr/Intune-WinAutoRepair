**English** · [Português (Brasil)](CONTRIBUTING.pt-BR.md)

# Contributing

Thanks for taking the time to improve WinAutoRepair.

## Reporting problems

Open an [issue](https://github.com/sesantanajr/Intune-WinAutoRepair/issues/new/choose) with the agent version, the Windows build, how the policies are delivered and the relevant part of `WinAutoRepair.log`. Remove device, user and tenant names first. Security problems go through the [security policy](SECURITY.md), not through issues.

## Changing the code

The repository builds on Windows with the .NET 8 SDK:

```powershell
dotnet test tests\WinAutoRepair.Core.Tests
.\tools\Build-Release.ps1 -OutputDirectory .\dist
```

`Build-Release.ps1` produces the MSI, the `.intunewin` package, the ADMX/ADML files, the ZIP files, the self-update manifest and `SHA256SUMS.txt`. The unit tests also run on Linux and macOS with the .NET 10 SDK (`dotnet test tests/WinAutoRepair.Core.Tests`). The end-to-end tests in `tests/Integration.Windows.Tests.ps1` install the MSI and change the machine, so they only run in CI on a disposable GitHub-hosted runner.

A few rules keep the agent predictable on managed devices:

- The agent never shows a window, never prompts and never restarts the device.
- Everything it does is controlled by the eight ADMX policies. A new setting needs an ADMX element, an ADML label and help text, a default and range in `PolicyModel.cs`, a unit test, a regenerated `docs/POLICIES.md` (`python3 tools/New-PolicyReference.py`) and an update to the wiki page of that policy. [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) has the full list.
- Cleanup only deletes what a cleanup group describes. Anything that cannot be rebuilt by Windows or an application stays.
- PowerShell scripts must run in Windows PowerShell 5.1 as SYSTEM and pass PSScriptAnalyzer with the settings in this repository.

Pull requests run the unit tests, build the MSI and run the end-to-end tests on Windows Server 2025 (build 26100). A separate job checks that the MSI refuses to install on Windows Server 2022.
