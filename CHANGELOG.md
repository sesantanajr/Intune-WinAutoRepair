# Changelog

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
