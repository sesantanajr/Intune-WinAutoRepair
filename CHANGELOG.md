# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses [Semantic Versioning](https://semver.org/).
*Português: o resumo em português de cada versão está logo abaixo da versão em inglês.*

## [3.0.0] - 2026-12-12

### Breaking
- **Windows 11, version 24H2 (build 26100) or later, 64-bit only.** The MSI has a launch condition on the build number (verified in CI on Windows Server 2022, build 20348: installation fails with 1603) and the ADMX `supportedOn` text says the same. Windows 10 and earlier Windows 11 releases stay on 2.1.x, which is no longer maintained.
- **The ADMX was rewritten: 8 policies in one flat category** (revision 3.0) replace the 16 policies in 8 categories of 2.x. Policy and registry value names changed, so **2.x policy values are ignored** and the settings must be configured again. Intune cannot replace an imported ADMX in place: remove the profiles that use the old template, delete it, import the 3.0 files and recreate the profile.
- **English-only ADML.** `ADMX/pt-BR/WinAutoRepair.adml` was removed (Intune imports only en-US anyway); policy and option names are English in Intune and in Group Policy.
- **Removed options became fixed engine defaults** (`EngineDefaults`) or were folded into the new policies:
  - maintenance window, the restart policy (the agent now **never restarts the device**; it raises event 1004 instead), the *Resilience* settings (catch-up stays in *Maintenance schedule*; resume attempts = 3, post-boot delay = 5 min, catch-up age = 30 days), repair strategy and the separate DISM, SFC and WinSxS cleanup policies (timeouts DISM 150 min, SFC 120 min, `cleanmgr` 60 min, component cleanup 120 min, cycle limit 480 min, at least 1 GB free on the system drive, below-normal priority, component cleanup at most every 7 days);
  - logging options (the folder is always the Intune Management Extension logs folder; 5 MB per file with 4 archives; the Event Log is always written);
  - the 28 `cleanmgr` handler toggles and the profile-cleanup policy, replaced by 8 cleanup groups in **Disk cleanup**;
  - self-update: mode (the agent always downloads and installs; `update --check` only validates), source type (now detected from the source), channel (pre-release), expected SHA-256, *require signature* (a signer thumbprint now implies a mandatory signature), proxy URL (the machine proxy is used) and the safeguard switches (power and metered-network conditions always apply). The self-update schedule is now part of the **Agent self-update** policy instead of a separate policy.
- Console output, log text, the status report and the summary are English (2.x used Portuguese). `WinAutoRepair-Summary.json` has `schemaVersion` `3.0`.

