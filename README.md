<p align="center">
  <img src="docs/images/cover.png" alt="Intune-WinAutoRepair - Instalador MSI 64-bit, Serviço SYSTEM e Políticas ADMX/ADML para SFC, DISM e Limpeza de Disco" width="100%">
</p>

<p align="center">
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml"><img src="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/releases"><img src="https://img.shields.io/badge/Instalador-MSI%2064--bit%20%2B%20.intunewin-0078D4?logo=windows" alt="MSI Installer"></a>
  <img src="https://img.shields.io/badge/Servi%C3%A7o%20Windows-NT%20AUTHORITY%5CSYSTEM-00A4EF" alt="SYSTEM Service">
  <img src="https://img.shields.io/badge/Microsoft%20Intune-%26%20GPO%20ADMX%2FADML-0078D4" alt="Intune ADMX">
  <img src="https://img.shields.io/badge/licen%C3%A7a-MIT-green" alt="MIT">
</p>

# Intune-WinAutoRepair

Solução corporativa nativa para **manutenção e reparo automático do Windows** — empacotada em um **instalador Windows Installer 64-bit (`WinAutoRepair.msi`)** com **Serviço do Windows nativo (`WinAutoRepair.exe`)** no contexto **`NT AUTHORITY\SYSTEM`** e gerenciada por **políticas ADMX/ADML** no **Microsoft Intune** e **Active Directory GPO**.

Executa **`DISM`**, **`SFC`** e **Limpeza de Disco silenciosa (`cleanmgr`)** em dias e horários programados, **sem nenhuma janela ao usuário**, com **logs CMTrace e telemetria JSON diretamente na pasta de logs do Intune** e **resiliência completa com *Checkpoint Journal***: se a máquina estiver desligada no horário programado — ou for reiniciada/desligada no meio da execução — o ciclo é executado ou retomado automaticamente da etapa pendente assim que o equipamento é ligado.

---

## Sumário

