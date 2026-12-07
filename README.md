<p align="center">
  <img src="docs/images/cover.png" alt="Intune-WinAutoRepair - Reparo automático do Windows com SFC, DISM e Limpeza de Disco" width="100%">
</p>

<p align="center">
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml"><img src="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <img src="https://img.shields.io/badge/Windows-10%20%7C%2011%20%7C%20Server%202016%2B-0078D4?logo=windows" alt="Windows">
  <img src="https://img.shields.io/badge/PowerShell-5.1-5391FE?logo=powershell&logoColor=white" alt="PowerShell 5.1">
  <img src="https://img.shields.io/badge/Microsoft%20Intune-ADMX%20importado-0078D4" alt="Intune">
  <img src="https://img.shields.io/badge/licen%C3%A7a-MIT-green" alt="MIT">
</p>

# Intune-WinAutoRepair

Solução de **manutenção automática do Windows** que executa **DISM**, **SFC** e **Limpeza de Disco (cleanmgr)** de forma **silenciosa**, no **contexto SYSTEM**, em **dias e horários definidos por política** (ADMX/ADML para **Microsoft Intune** e **GPO**), com **logs na pasta de logs do Intune** e **execução garantida**: se o computador estiver desligado no horário, ou for reiniciado/desligado no meio da execução, a manutenção roda **na próxima vez que ele for ligado**.

## Sumário