### Added
- **Native multi-profile disk cleaner.** Runs as SYSTEM over every profile in the registry `ProfileList` (local, domain and Entra ID accounts) and cleans temp folders, Edge/Chrome/Brave/Firefox caches (`Cache`, `Code Cache`, GPU and shader caches), the new Teams WebView cache, `INetCache`, per-user crash dumps, Windows Error Reporting queues, minidumps, `MEMORY.DMP`, live kernel reports, persisted CBS logs, thumbnail and icon caches, DirectX, NVIDIA, AMD and Intel shader caches, the Windows Update download cache (only when servicing is idle and no restart is pending) and the Recycle Bin of every fixed drive **by deletion date** (`$I` metadata). It skips files in use, files newer than the minimum age (by the newer of creation and last write time), and never follows symbolic links or junctions. *Audit only* measures without deleting. The Disk Cleanup (`cleanmgr /sagerun:4242`) handlers of the enabled groups still run afterwards.
- **Disk cleanup groups** (policy 6): temporary files, browser caches, Windows Update files and component store cleanup, error reports and logs, system caches, Recycle Bin (with a minimum age in days) and the opt-in *Previous Windows installation*, *Old driver packages* and *Reset base*, plus the minimum file age.
- **Verified repair flow:** `DISM /RestoreHealth` (with repair source and `/LimitAccess`), `SFC /scannow`, a second SFC pass when the first repaired files or could not repair everything, and component store cleanup afterwards. The repair is deferred while a restart is pending and runs after the next boot; on a metered network without a local source DISM only scans; less than 1 GB free on the system drive stops the repair with a clear failure.
- **Job Object for DISM, SFC and `cleanmgr`:** hidden, below-normal priority for every descendant (including `DismHost.exe`), and the whole tree is killed on timeout, service stop or if the agent dies. A cycle interrupted by a restart, shutdown or service stop resumes from its step checkpoints (maximum 3 attempts).
- **Uninstall protection** (policy 8). With the policy enabled and a password set, the MSI runs `WinAutoRepair.exe uninstall-check` as a deferred SYSTEM custom action before anything is removed; a missing or wrong password fails the uninstall with 1603 and rolls it back. The policy value is either the password or `sha256:<hex>`; upgrades and self-updates are never blocked. The service restricts `HKLM\SOFTWARE\Policies\WinAutoRepair\UninstallProtection` to SYSTEM (full control) and Administrators (read). `UNINSTALL_PASSWORD` is a hidden, secure MSI property and does not appear in the MSI log; `Intune/Win32App/Uninstall-WinAutoRepair.ps1` takes `-Password`.
- **New events:** `1004` (a restart is required; the agent never restarts the device), `1022` (uninstall blocked), `1023` (uninstall authorized).
- **Self-update:** the source type is detected automatically (GitHub `owner/repo`, HTTPS URL to `.msi` or `.json`, or UNC path or folder) and a **signer thumbprint** pins the Authenticode certificate.
- `tools/Build-Release.ps1 -Version x.y.z` to build a newer test package (used by CI for the 3.0.0 to 3.0.1 self-update test).
- CI end-to-end tests on a real Windows build 26100 as SYSTEM (cleanup across a second profile with protected items, audit mode, a corrupted protected file repaired by SFC after the service is stopped in the middle of DISM, single-cycle mutex, self-update with a tampered package rejected first, uninstall protection) and a negative install test on build 20348. The xUnit suite has 26 tests.
- Documentation: README, architecture, security policy and policy reference rewritten for 3.0, one file per language (English first, then Brazilian Portuguese: `README.md`/`README.pt-BR.md`, `docs/ARCHITECTURE.md`/`docs/ARCHITECTURE.pt-BR.md`, `docs/POLICIES.md`/`docs/POLICIES.pt-BR.md`), with a new cover and real screenshots: the Intune admin center, and the Group Policy editor, Services console, Registry Editor, console output and CMTrace log captured on a `windows-2025` runner with the 3.0.0 MSI and templates (`.github/workflows/screenshots.yml`). The policy reference is generated from the ADMX/ADML (`tools/New-PolicyReference.py`, with `--check` for CI).