- [Por que MSI + Serviço Nativo?](#por-que-msi--serviço-nativo)
- [Principais Recursos](#principais-recursos)
- [Arquitetura e Funcionamento](#arquitetura-e-funcionamento)
- [Estrutura do Repositório](#estrutura-do-repositório)
- [Implantação no Microsoft Intune (MSI + ADMX)](#implantação-no-microsoft-intune-msi--admx)
- [Implantação via Active Directory GPO](#implantação-via-active-directory-gpo)
- [Catálogo de Políticas ADMX/ADML (v2.0)](#catálogo-de-políticas-admxadml-v20)
- [Resiliência e Checkpoint Journal](#resiliência-e-checkpoint-journal)
- [Limpeza de Disco Silenciosa (28 Categorias)](#limpeza-de-disco-silenciosa-28-categorias)
- [Logs na Pasta do Intune (CMTrace + JSON + Event Log)](#logs-na-pasta-do-intune-cmtrace--json--event-log)
- [Prints Reais no Windows](#prints-reais-no-windows)
- [CLI Administrativa (`WinAutoRepair.exe`)](#cli-administrativa-winautorepairexe)
- [Compilação Local do MSI e `.intunewin`](#compilação-local-do-msi-e-intunewin)
- [Solução de Problemas](#solução-de-problemas)

---

## Por que MSI + Serviço Nativo?

Políticas ADMX apenas gravam configurações em `HKLM\SOFTWARE\Policies\WinAutoRepair`. Em vez de depender de scripts `.ps1` avulsos e tarefas agendadas frágeis, o **Intune-WinAutoRepair v2.0** entrega um **pacote `WinAutoRepair.msi` 100% nativo**:

| Diferencial | Benefício Prático em Produção |
|---|---|
| 📦 **Instalador `WinAutoRepair.msi` (WiX v5 x64)** | Upload direto no Microsoft Intune (*Line-of-business MSI* ou *Win32 `.intunewin`* com comandos `msiexec` e `ProductCode` preenchidos automaticamente) e em *GPO Software Installation*. Suporta `MajorUpgrade` transacional e rollback nativo. |
| ⚙️ **Binário compilado `WinAutoRepair.exe` (`.NET Framework 4.8`)** | Roda nativamente em qualquer Windows 10, Windows 11 e Windows Server 2016–2025 **sem instalar nenhum runtime extra** e **sem depender de `ExecutionPolicy` do PowerShell**, AppLocker de scripts ou *Constrained Language Mode*. |
| ⚡ **Reação em tempo real (< 1s)** | O serviço monitora `HKLM\SOFTWARE\Policies\WinAutoRepair` via Win32 `RegNotifyChangeKeyValue`: alterações de política ou tokens de execução sob demanda entram em vigor instantaneamente após o sync do Intune ou `gpupdate`. |
| 🛡️ **Auto-recuperação no SCM + Eventos de Hardware** | Configurado com reinício automático no Service Control Manager em caso de falha e escuta nativa de eventos de energia (`OnPowerEvent` para despertar de suspensão/Inicialização Rápida e conexão à tomada AC) e desligamento (`OnShutdown`). |

---

## Principais Recursos

- 🛠️ **Reparo Completo de Integridade (`DISM` + `SFC`)**:
  - `DISM /Online /Cleanup-Image` nos modos `RestoreHealth`, `Smart` (`ScanHealth` → `RestoreHealth` somente se houver corrupção), `ScanHealth` ou `CheckHealth`, com suporte a `/Source` local/rede e `/LimitAccess` para ambientes com WSUS.
  - `sfc.exe /scannow` ou `/verifyonly` com decodificação nativa UTF-16, leitura independente de idioma das linhas `[SR]` do `CBS.log` e escalonamento automático para `DISM /RestoreHealth` + 2ª passagem do SFC caso encontre corrupção não reparada.
  - Limpeza periódica opcional do repositório `WinSxS` (`/StartComponentCleanup` com controle de intervalo mínimo em dias e `/ResetBase` opcional).
  - **Modo Auditoria** dedicado para avaliação não intrusiva em grupos piloto.
- 🧹 **Limpeza de Disco Silenciosa Idêntica à Interface do Windows (`cleanmgr`)**:
  - Seleção individual por política de todas as **28 categorias oficiais** de *Limpeza de Disco → Limpar arquivos do sistema* (`cleanmgr.exe /sagerun:4242` na Sessão 0, zero janelas), com medição exata de bytes liberados e encerramento automático de árvore de processos em caso de timeout.
  - Limpeza multiusuário complementar opcional para Lixeira (`$Recycle.Bin`) e pastas `Temp` de **todos os perfis** (locais, AD e Microsoft Entra ID) com filtro por idade em dias e proteção contra links simbólicos/junções.
- 🗓️ **5 Modalidades de Agendamento + Janela de Manutenção**:
  - **Diária**, **Semanal** (múltiplos dias), **Quinzenal**, **Mensal por dia fixo** (`29–31` ajustado automaticamente ao último dia do mês, inclusive fevereiro) e **Mensal por N-ésimo dia da semana** (ex.: *3ª Quarta-feira do mês*, ideal para rodar após a *Patch Tuesday*), além de dispersão determinística (*Jitter*) por máquina.
- 🔁 **Resiliência Total com *Step-Level Checkpoint Journal***:
  - Máquina desligada ou suspensa no horário agendado → executa automaticamente no próximo boot/despertar.
  - Máquina reiniciada, desligada ou sem energia **no meio da execução** → salva o checkpoint da etapa atual no desligamento e retoma no próximo boot **sem repetir etapas longas já concluídas no mesmo ciclo**, com teto de tentativas anti-loop.
- 📄 **Logs Nativos na Pasta do Intune (IME)**:
  - `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs\WinAutoRepair.log` (**CMTrace**), `WinAutoRepair-DISM.log`, `WinAutoRepair-SFC.log` e `WinAutoRepair-Summary.json`, todos coletados automaticamente pela ação **"Coletar diagnóstico"** do portal Intune, além de eventos no Windows Event Log (`IDs 1000–1021`).

---

## Arquitetura e Funcionamento

```mermaid
flowchart LR
    subgraph Admin["Microsoft Intune / GPO"]
        ADMX["WinAutoRepair.admx / .adml<br/>Perfil de Configuração"]
        PKG["WinAutoRepair.msi<br/>(ou WinAutoRepair.intunewin)"]
    end

    subgraph Windows["Windows 10 / 11 / Server (Sessão 0 — SYSTEM)"]
        POL[("HKLM\\SOFTWARE\\Policies\\WinAutoRepair")]
        SVC["Serviço: WinAutoRepair<br/>(WinAutoRepair.exe x64)"]
        STATE[("HKLM\\SOFTWARE\\WinAutoRepair<br/>Estado + Checkpoint Journal")]
        RUN["Executores (BelowNormal CPU)<br/>Cleanmgr · DISM · SFC"]
        IME["IME\\Logs\\WinAutoRepair.log<br/>DISM.log · SFC.log · Summary.json"]
    end

    PKG -->|instala serviço| SVC
    ADMX -->|grava políticas| POL
    POL ==>|RegNotifyChangeKeyValue| SVC
    SVC <--> STATE
    SVC --> RUN
    RUN --> IME
```

> 📐 Documentação detalhada da arquitetura interna, tabela MSI e máquina de estados: **[docs/ARCHITECTURE.md](docs/ARCHITECTURE.md)**.

---

## Estrutura do Repositório

```text
ADMX/
  WinAutoRepair.admx                              # Template ADMX v2.0 (sem dependências externas)
  en-US/WinAutoRepair.adml                        # Idioma en-US (obrigatório para Import ADMX no Intune)
  pt-BR/WinAutoRepair.adml                        # Idioma pt-BR (Active Directory GPO / Central Store / Local)
src/
  WinAutoRepair.Core/                             # Biblioteca C# (políticas, agendador, checkpoint, CMTrace, runners)
  WinAutoRepair.Agent/                            # Serviço Windows SYSTEM + CLI (WinAutoRepair.exe x64 net48)
installer/
  WinAutoRepair.Installer.wixproj                 # Projeto WiX Toolset v5 (gera WinAutoRepair.msi 64-bit)
  Package.wxs                                     # Definição MSI (ServiceInstall, Auto-Recovery, EventLog, MajorUpgrade)
Intune/
  Win32App/Detect-WinAutoRepair.ps1               # Script opcional de detecção Win32 (binário + serviço)
  Remediation/Detect-WinAutoRepairHealth.ps1      # Monitoramento proativo em Intune Remediations
  Remediation/Remediate-WinAutoRepairHealth.ps1
  Compliance/Discover-WinAutoRepairCompliance.ps1 # Conformidade Personalizada (Intune Custom Compliance)
  Compliance/WinAutoRepair-ComplianceRules.json
tests/
  WinAutoRepair.Core.Tests/                       # Testes unitários xUnit C# + paridade 100% ADMX/ADML/C#
  Integration.Windows.Tests.ps1                   # Testes reais fim-a-fim do MSI e Serviço em Windows Server 2022/2025
tools/
  Build-Release.ps1                               # Gera WinAutoRepair.msi + WinAutoRepair.intunewin + ZIPs + SHA256
  New-PolicyReference.py                          # Gera docs/POLICIES.md automaticamente do ADMX/ADML
  screenshots/Capture-Screenshots.ps1             # Captura automatizada dos prints em Windows real
docs/
  ARCHITECTURE.md                                 # Arquitetura detalhada do MSI, Serviço e Checkpoint Journal
  POLICIES.md                                     # Referência completa de todas as políticas e chaves de registro
  images/                                         # Capa, social preview e prints reais
```

---

## Implantação no Microsoft Intune (MSI + ADMX)

Baixe os artefatos prontos na aba **[Releases](https://github.com/sesantanajr/Intune-WinAutoRepair/releases)** (`WinAutoRepair.msi`, `WinAutoRepair.intunewin`, `WinAutoRepair-ADMX.zip` e `WinAutoRepair-IntuneScripts.zip`) ou gere localmente com `.\tools\Build-Release.ps1`.

### Passo 1 — Implantar o Agente `WinAutoRepair.msi`

Escolha **uma** das duas modalidades nativas do Intune:

#### Modalidade A: Aplicativo do Windows (Win32) com `WinAutoRepair.intunewin` *(Recomendado — suporta Autopilot ESP, dependências e supersedence)*

1. Acesse **Intune admin center** → **Aplicativos** → **Windows** → **Adicionar** → **Aplicativo do Windows (Win32)**.
2. Selecione o arquivo **`WinAutoRepair.intunewin`** (empacotado a partir do `WinAutoRepair.msi`).
3. O Intune preencherá **automaticamente** os comandos MSI e o `ProductCode`:
   - **Comando de instalação**: `msiexec /i "WinAutoRepair.msi" /qn`
   - **Comando de desinstalação**: `msiexec /x "{ProductCode}" /qn`
   - **Comportamento de instalação**: **Sistema**
   - **Regra de detecção**: **MSI** (verificação automática de `ProductCode` — ou, se desejar validar também o estado do serviço, utilize `Intune/Win32App/Detect-WinAutoRepair.ps1`).
4. Atribua aos grupos de dispositivos como **Obrigatório**.

#### Modalidade B: Aplicativo de Linha de Negócios (LOB MSI) *(Mais rápido — upload direto do `.msi`)*

1. **Aplicativos** → **Windows** → **Adicionar** → **Aplicativo de linha de negócios** → envie **`WinAutoRepair.msi`**.
2. Argumentos de linha de comando: `/qn /norestart` → Atribua aos grupos de dispositivos como **Obrigatório**.

---

### Passo 2 — Importar o ADMX/ADML e Criar o Perfil de Políticas

1. **Dispositivos** → **Gerenciar dispositivos** → **Configuração** → aba **Importar ADMX** → **Importar**:
   - **Arquivo ADMX**: `ADMX/WinAutoRepair.admx`
   - **Arquivo ADML**: `ADMX/en-US/WinAutoRepair.adml` *(o Microsoft Intune aceita exclusivamente ADML `en-US` na importação)*.
2. Após o status mudar para **Disponível**, vá em **Configuração** → **Criar** → **Nova política**:
   - **Plataforma**: *Windows 10 e posterior*
   - **Tipo de perfil**: *Modelos* → **Modelos administrativos importados (versão prévia)**
3. Abra **Computer Configuration → WinAutoRepair (SFC, DISM and Disk Cleanup)** e configure:

| Categoria | Política Sugerida para Produção |
|---|---|
| **01 - Agent and Activation** | **Enable WinAutoRepair automatic maintenance agent** = `Enabled` (`Full Maintenance + Configured Cleanups`) |
| **02 - Schedule and Maintenance Window** | **Maintenance schedule** = `Enabled` (`Weekly` · `Monday, Wednesday, Friday` · `02:00` · `Jitter = 30 min`) |
| **03 - Resilience** | **Powered-off catch-up and post-restart interruption recovery** = `Enabled` (todas as opções + *Checkpoint Journal* marcadas) |
| **04 - Safeguards** | **Power, metered network, disk space and CPU priority safeguards** = `Enabled` (`Require AC power`, `Skip metered`, `2 GB`, `Below Normal`) |
| **05 - System Integrity Repair** | **Execution strategy** = `Cleanup -> DISM -> SFC` · **DISM** = `RestoreHealth` (ou `Smart`) · **SFC** = `/scannow` |
| **06 - Silent Disk Cleanup** | **Disk Cleanup (cleanmgr)** = `Enabled` (categorias padrão marcadas) · **Multi-user profile cleanup** = `Enabled` (`Temp > 7 dias`) |
| **07 - Intune (IME) Logs** | **Intune (IME) folder logs** = `Enabled` (pasta em branco = pasta oficial do IME) · **Post-repair restart** = `Never restart` |

---

### Passo 3 (Opcional) — Monitoramento em *Remediations* e *Custom Compliance*

- **Correções Proativas (*Remediations*)**: em **Dispositivos → Scripts e correções → Correções**, configure `Intune/Remediation/Detect-WinAutoRepairHealth.ps1` e `Remediate-WinAutoRepairHealth.ps1` (*64 bits = Sim*, *Credenciais conectadas = Não*). Exibe status consolidado no portal e reinicia/aciona o serviço caso necessário.
- **Conformidade Personalizada (*Custom Compliance*)**: em **Dispositivos → Conformidade → Scripts**, envie `Intune/Compliance/Discover-WinAutoRepairCompliance.ps1` e associe `Intune/Compliance/WinAutoRepair-ComplianceRules.json` (mensagens bilíngues `pt_BR` e `en_US` para o Portal da Empresa).

---

## Implantação via Active Directory GPO

1. **Central Store (SYSVOL)**: copie `ADMX/WinAutoRepair.admx` para `\\<dominio>\SYSVOL\<dominio>\Policies\PolicyDefinitions\` e os arquivos `WinAutoRepair.adml` para as subpastas `pt-BR` e `en-US`.
2. **Distribuição do MSI por GPO**: em uma GPO de computador, acesse **Configuração do Computador → Políticas → Configurações de Software → Instalação de Software → Novo → Pacote**, aponte para `\\servidor\share\WinAutoRepair.msi` e escolha **Atribuído (*Assigned*)**.
   - *(Em estações autônomas, para instalar também os arquivos ADMX/ADML direto em `C:\Windows\PolicyDefinitions`, execute: `msiexec /i WinAutoRepair.msi /qn INSTALL_LOCAL_ADMX=1`)*
3. **Configuração das Políticas**: na GPO, acesse **Configuração do Computador → Políticas → Modelos Administrativos → WinAutoRepair (SFC, DISM e Limpeza de Disco)**.

---

## Catálogo de Políticas ADMX/ADML (v2.0)

| Subcategoria | Política | Chave em `HKLM\SOFTWARE\Policies\WinAutoRepair` |
|---|---|---|
| **01 - Agente e Ativação** | Habilitar o agente de manutenção automática WinAutoRepair | `(raiz)\Enabled`, `OperationMode` |
| | Execução imediata sob demanda (Token de disparo remoto) | `OnDemand\Enabled`, `RunToken`, `Scope`, `BypassSafeguards` |
| **02 - Agendamento e Janela** | Calendário de manutenção (5 frequências, dias, hora e jitter) | `Schedule\*` |
| | Restringir horário permitido (Janela de Manutenção) | `MaintenanceWindow\*` |
| **03 - Resiliência** | Recuperação de máquina desligada e retomada pós-reinício | `Resilience\*` |
| **04 - Salvaguardas** | Salvaguardas de energia, rede tarifada, disco e prioridade | `Safeguards\*` |
| **05 - Reparo de Integridade** | Estratégia e ordem de execução (Limpeza, DISM e SFC) | `Repair\ExecutionOrder` |
| | DISM - Verificação e reparo da imagem do Windows | `DISM\*` |
| | DISM - Limpeza periódica de componentes substituídos (WinSxS) | `WinSxSCleanup\*` |
| | SFC - Verificador de Arquivos Protegidos do Sistema | `SFC\*` |
| **06 - Limpeza de Disco** | Limpeza de Disco (`cleanmgr`) - Seleção de 28 itens | `Cleanmgr\*` |
| | Limpeza multiusuário de perfis e caches do sistema | `ProfileCleanup\*` |
| **07 - Logs e Pós-Execução** | Logs na pasta do Intune (CMTrace), JSON e Eventos | `Logging\*` |
| | Reinicialização controlada pós-reparo | `Reboot\*` |

📘 Documentação completa de cada política, valores permitidos e padrões: **[docs/POLICIES.md](docs/POLICIES.md)**.

---

## Resiliência e Checkpoint Journal

| Cenário Real | Como o Serviço `WinAutoRepair` Atua |
|---|---|
| **Computador desligado no horário agendado** | Ao ligar (boot frio ou *Fast Startup*), o serviço detecta `LastCoveredOccurrenceUtc < LastScheduledOccurrence`, aguarda `BootDelayMinutes` (padrão 5 min para não competir com o logon) e executa o ciclo automaticamente (`CatchUp`). |
| **Em suspensão ou hibernação no horário** | Recebe o evento `PBT_APMRESUMEAUTOMATIC` do kernel ao despertar e agenda imediatamente a execução perdida. |
| **Reiniciado, desligado ou queda de energia no meio do DISM / SFC / Cleanmgr** | O evento `OnShutdown` encerra a árvore de processos filhos com segurança, salva as etapas já finalizadas em `CompletedSteps` (*Checkpoint Journal*) e grava `RunState = Interrupted` (Evento `1011`). No próximo boot, o serviço **retoma apenas a partir da etapa inacabada**, até o limite `MaxResumeAttempts` (padrão 3). |
| **Notebook fora da tomada no horário** | Adia o ciclo (Evento `1003`) e, assim que o usuário conecta o carregador AC, o evento `PowerStatusChange` acorda o serviço e inicia a manutenção. |
| **Conectado via 4G/5G/Hotspot tarifado** | Evita downloads pesados do `DISM /RestoreHealth` via Windows Update (executando `ScanHealth`), salvo se houver `/Source` local configurado. |
| **Windows Update com reinicialização pendente** | Executa normalmente a Limpeza de Disco, adia o `DISM`/`SFC` para evitar conflito de CBS (`0x800F082F`) e roda o reparo automaticamente logo após o reboot. |

---

## Limpeza de Disco Silenciosa (28 Categorias)

O serviço configura `StateFlags4242 = 2` em `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\<Handler>` exclusivamente para os itens marcados na política (removendo a flag dos desmarcados) e executa `cleanmgr.exe /sagerun:4242` silenciosamente na Sessão 0:

| Categoria na Política ADMX | Handler(s) Oficiais em `VolumeCaches` | Padrão |
|---|---|---|
| Arquivos temporários de instalação | `Temporary Setup Files` | ✅ |
| Arquivos de programas baixados | `Downloaded Program Files` | ✅ |
| Arquivos de Internet temporários | `Internet Cache Files` | ✅ |
| Relatórios de erros do Windows | `Windows Error Reporting Files` (+ Archive/Queue/System/Temp) | ✅ |
| Arquivos de Otimização de Entrega | `Delivery Optimization Files` | ✅ |
| Arquivos temporários | `Temporary Files` | ✅ |
| Miniaturas | `Thumbnail Cache` | ✅ |
| Cache de Sombreador DirectX | `D3D Shader Cache` | ✅ |
| Microsoft Defender Antivírus | `Windows Defender` | ✅ |
| Logs de instalação e atualização | `Setup Log Files`, `Windows Upgrade Log Files` | ✅ |
| Despejos de memória do sistema | `System error memory dump files`, `System error minidump files` | ✅ |
| Arquivos antigos do ChkDsk | `Old ChkDsk Files` | ✅ |
| Conteúdo offline RetailDemo | `RetailDemo Offline Content` | ✅ |
| Pastas temporárias do Active Setup | `Active Setup Temp Folders` | ✅ |
| BranchCache | `BranchCache` | ✅ |
| Logs do Hub de Comentários | `Feedback Hub Archive log files` | ✅ |
| Visualizador de Dados de Diagnóstico | `Diagnostic Data Viewer database files` | ✅ |
| Páginas da Web offline | `Offline Pages Files` | ✅ |
| Arquivos de sincronização temporários | `Temporary Sync Files` | ✅ |
| Limpeza de atualizações do Windows | `Update Cleanup` | ✅ |
| Arquivos antigos do Indexador | `Content Indexer Cleaner` | ⬜ |
| Lixeira (perfil SYSTEM) | `Recycle Bin` | ⬜ |
| Pacotes de drivers antigos | `Device Driver Packages` | ⬜ |
| Recursos de idioma não utilizados | `Language Pack` | ⬜ |
| Versões de arquivos (Histórico) | `User file versions` | ⬜ |
| ⚠️ Arquivos descartados da atualização | `Upgrade Discarded Files` | ⬜ |
| ⚠️ Arquivos de instalação ESD | `Windows ESD installation files` | ⬜ |
| ⚠️ Instalações anteriores (`Windows.old`) | `Previous Installations` | ⬜ |

> [!WARNING]
> As 3 opções marcadas com ⚠️ removem fontes de rollback de versão do Windows e vêm desmarcadas por padrão. A pasta **Downloads** dos usuários **nunca** é alterada.

---

## Logs na Pasta do Intune (CMTrace + JSON + Event Log)

Todos os logs são gravados por padrão em **`C:\ProgramData\Microsoft\IntuneManagementExtension\Logs`** e incluídos automaticamente no pacote ZIP da ação **"Coletar diagnóstico"** do Microsoft Intune:

| Arquivo | Descrição |
|---|---|
| `WinAutoRepair.log` | Log principal em formato **CMTrace / OneTrace** (UTF-8 com BOM, severidade colorida e rotação automática). |
| `WinAutoRepair-DISM.log` | Log detalhado da sessão do DISM (`/LogPath` com `/LogLevel:3`). |
| `WinAutoRepair-SFC.log` | Extrato das transações `[SR]` do `C:\Windows\Logs\CBS\CBS.log` da última verificação do SFC. |
| `WinAutoRepair-Summary.json` | Telemetria JSON estruturada (tempos, códigos de retorno, saúde da imagem, bytes liberados e status). |

**Eventos no Windows Event Log** (*Aplicativo*, fonte `WinAutoRepair`):
`1000` Sucesso · `1001` Concluído com reparos/avisos · `1002` Falha · `1003` Adiado por salvaguarda · `1010` Ciclo iniciado · `1011` Interrupção/desligamento salvo em checkpoint · `1020` Serviço iniciado · `1021` MSI desinstalado.

---

## Prints Reais no Windows

### 1. Políticas ADMX/ADML no Editor de Política de Grupo (`gpedit.msc`)

<p align="center">
  <img src="docs/images/screens/gpedit-tree.png" alt="Árvore de políticas WinAutoRepair no Editor de Política de Grupo" width="100%">
</p>

### 2. Calendário de Manutenção (Frequências, Dias da Semana, Horário e Jitter)

<p align="center">
  <img src="docs/images/screens/gpedit-schedule.png" alt="Política de calendário de manutenção" width="100%">
</p>

### 3. Resiliência Pós-Reinício e *Checkpoint Journal*

Configuração dedicada para execução de recuperação caso a máquina esteja desligada no horário programado e retomada automática da etapa exata interrompida após reinicialização ou queda de energia:

<p align="center">
  <img src="docs/images/screens/gpedit-resilience.png" alt="Política de recuperação de máquina desligada e retomada pós-reinício com Checkpoint Journal" width="100%">
</p>

### 4. Seleção Granular da Limpeza de Disco Silenciosa (`cleanmgr`)

<p align="center">
  <img src="docs/images/screens/gpedit-cleanmgr.png" alt="Política Limpeza de Disco (cleanmgr) - Seleção de 28 categorias" width="100%">
</p>

### 5. Serviço Nativo Instalado pelo MSI (`services.msc`) e Políticas no Registro (`regedit.exe`)

Serviço **`WinAutoRepair Maintenance Agent`** instalado pelo `WinAutoRepair.msi` em execução como `LocalSystem` e árvore de políticas v2.0 aplicada no Registro:

<p align="center">
  <img src="docs/images/screens/services-msi.png" alt="Serviço WinAutoRepair Maintenance Agent instalado via WinAutoRepair.msi em services.msc" width="100%">
</p>

<p align="center">
  <img src="docs/images/screens/regedit.png" alt="Chaves de política em HKLM\SOFTWARE\Policies\WinAutoRepair" width="100%">
</p>

### 6. Log Estruturado na Pasta do Intune Management Extension (`CMTrace`)

<p align="center">
  <img src="docs/images/screens/cmtrace.png" alt="WinAutoRepair.log aberto no CMTrace" width="100%">
</p>

### 7. Execução e Consulta de Status via CLI (`WinAutoRepair.exe`)

<p align="center">
  <img src="docs/images/screens/console-run.png" alt="Execução real de manutenção no Windows PowerShell" width="100%">
</p>

<p align="center">
  <img src="docs/images/screens/console-status.png" alt="Consulta de status do agente WinAutoRepair" width="100%">
</p>

---

## CLI Administrativa (`WinAutoRepair.exe`)

O mesmo binário instalado pelo MSI em `C:\Program Files\WinAutoRepair\WinAutoRepair.exe` (também registrado em `App Paths`) oferece comandos completos de diagnóstico e operação:

```powershell
# Status consolidado do serviço, calendário, próxima janela e último resultado (texto ou JSON)
& "$env:ProgramFiles\WinAutoRepair\WinAutoRepair.exe" status
& "$env:ProgramFiles\WinAutoRepair\WinAutoRepair.exe" status --json

# Inspecionar a política efetiva lida do registro
& "$env:ProgramFiles\WinAutoRepair\WinAutoRepair.exe" policy --json

# Sinalizar o serviço SYSTEM em execução para iniciar um ciclo imediato na Sessão 0
& "$env:ProgramFiles\WinAutoRepair\WinAutoRepair.exe" trigger

# Executar um ciclo interativo no console atual (opções: --force, --audit, --repair-only, --cleanup-only)
& "$env:ProgramFiles\WinAutoRepair\WinAutoRepair.exe" run --force
```

---

## Compilação Local do MSI e `.intunewin`

Pré-requisitos no Windows: **.NET 8 SDK** (o WiX Toolset v5 e o `IntuneWinAppUtil.exe` são baixados automaticamente via NuGet/HTTPS):

```powershell
# Executa os testes unitários e de paridade ADMX/ADML/C#
dotnet test .\WinAutoRepair.sln -c Release

# Compila WinAutoRepair.exe, WinAutoRepair.msi, WinAutoRepair.intunewin, ZIPs e SHA256SUMS.txt em .\dist
.\tools\Build-Release.ps1
```

---

## Solução de Problemas

| Sintoma | Verificação e Solução |
|---|---|
| Ciclo agendado não iniciou | Execute `WinAutoRepair.exe status` e verifique se `Política Habilitada` está `Sim (Ativo)` e se `Adiamento Ativo` indica bateria ou janela de manutenção. |
| DISM `0x800F081F` / `0x800F0906` / `0x800F0954` | Sem acesso ao Windows Update para baixar arquivos de reparo. Configure **Fonte de reparo (`/Source`)** com `WIM:\\servidor\share\install.wim:1` na política do DISM. |
| Falha ao importar ADMX no Intune | Utilize sempre `ADMX/en-US/WinAutoRepair.adml` no upload do Intune. Para substituir uma versão anterior do ADMX no Intune, remova primeiro o perfil que utiliza o template antigo e exclua o ADMX anterior antes de importar o novo. |
| Coletar logs remotamente | No portal do Intune, abra o dispositivo e clique em **Coletar diagnóstico**: os arquivos `WinAutoRepair*.log` e `WinAutoRepair-Summary.json` estarão dentro da pasta de logs do IME no ZIP baixado. |

---

## Licença

Distribuído sob a licença **[MIT](LICENSE)** © Sérgio Sant'Ana Júnior.
