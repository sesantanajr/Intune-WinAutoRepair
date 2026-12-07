# Arquitetura Técnica — Intune-WinAutoRepair v2.0

## Por que um Serviço Nativo em MSI em vez de um Script PowerShell?

Políticas **ADMX/ADML** no Windows (tanto via **Microsoft Intune** quanto via **GPO**) são declarativas: o *Policy CSP* ou o cliente de Política de Grupo apenas grava valores em `HKLM\SOFTWARE\Policies\WinAutoRepair`. Para executar `dism.exe`, `sfc.exe` e `cleanmgr.exe` em background, é indispensável um agente residente no sistema operacional.

Em ambientes corporativos endurecidos (*hardened*), agentes baseados em scripts `.ps1` enfrentam obstáculos frequentes:

1. **Bloqueios de `ExecutionPolicy` (`AllSigned` / `Restricted`), AppLocker e WDAC (*Constrained Language Mode*)**.
2. **Falsos positivos de EDR/Antivírus** ao invocar `powershell.exe -WindowStyle Hidden -ExecutionPolicy Bypass` repetidamente por tarefas agendadas.
3. **Latência de sincronização** (depender de tarefas agendadas horárias para descobrir mudanças de política) e fragilidade caso alguém exclua tarefas manualmente no `taskschd.msc`.

Por isso, a versão **2.0** foi integralmente refatorada para um **binário nativo compilado 64-bit (`WinAutoRepair.exe`, C# sobre `.NET Framework 4.8`, presente nativamente em todas as edições do Windows 10, Windows 11 e Windows Server 2016–2025 sem exigir nenhum runtime extra)**, distribuído por um **instalador Windows Installer transacional (`WinAutoRepair.msi`, WiX Toolset v5)**.

---

## Componentes da Solução

```mermaid
flowchart TB
    subgraph Management["Camada de Gerenciamento"]
        INT["Microsoft Intune<br/>Import ADMX + LOB MSI / Win32 (.intunewin)"]
        GPO["Active Directory GPO<br/>Central Store ADMX + Software Installation MSI"]
    end

    subgraph Endpoint["Dispositivo Windows (Sessão 0 — NT AUTHORITY\\SYSTEM)"]
        MSI["Windows Installer (WinAutoRepair.msi)<br/>MajorUpgrade · Rollback · EventLog · App Paths"]
        REG_POL[("HKLM\\SOFTWARE\\Policies\\WinAutoRepair<br/>14 Políticas · 7 Categorias")]
        SVC["Serviço Windows: WinAutoRepair<br/>WinAutoRepair.exe (x64 net48)<br/>SCM Auto-Recovery · RegNotifyChangeKeyValue"]
        ORCH["MaintenanceOrchestrator<br/>5 Frequências · Janela de Manutenção · Salvaguardas"]
        CHK[("HKLM\\SOFTWARE\\WinAutoRepair<br/>Estado Atômico + Step Checkpoint Journal")]
        TOOLS["Executores Isolados (BelowNormal CPU)<br/>dism.exe · sfc.exe · cleanmgr.exe /sagerun:4242 · Perfis"]
        LOGS["C:\\ProgramData\\Microsoft\\IntuneManagementExtension\\Logs<br/>WinAutoRepair.log (CMTrace) · DISM.log · SFC.log · Summary.json"]
        EV["Windows Event Log<br/>Application / WinAutoRepair (IDs 1000–1021)"]
    end

    INT -->|entrega MSI| MSI
    GPO -->|atribui MSI| MSI
    INT -->|Policy CSP| REG_POL
    GPO -->|Registry.pol| REG_POL
    MSI -->|ServiceInstall| SVC
    REG_POL ==>|notificação em < 1s| SVC
    SVC --> ORCH
    ORCH <--> CHK
    ORCH --> TOOLS
    TOOLS --> LOGS
    ORCH --> LOGS
    ORCH --> EV
```

---

## Ciclo de Vida do Instalador `WinAutoRepair.msi`

| Aspecto | Implementação no `Package.wxs` (WiX v5) |
|---|---|
| **Arquitetura** | `x64` nativa (`ProgramFiles64Folder\WinAutoRepair`), pacote único com CAB embutido (`EmbedCab="yes"`). |
| **Serviço Windows** | Tabela nativa `ServiceInstall` + `ServiceControl`: conta `LocalSystem`, início `auto`, parada/remoção limpas. |
| **Auto-Recuperação SCM** | `util:ServiceConfig`: reinício automático pelo Service Control Manager em 60s na 1ª, 2ª e subsequentes falhas. |
| **Atualização (`MajorUpgrade`)** | `UpgradeCode` fixo (`7E6A94D8-4C3B-49A2-9E15-8D2B1F54C201`). Ao atualizar de versão, preserva todo o histórico em `HKLM\SOFTWARE\WinAutoRepair` e os logs do IME. |
| **Templates ADMX locais** | Sempre instalados para referência em `C:\Program Files\WinAutoRepair\PolicyDefinitions` e, opcionalmente, instalados direto em `C:\Windows\PolicyDefinitions` passando `INSTALL_LOCAL_ADMX=1` ao `msiexec`. |
| **Desinstalação limpa** | Executa `WinAutoRepair.exe cleanup-uninstall` apenas em `REMOVE="ALL" AND NOT UPGRADINGPRODUCTCODE`, limpando `StateFlags4242` em `VolumeCaches` e `HKLM\SOFTWARE\WinAutoRepair`, gravando o Evento `1021` e mantendo os logs históricos na pasta do Intune. |

---

## Máquina de Estados e *Step-Level Checkpoint Journal*

Para atender com 100% de confiabilidade cenários em que o computador está **desligado no horário agendado** ou sofre **reinicialização / desligamento / queda de energia no meio da execução**:

1. **Reatividade Instantânea a Eventos do SO**:
   - `RegNotifyChangeKeyValue`: detecta qualquer alteração em `HKLM\SOFTWARE\Policies\WinAutoRepair` em menos de 1 segundo.
   - `OnPowerEvent`: recebe notificações de hardware quando o equipamento retoma de **Suspensão, Hibernação ou Inicialização Rápida (*Fast Startup*)** e quando o **carregador AC é conectado** (liberando imediatamente ciclos adiados por bateria).
   - `OnShutdown`: recebe o sinal de desligamento/reinicialização do Windows antes do encerramento forçado de processos, encerrando a árvore de processos filhos (`taskkill /T /F`), gravando o estado `Interrupted`, emitindo o Evento `1011` e preservando as etapas já concluídas no *Checkpoint Journal*.

2. **Retomada Granular por Etapa (`CompletedSteps`)**:
   - Em um ciclo padrão (`Cleanmgr` → `ProfileCleanup` → `DISM_RestoreHealth` → `SFC_Pass1`), cada etapa concluída é confirmada imediatamente em `HKLM\SOFTWARE\WinAutoRepair\CompletedSteps` com `RegistryKey.Flush()`.
   - Se a máquina reiniciar durante `SFC_Pass1`, no próximo boot (após `BootDelayMinutes`), o serviço identifica a mudança de `BootId`, incrementa `ResumeAttempts` (limitado por `MaxResumeAttempts` para impedir loops) e **pula `Cleanmgr`, `ProfileCleanup` e `DISM_RestoreHealth`**, executando apenas o `SFC_Pass1` restante.
   - O marcador `LastCoveredOccurrenceUtc` avança de forma **estritamente monotônica** (nunca retrocede), garantindo que nenhuma janela agendada seja executada em duplicidade.