### Changed
- **Operation modes:** *Full* (cleanup, then repair), *Repair only*, *Disk cleanup only* and *Audit only* (`DISM /ScanHealth`, `SFC /verifyonly` and a cleanup estimate; nothing is changed). They apply to scheduled runs and to **Run maintenance now**.
- **Cycle order:** native cleanup, `cleanmgr` handlers, DISM, SFC (and second pass), component store cleanup.
- **The Disk Cleanup handlers (`cleanmgr`) run only inside the SYSTEM service.** `cleanmgr` is built for an interactive user and waited forever on a hidden window when started from an administrator console (found in CI). A console `WinAutoRepair.exe run` now reports the step as skipped ("Disk Cleanup handlers run only in the SYSTEM service (use 'WinAutoRepair.exe trigger').") and still runs the native cleaner and the component store cleanup. *Previous Windows installation* and *Old driver packages* have no native cleaner and are carried out by those handlers only, so they take effect for runs started by the service (schedule, *Run maintenance now*, `trigger`).
- **A forced run resumes forced.** A run started with *Ignore power and network conditions* (or `run --force`) that is interrupted by a service stop, shutdown or restart resumes with the same bypass (`ActiveBypassSafeguards` in the checkpoint). A scheduled run resumes under the normal conditions. The bypass also skips the pending-restart deferral and the 1 GB free-space check.
- **Command behavior, as implemented:** `trigger`, `update --check` and `update --now` work even when the related policy is not enabled; `run` needs *Enable automatic maintenance* unless `--force` is given; a scheduled self-update always waits on metered networks and honors the power conditions, while `update --now` skips both and only waits for a running maintenance cycle.
- **SFC results** are read first from the language-neutral `[SR]` lines of `CBS.log`; the console text (English and Portuguese) is only a fallback.
- **Self-update** keeps its own schedule (default weekly on Tuesday at 12:00 with a random delay of up to 120 minutes) but always waits during maintenance and honors **Power and network conditions**. Candidate packages must have the product `ProductName` (`WinAutoRepair`) and `UpgradeCode`, a `ProductVersion` equal to the announced version, and be newer than the installed version (or equal to the pin). A package with neither a published SHA-256 nor a valid signature is rejected with an error that says what to publish (`SHA256SUMS.txt` or a `.sha256` file next to the MSI, a manifest with the SHA-256, or a signed package with the signer thumbprint set).
- `Detect-WinAutoRepair.ps1` requires version 3.0.0.0 or later; the Remediations and Custom compliance scripts describe 3.0.
- ADMX/ADML revision **3.0**, `supportedOn` *Windows 11, version 24H2 or later, with the WinAutoRepair 3.0 agent installed*.
- CI and release workflows run on `windows-2025` (build 26100).

### Fixed
- **Disk cleanup did not clean user profiles.** The default cleanup ran `cleanmgr /sagerun` as SYSTEM, which only sees the SYSTEM profile, so user temp folders, browser caches, crash dumps and the users' Recycle Bins stayed on disk (2.x had a separate opt-in profile cleanup limited to temp folders, the Recycle Bin and the update cache). The native cleaner now covers every profile by default.