- [Destaques](#destaques)
- [Como funciona](#como-funciona)
- [Conteúdo do repositório](#conteúdo-do-repositório)
- [Implantação no Microsoft Intune](#implantação-no-microsoft-intune)
- [Implantação via GPO (Active Directory)](#implantação-via-gpo-active-directory)
- [Políticas disponíveis](#políticas-disponíveis)
- [Resiliência: o que acontece quando…](#resiliência-o-que-acontece-quando)
- [Limpeza de Disco silenciosa](#limpeza-de-disco-silenciosa)
- [Logs e monitoramento](#logs-e-monitoramento)
- [Prints](#prints)
- [Uso manual (linha de comando)](#uso-manual-linha-de-comando)
- [Solução de problemas](#solução-de-problemas)
- [Segurança e boas práticas](#segurança-e-boas-práticas)
- [Testes e qualidade](#testes-e-qualidade)

## Destaques

| | |
|---|---|
| 🛠️ **Reparo completo** | `DISM /Online /Cleanup-Image` (CheckHealth, ScanHealth, RestoreHealth ou modo inteligente), `sfc /scannow` ou `/verifyonly`, e limpeza do WinSxS (`/StartComponentCleanup`, com `/ResetBase` opcional). Suporte a fonte de reparo (`/Source` + `/LimitAccess`) para ambientes com WSUS. |
| 🧹 **Limpeza de Disco como na janela** | Selecione por política os mesmos itens da janela *Limpeza de Disco → Limpar arquivos do sistema* (28 itens). Execução silenciosa via `cleanmgr /sagerun`. Limpeza estendida opcional da Lixeira e da pasta Temp de **todos** os usuários. |
| 🗓️ **Agendamento por política** | Diário, semanal (escolha os dias) ou mensal (incluindo "último dia do mês"), horário e atraso aleatório para não sobrecarregar a rede. |
| 🔁 **Resiliente** | Executa na próxima inicialização/ligação se o horário foi perdido (desligado, suspenso, na bateria); **retoma** se o computador foi reiniciado/desligado durante a execução (com limite de tentativas anti-loop); cobre Inicialização Rápida, suspensão e hibernação. |
| 🤫 **Silencioso** | Tudo roda como `NT AUTHORITY\SYSTEM` na sessão 0: nenhuma janela para o usuário. Reinicialização automática somente se você habilitar. |
| 📄 **Logs no Intune** | `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs\WinAutoRepair*.log` em formato **CMTrace**, coletados pela ação **Coletar diagnóstico** do Intune. Eventos no Log de Eventos (Aplicativo). |
| ⚡ **Execução sob demanda** | Altere um "token" na política e todos os dispositivos executam a manutenção uma vez. |
| ✅ **Testado em Windows real** | Testes unitários + testes de integração em Windows Server 2022/2025 no GitHub Actions (instalação, tarefas SYSTEM, DISM, SFC, cleanmgr, retomada, execução perdida, desinstalação). |

## Como funciona

As políticas ADMX apenas **gravam configurações** em `HKLM\SOFTWARE\Policies\WinAutoRepair`. Quem executa é o mecanismo **`WinAutoRepair.ps1`** (um único arquivo, sem dependências), instalado em `C:\Program Files\WinAutoRepair`, que cria duas tarefas agendadas executadas como SYSTEM:

| Tarefa | Quando | O que faz |
|---|---|---|
| `\WinAutoRepair\WinAutoRepair - Sync` | Na inicialização, ao retomar de suspensão/hibernação/Inicialização Rápida e **a cada hora** | Lê a política, cria/atualiza/remove a tarefa de manutenção e dispara execuções **perdidas**, **interrompidas**, **adiadas** ou **sob demanda**. Leve: só registra no log quando algo muda. |
| `\WinAutoRepair\WinAutoRepair - Maintenance` | Nos dias/horário da política (com *executar assim que possível* se perder o horário) | Executa DISM → SFC → limpeza de componentes → Limpeza de Disco → limpeza estendida, grava logs, eventos e o estado. |

```mermaid
flowchart LR
    subgraph Nuvem["Microsoft Intune / GPO"]
        A["ADMX/ADML importado<br/>Perfil de configuração"]
        W["App Win32 ou script de plataforma<br/>(WinAutoRepair.ps1)"]
    end
    subgraph Dispositivo["Dispositivo Windows (SYSTEM)"]
        R[("HKLM\\SOFTWARE\\Policies\\WinAutoRepair")]
        S["Tarefa Sync<br/>boot · retomada · 1h"]
        M["Tarefa Maintenance<br/>dias/horário da política"]
        E["WinAutoRepair.ps1<br/>DISM · SFC · cleanmgr"]
        ST[("HKLM\\SOFTWARE\\WinAutoRepair<br/>estado da execução")]
        L["IME\\Logs\\WinAutoRepair.log<br/>(CMTrace) + Log de Eventos"]
    end
    A -->|política| R
    W -->|instala| E
    R --> S
    S -->|cria/atualiza| M
    S -->|perdida / interrompida / token| M
    M --> E
    E <--> ST
    E --> L
```

## Conteúdo do repositório

```
ADMX/
  WinAutoRepair.admx              # definições de política (sem dependências de outros ADMX)
  en-US/WinAutoRepair.adml        # textos em inglês  -> use no Intune (só aceita en-US)
  pt-BR/WinAutoRepair.adml        # textos em português -> GPO / Central Store
src/
  WinAutoRepair.ps1               # mecanismo (instalação, sincronização, execução, status, desinstalação)
Intune/
  Win32App/Detect-WinAutoRepair.ps1                # regra de detecção do app Win32
  Remediation/Detect-WinAutoRepairHealth.ps1       # (opcional) relatório de saúde em Correções
  Remediation/Remediate-WinAutoRepairHealth.ps1
  Compliance/Discover-WinAutoRepairCompliance.ps1  # (opcional) Conformidade Personalizada do Intune
  Compliance/WinAutoRepair-ComplianceRules.json
docs/
  POLICIES.md                     # referência completa de todas as políticas e valores de registro
  images/                         # capa (cover / social-preview) e prints reais do Windows
tests/                            # testes Pester (unitários e integração em Windows real)
tools/
  Build-IntunePackage.ps1         # gera WinAutoRepair.intunewin + ZIPs + SHA256SUMS localmente
  New-PolicyReference.py          # gera docs/POLICIES.md a partir do ADMX/ADML
  screenshots/                    # automação de UI para captura dos prints em Windows real
```

## Implantação no Microsoft Intune

> [!IMPORTANT]
> São necessárias **duas** peças: o **mecanismo** (app Win32 *ou* script de plataforma) e o **perfil de configuração** com as políticas do ADMX importado. Sem o mecanismo, as políticas apenas gravam valores no registro.

### 1. Importar o ADMX/ADML

1. Acesse **Intune admin center** → **Dispositivos** → **Gerenciar dispositivos** → **Configuração** → aba **Importar ADMX** → **Importar**.
2. Arquivo ADMX: `ADMX/WinAutoRepair.admx`.
3. Arquivo ADML: `ADMX/en-US/WinAutoRepair.adml` (o Intune aceita somente ADML **en-US**).
4. **Avançar** → **Criar** e aguarde o status **Disponível**.

> [!NOTE]
> O ADMX não depende de nenhum outro arquivo (nem do `Windows.admx`) e grava somente em `Software\Policies\WinAutoRepair`, caminho permitido para ADMX personalizados no Intune. Para atualizar um ADMX já importado, o Intune exige excluir os perfis que o utilizam, excluir o ADMX antigo e importar novamente.

### 2. Implantar o mecanismo

#### Opção A — App Win32 (recomendado: detecção, atualização e autocorreção)

1. Baixe o pacote `WinAutoRepair.intunewin` pronto na página de **[Releases](https://github.com/sesantanajr/Intune-WinAutoRepair/releases)** — ou gere localmente com `.\tools\Build-IntunePackage.ps1` (ou diretamente com o [Microsoft Win32 Content Prep Tool](https://github.com/microsoft/Microsoft-Win32-Content-Prep-Tool)):

   ```powershell
   .\tools\Build-IntunePackage.ps1
   # ou: IntuneWinAppUtil.exe -c .\src -s WinAutoRepair.ps1 -o .\dist
   ```

2. **Aplicativos** → **Windows** → **Adicionar** → **Aplicativo do Windows (Win32)** → selecione `dist\WinAutoRepair.intunewin`.
3. Programa:

   | Campo | Valor |
   |---|---|
   | Comando de instalação | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\WinAutoRepair.ps1 -Mode Install` |
   | Comando de desinstalação | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\WinAutoRepair.ps1 -Mode Uninstall` |
   | Comportamento de instalação | **Sistema** |
   | Comportamento de reinicialização | Nenhuma ação específica |

4. Requisitos: Windows 10 1809 ou posterior, 64 bits.
5. Regra de detecção: **Usar um script de detecção personalizado** → `Intune/Win32App/Detect-WinAutoRepair.ps1` (*Executar script como processo de 32 bits*: **Não**).
6. Atribua a um grupo de **dispositivos** como **Obrigatório**.

#### Opção B — Script de plataforma (mais simples)

**Dispositivos** → **Scripts e correções** → **Scripts de plataforma** → **Adicionar (Windows 10 e posterior)** → envie `src/WinAutoRepair.ps1`:

| Configuração | Valor |
|---|---|
| Executar este script usando as credenciais conectadas | **Não** |
| Impor verificação de assinatura do script | Não (ou **Sim** se você assinar o script) |
| Executar script no host do PowerShell de 64 bits | **Sim** |

Executado sem parâmetros fora da pasta de instalação, o script **se instala automaticamente** (modo `Auto`).

### 3. Criar o perfil de configuração

1. **Dispositivos** → **Configuração** → **Criar** → **Nova política** → Plataforma **Windows 10 e posterior** → Tipo **Modelos** → **Modelos administrativos importados (versão prévia)**.
2. Em **Configurações**: **Computer Configuration** → **WinAutoRepair (SFC, DISM and Disk Cleanup)**.
3. Configure no mínimo **01 - General → Enable WinAutoRepair automatic maintenance = Enabled** e o **agendamento** em **02 - Schedule and resilience**. Ajuste DISM, SFC e Limpeza de Disco conforme a necessidade (veja [docs/POLICIES.md](docs/POLICIES.md)).
4. Atribua aos mesmos grupos de dispositivos do mecanismo.

Configuração recomendada para começar:

| Política | Configuração sugerida |
|---|---|
| Enable WinAutoRepair automatic maintenance | Enabled |
| Maintenance schedule | Weekly · Wednesday · 12:00 · random delay 60 |
| Missed, interrupted or powered-off runs | Enabled · as duas opções marcadas · delay 10 · 3 tentativas |
| Run conditions | AC power only · 2 GB · 4 h · defer if restart pending |
| Repair sequence | DISM then SFC (ou **Smart** para frotas grandes) |
| DISM / SFC | RestoreHealth / scannow |
| Disk Cleanup (cleanmgr) | Enabled com os itens padrão |
| Extended cleanup | Enabled · Temp dos perfis e Windows\Temp (7 dias) |
| Restart after repair | Do not restart |

### 4. (Opcional) Monitorar com Correções (Remediations)

**Dispositivos** → **Scripts e correções** → **Correções** → **Criar**: detecção `Intune/Remediation/Detect-WinAutoRepairHealth.ps1`, correção `Intune/Remediation/Remediate-WinAutoRepairHealth.ps1`, *credenciais conectadas* **Não**, *PowerShell 64 bits* **Sim**, agendamento **diário**. A coluna *Saída da detecção* mostra em cada dispositivo uma linha como:

```
OK | v1.0.0 | Policy=On | State=Idle | Last=2026-12-02 12:14 Success | Next=2026-12-09 12:23 | DISM RestoreHealth=Success/Repaired | SFC=NoViolations | Cleanmgr=Success 3,42 GB | Limpeza estendida=Success 412,0 MB
```

O dispositivo é marcado como "com problema" se o mecanismo não estiver instalado, se a última execução falhou/foi interrompida ou se não houver sucesso há mais de 35 dias; a correção re-sincroniza e enfileira uma nova execução.

### 5. (Opcional) Conformidade Personalizada (Custom Compliance)

Para integrar a saúde da manutenção às políticas de **Conformidade de Dispositivo** / Acesso Condicional do Intune:

1. **Dispositivos** → **Conformidade** → aba **Scripts** → **Adicionar** → **Windows 10 e posterior** → envie `Intune/Compliance/Discover-WinAutoRepairCompliance.ps1` (*credenciais conectadas*: **Não**, *PowerShell 64 bits*: **Sim**).
2. **Dispositivos** → **Conformidade** → **Políticas** → **Criar política** → **Conformidade personalizada** → selecione o script acima e carregue o arquivo de regras `Intune/Compliance/WinAutoRepair-ComplianceRules.json` (mensagens bilíngues `pt_BR` e `en_US` para o Portal da Empresa; valida `EngineInstalled`, `SyncTaskReady`, `LastRunHealthy` e `DaysSinceLastSuccess <= 35`).

## Implantação via GPO (Active Directory)

1. Copie `ADMX/WinAutoRepair.admx` para `\\<domínio>\SYSVOL\<domínio>\Policies\PolicyDefinitions\` e os ADML para as subpastas `pt-BR` e/ou `en-US`.
2. Em uma GPO de computador: **Configuração do Computador → Políticas → Modelos Administrativos → WinAutoRepair (SFC, DISM e Limpeza de Disco)**.
3. Instale o mecanismo, por exemplo com um **script de inicialização do computador** (idempotente):

   ```
   powershell.exe -NoProfile -ExecutionPolicy Bypass -File \\servidor\share\WinAutoRepair.ps1 -Mode Install
   ```

Sem a pasta do Intune Management Extension, os logs vão para `C:\ProgramData\WinAutoRepair\Logs` (ou para a pasta definida na política de logs).

## Políticas disponíveis

| Categoria | Política | Resumo |
|---|---|---|
| 01 - Geral | Habilitar a manutenção automática | Liga/desliga a solução (remove a tarefa quando desabilitada). |
| | Executar a manutenção agora (token) | Altere o token para executar uma vez em todos os dispositivos. |
| 02 - Agendamento e resiliência | Agendamento da manutenção | Diário / semanal (dias) / mensal (dia ou último dia), hora, minuto, atraso aleatório. |
| | Execução perdida, interrompida ou com o dispositivo desligado | Executar no próximo boot se perdido, retomar se interrompido, atraso após o boot, tentativas, ativar o computador. |
| | Condições de execução | Bateria, espaço livre mínimo, tempo máximo, adiar se houver reinicialização pendente. |
| 03 - Reparo | Sequência de reparo | DISM→SFC, SFC→DISM ou inteligente. |
| | DISM - Verificar e reparar a imagem | Modo, fonte de reparo, `/LimitAccess`, tempo limite. |
| | DISM - Limpeza do repositório de componentes | `/StartComponentCleanup` e `/ResetBase`. |
| | SFC - Verificador de Arquivos do Sistema | `/scannow` ou `/verifyonly`, tempo limite. |
| 04 - Limpeza de Disco | Limpeza de Disco (cleanmgr) | 28 itens selecionáveis + tempo limite. |
| | Limpeza estendida | Lixeira de todos os usuários (por idade), Temp de todos os perfis, Windows\Temp. |
| 05 - Logs e reinicialização | Logs de execução | Nível, tamanho, histórico, Log de Eventos, logs do SFC/DISM, pasta. |
| | Reinicialização após o reparo | Não reiniciar / só sem usuário / com aviso. |

📘 Referência completa com todos os valores de registro, tipos, limites e padrões: **[docs/POLICIES.md](docs/POLICIES.md)**.

## Resiliência: o que acontece quando…

| Situação | Comportamento |
|---|---|
| O computador estava **desligado** no horário agendado | Na próxima ligação (boot completo **ou** Inicialização Rápida), após o atraso configurado (padrão 10 min), a manutenção é executada uma vez. |
| Estava em **suspensão/hibernação** | Ao retomar, a execução perdida é feita (ou, com *Ativar o computador*, ele acorda no horário). |
| Foi **reiniciado, desligado ou perdeu energia durante** a execução | O estado `Running` fica gravado; na próxima inicialização a tarefa Sync detecta a interrupção (pelo horário de boot e pelos eventos Kernel-Boot/Power) e **executa novamente** — até *N* tentativas (padrão 3) para evitar loops. |
| O processo foi **encerrado sem reinicialização** (tempo máximo, falha) | Registrado como falha; aguarda o próximo horário (sem loop). |
| Estava **na bateria** ou com **pouco espaço** | A execução é **adiada** (não perdida) e tentada a cada hora até a condição ser atendida. |
| Havia **reinicialização pendente** (Windows Update) | DISM/SFC são adiados e executados automaticamente **após a próxima reinicialização**; a limpeza roda normalmente. |
| A **política mudou** | Aplicada em até 1 hora (ou no próximo boot); a tarefa é recriada. A mudança de horário não dispara execução imediata. |
| A tarefa foi **excluída manualmente** | Recriada na próxima sincronização (o app Win32 reinstala a tarefa Sync). |
| Duas execuções ao mesmo tempo | Impossível: mutex global + `IgnoreNew` no Agendador. Uma ocorrência nunca é executada duas vezes. |

```mermaid
stateDiagram-v2
    [*] --> Idle
    Idle --> Running: horário / perdida / token / retomada
    Running --> Idle: concluída (Success · Warning · Failed)
    Running --> Interrupted: reinício / desligamento durante a execução
    Interrupted --> Running: próximo boot (tentativa ≤ N)
    Interrupted --> Idle: limite de tentativas atingido
    Idle --> Deferred: bateria / espaço / reinicialização pendente
    Deferred --> Running: condição atendida / após reiniciar
```

## Limpeza de Disco silenciosa

A política **Limpeza de Disco (cleanmgr)** mostra os mesmos itens da janela do Windows. O mecanismo grava `StateFlags4242 = 2` em `HKLM\SOFTWARE\Microsoft\Windows\CurrentVersion\Explorer\VolumeCaches\<item>` somente para os itens marcados (remove dos demais) e executa `cleanmgr.exe /sagerun:4242` como SYSTEM, com tempo limite. Itens inexistentes na versão do Windows são ignorados. O espaço liberado é medido e registrado.

| Item da política | Chave(s) VolumeCaches | Padrão |
|---|---|---|
| Arquivos temporários de instalação | Temporary Setup Files | ✅ |
| Arquivos de programas baixados | Downloaded Program Files | ✅ |
| Arquivos de Internet temporários | Internet Cache Files | ✅ |
| Relatórios de erros do Windows | Windows Error Reporting Files (+ Archive/Queue/System/Temp) | ✅ |
| Otimização de Entrega | Delivery Optimization Files | ✅ |
| Arquivos temporários | Temporary Files | ✅ |
| Miniaturas | Thumbnail Cache | ✅ |
| Cache de Sombreador DirectX | D3D Shader Cache | ✅ |
| Microsoft Defender Antivírus | Windows Defender | ✅ |
| Logs de instalação/atualização | Setup Log Files, Windows Upgrade Log Files | ✅ |
| Despejos de memória | System error memory dump files, System error minidump files | ✅ |
| Arquivos antigos do ChkDsk | Old ChkDsk Files | ✅ |
| Conteúdo do modo de demonstração | RetailDemo Offline Content | ✅ |
| Pastas temporárias do Active Setup | Active Setup Temp Folders | ✅ |
| BranchCache | BranchCache | ✅ |
| Logs do Hub de Comentários | Feedback Hub Archive log files | ✅ |
| Visualizador de Dados de Diagnóstico | Diagnostic Data Viewer database files | ✅ |
| Páginas offline | Offline Pages Files | ✅ |
| Arquivos de sincronização temporários | Temporary Sync Files | ✅ |
| Limpeza de atualizações do Windows | Update Cleanup | ✅ |
| Indexador de Conteúdo (antigos) | Content Indexer Cleaner | ⬜ |
| Lixeira (perfil SYSTEM) | Recycle Bin | ⬜ |
| Pacotes de driver antigos | Device Driver Packages | ⬜ |
| Recursos de idioma não utilizados | Language Pack | ⬜ |
| Versões de arquivos (Histórico de Arquivos) | User file versions | ⬜ |
| ⚠️ Arquivos descartados da atualização | Upgrade Discarded Files | ⬜ |
| ⚠️ Arquivos de instalação ESD | Windows ESD installation files | ⬜ |
| ⚠️ Instalações anteriores (Windows.old) | Previous Installations | ⬜ |

> [!WARNING]
> Os itens marcados com ⚠️ impedem voltar para a versão anterior do Windows ou redefinir o PC a partir dessas fontes. Itens "por usuário" do cleanmgr, quando executados como SYSTEM, valem para o perfil do sistema — por isso existe a **Limpeza estendida** (Lixeira por idade e Temp de **todos** os perfis, sem seguir links/junções). A pasta **Downloads** dos usuários **nunca** é limpa.

## Logs e monitoramento

| Arquivo (em `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs`) | Conteúdo |
|---|---|
| `WinAutoRepair.log` | Log principal em formato **CMTrace** (sincronizações que alteraram algo, início/fim, cada etapa, espaço liberado, resumo). |
| `WinAutoRepair-DISM.log` | Log detalhado do DISM (`/LogPath` `/LogLevel:3`: informações, avisos e erros). |
| `WinAutoRepair-SFC.log` | Linhas `[SR]` do `CBS.log` da última execução do SFC. |
| `WinAutoRepair-Status.json` | Resumo estruturado em **JSON** da última execução (duração, código de retorno e detalhes de cada etapa, espaço liberado e estado atual). |
| `WinAutoRepair-aaaaMMdd-HHmmss.log` | Histórico rotacionado (tamanho e quantidade por política). |

Como ficam na pasta de logs do IME, todos esses arquivos são coletados automaticamente pela ação de dispositivo **Coletar diagnóstico** do Intune. Abra `WinAutoRepair.log` com **CMTrace**/OneTrace para ver avisos em amarelo e erros em vermelho.

**Log de Eventos** (Aplicativo, origem `WinAutoRepair`) — útil para Log Analytics/Sentinel:

| ID | Significado |
|---|---|
| 1000 | Manutenção concluída com sucesso |
| 1001 | Concluída com avisos (ex.: SFC reparou arquivos, reparo adiado, reinicialização necessária) |
| 1002 | Falha (ou execução anterior interrompida/encerrada) |
| 1003 | Execução adiada (bateria, espaço) |
| 1010 | Manutenção iniciada |
| 1020 | Mecanismo instalado/atualizado |
| 1021 | Mecanismo removido |

**Estado** (`HKLM\SOFTWARE\WinAutoRepair`): `LastRunResult`, `LastRunSummary`, `LastRunStartUtc`, `LastSuccessUtc`, `LastCoveredOccurrence`, `RunState`, `PendingReason`, `ResumeAttempts`, `Version`…

## Prints

> Todos os prints abaixo foram capturados em **execução real no Windows** usando os arquivos `WinAutoRepair.admx` / `WinAutoRepair.adml` e o mecanismo `WinAutoRepair.ps1` deste repositório.

### 1. Políticas ADMX/ADML no Editor de Política de Grupo (`gpedit.msc`)

Árvore completa em **Configuração do Computador → Modelos Administrativos → WinAutoRepair (SFC, DISM e Limpeza de Disco)** com as 5 subcategorias organizadas:

<p align="center">
  <img src="docs/images/screens/gpedit-tree.png" alt="Árvore de políticas WinAutoRepair no Editor de Política de Grupo" width="100%">
</p>

### 2. Agendamento flexível (dias da semana, horário e atraso aleatório)

Configuração de frequência diária, semanal (múltiplos dias selecionáveis) ou mensal (incluindo último dia do mês), hora/minuto e janela de atraso aleatório:

<p align="center">
  <img src="docs/images/screens/gpedit-schedule.png" alt="Política de agendamento da manutenção (dias e horário)" width="100%">
</p>

### 3. Seleção granular da Limpeza de Disco (`cleanmgr`)

Os **28 itens** equivalentes a *Limpeza de Disco → Limpar arquivos do sistema* selecionáveis individualmente por política para execução silenciosa (`cleanmgr.exe /sagerun:4242`) como `SYSTEM`:

<p align="center">
  <img src="docs/images/screens/gpedit-cleanmgr.png" alt="Política Limpeza de Disco (cleanmgr) - Selecionar arquivos a excluir" width="100%">
</p>

### 4. Tarefas agendadas resilientes no contexto `SYSTEM` (`taskschd.msc`)

Pasta `\WinAutoRepair\` no Agendador de Tarefas com `WinAutoRepair - Maintenance` (calendário da política + `StartWhenAvailable`) e `WinAutoRepair - Sync` (boot, retomada de suspensão/Inicialização Rápida e verificação horária):

<p align="center">
  <img src="docs/images/screens/taskschd.png" alt="Tarefas agendadas do WinAutoRepair no Agendador de Tarefas do Windows" width="100%">
</p>

### 5. Chaves de política aplicadas no Registro (`regedit.exe`)

Políticas gravadas em `HKLM\SOFTWARE\Policies\WinAutoRepair` (caminho compatível com ingestão de ADMX personalizados no Microsoft Intune e GPO):

<p align="center">
  <img src="docs/images/screens/regedit.png" alt="Chaves de registro HKLM\SOFTWARE\Policies\WinAutoRepair" width="100%">
</p>

### 6. Log na pasta do Intune Management Extension (`CMTrace`)

`C:\ProgramData\Microsoft\IntuneManagementExtension\Logs\WinAutoRepair.log` em formato nativo **CMTrace/OneTrace** com destaque automático de avisos/reparos e coleta integrada pelo diagnóstico do Intune:

<p align="center">
  <img src="docs/images/screens/cmtrace.png" alt="Log WinAutoRepair.log visualizado no CMTrace" width="100%">
</p>

### 7. Execução completa e consulta de status (`PowerShell`)

Execução real realizando `DISM /RestoreHealth`, `sfc.exe /scannow` (encontrando e reparando arquivos corrompidos), `cleanmgr /sagerun:4242` (20 categorias) e limpeza estendida de perfis, seguida da saída de `-Mode Status`:

<p align="center">
  <img src="docs/images/screens/console-run.png" alt="Execução real do WinAutoRepair no PowerShell" width="100%">
</p>

<p align="center">
  <img src="docs/images/screens/console-status.png" alt="Saída do comando WinAutoRepair.ps1 -Mode Status" width="100%">
</p>

## Uso manual (linha de comando)

Execute em um PowerShell **como administrador**:

```powershell
# Status (agendamento, próxima execução, último resultado) — use -Json para automação
& "$env:ProgramFiles\WinAutoRepair\WinAutoRepair.ps1" -Mode Status
& "$env:ProgramFiles\WinAutoRepair\WinAutoRepair.ps1" -Mode Status -Json

# Executar a manutenção agora, ignorando agendamento e condições (saída colorida no console)
& "$env:ProgramFiles\WinAutoRepair\WinAutoRepair.ps1" -Mode Run -Force

# Aplicar a política imediatamente (sem esperar a sincronização horária)
& "$env:ProgramFiles\WinAutoRepair\WinAutoRepair.ps1" -Mode Sync

# Desinstalar (mantém os logs)
& "$env:ProgramFiles\WinAutoRepair\WinAutoRepair.ps1" -Mode Uninstall
```

| Parâmetro | Valores |
|---|---|
| `-Mode` | `Auto` (padrão: instala se executado fora da pasta de instalação, senão sincroniza), `Install`, `Uninstall`, `Sync`, `Run`, `Status` |
| `-Trigger` | `Manual` (padrão), `Scheduled` (tarefa de manutenção), `Task` (tarefa de sincronização) |
| `-Force` | Com `-Mode Run`: executa imediatamente, ignorando agendamento, condições e o adiamento por reinicialização pendente |
| `-Json` | Com `-Mode Status`: retorna o status em JSON estruturado (`ConvertFrom-Json`) |

## Solução de problemas

| Sintoma | Causa provável / solução |
|---|---|
| Nada acontece no dispositivo | Verifique se o mecanismo está instalado (`-Mode Status`) e se a política chegou: `HKLM\SOFTWARE\Policies\WinAutoRepair\Enabled = 1`. A sincronização ocorre a cada hora; force com `-Mode Sync`. |
| DISM `0x800F081F` / `0x800F0906` / `0x800F0954` | Sem acesso à origem de reparo. Libere o Windows Update ou configure **Fonte de reparo** (`WIM:\\servidor\share\install.wim:1`) com `/LimitAccess`, ou a política do Windows *"Especificar configurações para instalação de componentes opcionais e reparo de componentes"*. |
| DISM `0x800F082F` ou reparo sempre adiado | Reinicialização pendente. Reinicie o dispositivo; o reparo adiado executa automaticamente após o boot. |
| SFC "não pôde reparar alguns arquivos" | Use a sequência **Inteligente** ou **DISM e depois SFC** com RestoreHealth; consulte `WinAutoRepair-SFC.log`. |
| `cleanmgr.exe não encontrado` | Windows Server sem Experiência Desktop. Use DISM `/StartComponentCleanup` e a Limpeza estendida. |
| Falha ao importar o ADMX no Intune | Use o ADML **en-US**; se já existir uma versão importada, exclua os perfis e o ADMX antigos antes de importar novamente. |
| Política de execução **AllSigned** via GPO | Assine `WinAutoRepair.ps1` com seu certificado de assinatura de código (a política de máquina prevalece sobre `-ExecutionPolicy Bypass`). |
| Ver o que aconteceu | `WinAutoRepair.log` (CMTrace) e Log de Eventos → Aplicativo → origem `WinAutoRepair`. |

## Segurança e boas práticas

- O mecanismo fica em `C:\Program Files\WinAutoRepair` (somente administradores podem alterar) e é executado pelo Agendador como SYSTEM com `-NoProfile -NonInteractive`. O estado fica em `HKLM`, nunca em pastas graváveis por usuários.
- A limpeza estendida **não segue links simbólicos/junções**, ignora arquivos em uso e só remove itens mais antigos que o limite configurado. A pasta Downloads nunca é tocada.
- Nenhuma conexão de rede é feita pelo mecanismo (apenas o próprio DISM pode consultar o Windows Update/WSUS para obter arquivos de reparo, se permitido).
- Atraso aleatório + modo inteligente reduzem a carga em redes com muitos dispositivos.
- Teste primeiro em um grupo piloto. Opções destrutivas (`/ResetBase`, Windows.old, ESD) vêm desmarcadas.

## Testes e qualidade

- **Unitários** (`tests/WinAutoRepair.Tests.ps1`, Pester 5): cálculo de agendamento (diário/semanal/mensal/último dia), XML das tarefas, decodificação da saída do SFC (UTF-16) e DISM, classificação do SFC em inglês/português/CBS, formato CMTrace e **consistência total ADMX ↔ ADML (en-US e pt-BR) ↔ mecanismo** (chaves, tipos, limites e valores padrão).
- **Integração** (`tests/Integration.Windows.Tests.ps1`): em Windows Server 2022 e 2025 reais no GitHub Actions — instalação, tarefas SYSTEM, mudanças de política, autocorreção, execução real de DISM/SFC/cleanmgr via token, retomada após reinício, limite de tentativas, execução perdida, adiamento por reinicialização pendente, status e desinstalação.
- **PSScriptAnalyzer** e verificação de sintaxe no Windows PowerShell 5.1.

## Licença

[MIT](LICENSE) © Sérgio Sant'Ana Júnior — contribuições são bem-vindas via *issues* e *pull requests*.
