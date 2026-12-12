# Changelog

All notable changes to this project are documented here. The format follows [Keep a Changelog](https://keepachangelog.com/en/1.1.0/) and the project uses [Semantic Versioning](https://semver.org/).
*Português: o resumo em português de cada versão está logo abaixo da versão em inglês.*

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
  - Package checks: MSI `UpgradeCode` must match the product, `ProductVersion` must be newer than the installed version (or equal the pinned version), size limit 100 MB, HTTPS only (also after redirects).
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