### Security
- Uninstall protection: tamper resistance against users and accidental removal (see [SECURITY.md](SECURITY.md) for the threat model and its limits: it is not a boundary against local administrators).
- The uninstall password never appears in the MSI log (hidden property, hidden custom action target), `WinAutoRepair.exe policy` or `status`; the policy value may be stored as a SHA-256 hash and is compared in constant time.
- `WinAutoRepair.exe uninstall-check` must run elevated (Administrator or SYSTEM). The protected policy key is unreadable for anyone else, which would otherwise look like "not configured" and answer "allowed"; the command exits with 5 instead.
- Self-update packages are downloaded to a folder restricted to SYSTEM and Administrators and installed only after SHA-256 and/or Authenticode verification, a `ProductName` and `UpgradeCode` match and a version check; downgrades are never installed; HTTPS-only transport, including after redirects. The official releases are not Authenticode-signed: with the default source the evidence is the SHA-256 published in the same release (see [SECURITY.md](SECURITY.md#self-update-integrity) for how to pin your own signer).

### Resumo em português (3.0.0)
- **Quebra de compatibilidade:** somente **Windows 11 24H2 (build 26100) ou posterior, 64 bits**. O MSI recusa builds mais antigos (verificado no CI com o Windows Server 2022, build 20348).
- **ADMX reescrito: 8 políticas em uma categoria**, ADML somente em inglês (o ADML pt-BR foi removido). **Os valores de política da 2.x são ignorados**: configure novamente. No Intune, remova os perfis que usam o modelo antigo, exclua o modelo e importe os arquivos da 3.0. Opções removidas viraram padrões fixos do mecanismo; o agente **nunca reinicia o dispositivo** (evento 1004 avisa quando um reinício é necessário).
- **Novo:** limpador nativo de **todos os perfis de usuário** (temporários, caches de navegadores, crash dumps, WER, miniaturas, shaders, Lixeira pela data de exclusão), reparo verificado (DISM, SFC e segunda passada, adiado com reinício pendente, retomada por checkpoints, árvore de processos em Job Object) e **proteção contra desinstalação** por senha ou `sha256:<hex>` (erro 1603 sem a senha; eventos 1022/1023; o script do Intune aceita `-Password`).
- **Correção:** a limpeza de disco não limpava os perfis dos usuários porque o `cleanmgr` roda como SYSTEM e só enxerga o perfil do SYSTEM.
- **Comportamento final:** os manipuladores da Limpeza de Disco (`cleanmgr`) rodam **somente dentro do serviço SYSTEM** (um `run` em console os ignora e ainda executa o limpador nativo); uma execução forçada (*Ignore power and network conditions* ou `run --force`) interrompida é **retomada com o mesmo bypass**; `uninstall-check` exige prompt elevado (código 5); a autoatualização confere também o `ProductName` do MSI. As versões oficiais não têm assinatura Authenticode (a evidência é o SHA-256 da própria versão).
- **Segurança, testes e documentação:** modelo de ameaças da proteção contra desinstalação e da autoatualização no `SECURITY.md`; CI de ponta a ponta como SYSTEM em Windows build 26100 (limpeza real, reparo real do SFC, autoatualização 3.0.0 para 3.0.1, desinstalação protegida); README, arquitetura e referência de políticas atualizados, um arquivo por idioma, com capa nova e capturas de tela reais.

## [2.1.0] - 2026-12-11

### Fixed
- **Maintenance no longer requires AC power by default.** In 2.0 `Safeguards\RequireAcPower` defaulted to `true`, so a device with the *Safeguards* policy *Not configured* or *Disabled* never ran on battery. The engine default is now `false`; on battery the cycle waits only while the charge is below **20%** (`MinBatteryPercent`, previously 40%, now accepts `0` = no minimum).
- Deferral log/event spam: the deferral reason no longer embeds the current battery percentage, so a laptop discharging from 19% to 5% logs a single deferral instead of one per percent.
- Metered connection detection used only cellular (WWAN) adapters; it now reads the Windows connection cost (`INetworkCostManager`: metered Wi-Fi/Ethernet, tethering, roaming, over data limit), with the WWAN check as fallback.
- *Monthly (fixed day)* treated days 29–31 as "last day of month". Day 30 now runs on the 30th; only months shorter than the configured day use their last day.
- The MSI documented a delayed automatic start but installed an *Automatic* service; it now sets `DelayedAutoStart` (install and repair).
- `status` showed the next run without the device's jitter; it now shows the real start time.

### Added
- **Agent self-update (policy category 08).** The service can check, download, validate and install newer `WinAutoRepair.msi` versions on its own schedule:
  - Sources: **GitHub Releases** (official repository or any `owner/repo`, stable or pre-release channel, optional version pin), **HTTPS URL** (direct `.msi` or JSON manifest) and **file share / UNC / local folder**.
  - Release lookup reads the `WinAutoRepair-update.json` release asset first (no GitHub API rate limit) and falls back to the REST API.
  - Integrity: SHA-256 from the policy, the manifest, `SHA256SUMS.txt` or `<file>.sha256`, and/or a valid Authenticode signature (`WinVerifyTrust`), with optional *Require signature* and signer-thumbprint pinning. Packages without integrity evidence are rejected.
  - Package checks: MSI `ProductName` and `UpgradeCode` must match the product, `ProductVersion` must be newer than the installed version (or equal the pinned version), size limit 100 MB, HTTPS only (also after redirects).
  - Download to `%ProgramData%\WinAutoRepair\Updates` (ACL: SYSTEM and Administrators only) and silent `msiexec /i /qn /norestart` with a verbose log; the new version confirms the result after restart.
  - Independent schedule (`SelfUpdate\Schedule`, default weekly on Tuesday 12:00 + up to 120 min jitter), safeguards and metered-network deferral, catch-up of missed windows, never runs during a maintenance cycle.
  - Failure handling: retry with backoff for transient errors, `1618` (another installation in progress) retried after 30 minutes, a version that fails twice is skipped until a newer one is published, 45-minute install watchdog.
  - Mode *Check and report only* for audit rings.
  - New events **1030** (update available), **1031** (updated), **1032** (installing), **1033** (update failed), **1034** (package rejected).
- CLI: `WinAutoRepair.exe update [--check] [--json]` (exit `0` up to date, `10` update available, `1` failure) and `update --now`; `status` shows the self-update state.
- New schedule frequency **Every N hours** (1–168) for maintenance and self-update.
- New safeguard **Pause while Battery Saver is on**.
- `Intune/Win32App/Uninstall-WinAutoRepair.ps1`: uninstalls by **UpgradeCode**, so the Win32 app uninstall keeps working after the agent updated itself (the product code changes on every version). Packaged inside the `.intunewin`.
- Release asset `WinAutoRepair-update.json` (version, MSI URL, SHA-256) published by `tools/Build-Release.ps1 -Repository`.
- English policy reference (`docs/POLICIES.md`) and Portuguese reference (`docs/POLICIES.pt-BR.md`), both generated from the ADMX/ADML; English README with Portuguese translation, bilingual wiki, `SECURITY.md`.
- Unit tests for power gating, scheduling, policy loading, version/manifest/checksum parsing and the complete self-update state machine (install, reconcile, rejection, retries); Pester tests for self-update from a local share, tampered checksum rejection, delayed start and uninstall by UpgradeCode.

### Changed
- ADMX/ADML revision **2.1** (`minRequiredRevision` 2.1). Existing 2.0 policy values are unchanged and keep working. In Intune an imported ADMX cannot be replaced in place (see the wiki page *Upgrading from 2.0*).
- MSI: version single-sourced from `Directory.Build.props` (assemblies, MSI, update manifest; tests fail on drift); launch conditions for 64-bit Windows 8.1/Server 2012 R2 or later and .NET Framework 4.8; codepage 1252; `INSTALL_LOCAL_ADMX` remembered across upgrades; the IME logs folder is never removed on uninstall; same-version reinstall is no longer treated as an upgrade.
- `Detect-WinAutoRepair.ps1` detects by minimum version (≥ 2.1.0.0), compatible with self-update.
- Custom compliance remediation text no longer tells users to keep the device on AC power.
- Release workflow checks that the tag matches `Directory.Build.props`; CI collects uninstall logs.

### Resumo em português (2.1.0)
- **Correção:** a manutenção **não exige mais tomada por padrão**. Com a política *Salvaguardas* não configurada ou desabilitada, o ciclo roda na bateria e só espera abaixo de **20%** de carga. *Exigir energia AC* continua disponível, além da nova opção *Pausar com Economia de Bateria ativa*.
- **Novo:** **autoatualização do agente** (categoria 08) com agenda própria (diária, dias da semana, semanal, quinzenal, mensal ou a cada N horas), origem GitHub Releases, URL HTTPS/manifesto JSON ou compartilhamento de rede, validação SHA-256/Authenticode/UpgradeCode/versão, eventos 1030–1034 e comandos `update --check` / `update --now`.
- **Novo:** frequência *A cada N horas*; detecção de rede limitada pelo custo de conexão do Windows; dia fixo mensal exato; adiamentos sem repetição no log; `status` mostra o horário real com jitter.
- **MSI:** início automático atrasado de fato, condições de .NET 4.8 e Windows 64 bits, versão única em `Directory.Build.props`, `INSTALL_LOCAL_ADMX` lembrado em upgrades, script de desinstalação por UpgradeCode para o Intune.
- **Documentação:** README em inglês e português, wiki bilíngue, referência de políticas nos dois idiomas e `SECURITY.md`.

## [2.0.0] - 2026-12-07

### Refatorado (Arquitetura Nativa MSI + Serviço Windows + ADMX v2.0)
- **Instalador Windows Installer 64-bit (`WinAutoRepair.msi`, WiX Toolset v5)**:
  - Implantação nativa no Microsoft Intune (LOB MSI direto ou Win32 `.intunewin` com detecção automática de `ProductCode`) e em GPO (*Software Installation*), sem necessidade de scripts de instalação.
  - Suporte transacional a `MajorUpgrade` (preservando histórico entre versões), rollback automático, registro nativo da fonte `WinAutoRepair` no Windows Event Log e propriedade opcional `INSTALL_LOCAL_ADMX=1`.
- **Serviço Windows Nativo + CLI (`WinAutoRepair.exe`, C# `.NET Framework 4.8` x64, zero dependências externas)**:
  - Executa silenciosamente na Sessão 0 como `NT AUTHORITY\SYSTEM`, imune a bloqueios de `ExecutionPolicy` do PowerShell, AppLocker de scripts ou Constrained Language Mode.
  - Monitoramento em tempo real de `HKLM\SOFTWARE\Policies\WinAutoRepair` via Win32 `RegNotifyChangeKeyValue` (< 1s de reação a políticas do Intune/GPO e tokens sob demanda).
  - Tratamento nativo de eventos de energia (`OnPowerEvent` para despertar de suspensão/hibernação/Inicialização Rápida e conexão de fonte AC) e desligamento (`OnShutdown` com salvamento limpo de estado).
  - **Step-Level Checkpoint Journal**: retomada inteligente pós-reinício a partir da etapa exata interrompida, sem repetir etapas já concluídas no mesmo ciclo, com proteção anti-loop (`MaxResumeAttempts`).
  - CLI integrada no mesmo executável: `WinAutoRepair.exe status [--json]`, `policy [--json]`, `trigger`, `run [--force] [--audit|--repair-only|--cleanup-only]` e `version`.
- **Templates `WinAutoRepair.admx` e `WinAutoRepair.adml` (`en-US` e `pt-BR`) redesenhados (Revisão 2.0)**:
  - 14 políticas corporativas organizadas em 7 categorias claras, com semântica tri-estado explícita (*Não configurada* / *Habilitada* / *Desabilitada*) em todas as políticas.
  - Novos recursos de política: Modo Auditoria (*ScanHealth + VerifyOnly*), 5 frequências de agendamento (Diária, Semanal, Quinzenal, Mensal por dia fixo/último dia e Mensal por N-ésima ocorrência de dia da semana pós-*Patch Tuesday*), Janela de Manutenção horária, proteção de rede tarifada (4G/5G), controle de prioridade de CPU (`BelowNormal`/`Idle`/`Normal`), estratégia inteligente `Limpeza -> DISM -> SFC` ou `Inteligente Adaptativo`, 28 categorias do `cleanmgr` e limpeza multiusuário de perfis.
- **Logs e Telemetria no Intune (IME)**:
  - Gravação padrão direta em `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs`: `WinAutoRepair.log` (CMTrace UTF-8 BOM), `WinAutoRepair-DISM.log` (`/LogLevel:3`), `WinAutoRepair-SFC.log` (`[SR]` do `CBS.log`) e `WinAutoRepair-Summary.json` (esquema v2.0).
- **Testes e Automação**:
  - Suíte xUnit C# (`WinAutoRepair.Core.Tests`) validando paridade bidirecional 100% entre ADMX, ADML (`en-US` e `pt-BR`) e esquema C#, matemática das 5 frequências e retomada por checkpoint.
  - Suíte Pester de integração real do MSI e do Serviço Windows em Windows Server 2022 e 2025.
