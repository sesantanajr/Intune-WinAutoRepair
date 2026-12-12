<p align="center">
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml"><img src="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest"><img src="https://img.shields.io/github/v/release/sesantanajr/Intune-WinAutoRepair?label=release&logo=windows" alt="Última versão"></a>
  <img src="https://img.shields.io/badge/Windows%2011-24H2%2B%20(build%2026100)-0078D4?logo=windows11" alt="Windows 11 24H2 ou posterior">
  <img src="https://img.shields.io/badge/instalador-MSI%20x64%20%2B%20.intunewin-0078D4?logo=windows" alt="Instalador MSI">
  <img src="https://img.shields.io/badge/executa%20como-NT%20AUTHORITY%5CSYSTEM-00A4EF" alt="Serviço SYSTEM">
  <img src="https://img.shields.io/badge/gerenciado%20por-Intune%20%26%20GPO%20(ADMX)-0078D4" alt="Intune e GPO">
  <a href="LICENSE"><img src="https://img.shields.io/badge/licen%C3%A7a-MIT-green" alt="MIT"></a>
</p>

<p align="center">
  <a href="README.md">English</a> · <b>Português (Brasil)</b> · <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio">Wiki</a> · <a href="docs/POLICIES.pt-BR.md">Referência de políticas</a> · <a href="docs/ARCHITECTURE.pt-BR.md">Arquitetura</a> · <a href="SECURITY.md#português">Segurança</a> · <a href="CHANGELOG.md">Changelog</a>
</p>

# Intune-WinAutoRepair

**Endpoints Windows 11 que se consertam sozinhos, gerenciados como qualquer outra configuração do Intune ou do Group Policy.**

O WinAutoRepair é um serviço nativo do Windows (`WinAutoRepair.exe`, executando como `NT AUTHORITY\SYSTEM`) entregue em um pacote Windows Installer de 64 bits (`WinAutoRepair.msi`) e configurado inteiramente por **modelos administrativos ADMX** no **Microsoft Intune** ou no **Group Policy do Active Directory**.

Na agenda que você define, ele libera espaço em disco em **todos os perfis de usuário** e depois repara o repositório de componentes e os arquivos do sistema com **DISM** e **SFC**, em silêncio, na Sessão 0. Grava logs CMTrace e um resumo JSON na pasta de logs do Intune Management Extension, retoma um ciclo interrompido por reinício, nunca reinicia o dispositivo por conta própria e ainda pode se proteger contra desinstalação e se manter atualizado.

<p align="center"><img src="docs/images/intune/15-settings-enabled.png" alt="As oito configurações do WinAutoRepair em um perfil Imported Administrative templates do Intune" width="100%"></p>

## Conteúdo

- [Novidades da 3.0](#novidades-da-30)
- [Requisitos](#requisitos)
- [Início rápido com o Microsoft Intune](#início-rápido-com-o-microsoft-intune)
- [As oito políticas](#as-oito-políticas)
- [Limpeza de disco](#limpeza-de-disco)
- [Reparo do sistema](#reparo-do-sistema)
- [Proteção contra desinstalação](#proteção-contra-desinstalação)
- [Autoatualização do agente](#autoatualização-do-agente)
- [Logs e eventos](#logs-e-eventos)
- [Linha de comando](#linha-de-comando)
- [Group Policy](#group-policy)
- [Como é testado](#como-é-testado)
- [Compilando a partir do código-fonte](#compilando-a-partir-do-código-fonte)
- [Documentação](#documentação)

---

## Novidades da 3.0

- **Somente Windows 11, versão 24H2 (build 26100) ou posterior, 64 bits.** O MSI recusa builds mais antigos; Windows 10 e Windows Server 2022 ou anteriores não são suportados.
- **Limpeza de disco que realmente limpa.** Na 2.x a limpeza padrão era o `cleanmgr`, que roda como SYSTEM e por isso só enxerga o perfil do SYSTEM (uma limpeza de perfis separada e opcional cobria só pastas temporárias, a Lixeira e o cache de atualizações). Na 3.0 um limpador nativo é o núcleo da política **Disk cleanup**: ele percorre **todos os perfis de usuário** (temporários, caches do Edge/Chrome/Brave/Firefox, crash dumps, Windows Error Reporting, caches de miniaturas e de shaders, Lixeira pela data de exclusão) e continua acionando os manipuladores do Disk Cleanup dos grupos habilitados.
- **Reparo verificado.** `DISM /RestoreHealth`, `SFC /scannow` e uma segunda passada do SFC quando necessário, adiado enquanto há reinício pendente, com limpeza do repositório de componentes no fim. As ferramentas rodam ocultas dentro de um Job Object: parar o serviço encerra toda a árvore de processos, e o ciclo retoma dos checkpoints.
- **Proteção contra desinstalação.** Uma senha (ou seu hash SHA-256) entregue por política é exigida para desinstalar o agente, inclusive a partir de um app Win32 do Intune.
- **Oito políticas em vez de dezesseis**, em uma única categoria plana, somente em inglês. As opções da 2.x que nunca valiam o ajuste viraram padrões fixos do mecanismo.
- **O CI prova de ponta a ponta** em um Windows build 26100 real, como SYSTEM: limpeza real, um arquivo de sistema corrompido reparado pelo SFC depois de o serviço ser parado no meio do DISM, autoatualização e proteção contra desinstalação.

> **Atualizando da 2.x:** o ADMX foi reescrito. **Os valores de política da 2.x são ignorados** e as configurações precisam ser refeitas com os novos modelos. O Intune não substitui um ADMX importado no lugar: remova os perfis que usam o modelo antigo, exclua-o e importe os arquivos da 3.0. Veja a [página de atualização na wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Atualizando-da-2.0) e o [changelog](CHANGELOG.md#300---2026-12-11).

## Requisitos

| Item | Requisito |
|---|---|
| Sistema operacional | Windows 11, versão 24H2 (build 26100) ou posterior, 64 bits. O MSI verifica o número da build, não a edição (o CI roda no Windows Server 2025, que também é a build 26100). |
| Runtime | .NET Framework 4.8 ou posterior (nativo no Windows 11; o MSI verifica) |
| Gerenciamento | Microsoft Intune (*Imported Administrative templates*) ou Group Policy do Active Directory |
| Direitos | Instala por máquina; o serviço roda como `LocalSystem` com início automático atrasado e reinício automático em caso de falha |

---

## Início rápido com o Microsoft Intune

Baixe a **[versão mais recente](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest)**: `WinAutoRepair.intunewin`, `WinAutoRepair.msi`, `WinAutoRepair-ADMX.zip`, `WinAutoRepair-IntuneScripts.zip`, `WinAutoRepair-update.json` e `SHA256SUMS.txt`.

**1. Importe os modelos.** *Devices › Configuration › Import ADMX*: envie `ADMX/WinAutoRepair.admx` junto com `ADMX/en-US/WinAutoRepair.adml` (ambos estão em `WinAutoRepair-ADMX.zip`). Aguarde o status *Available*.

<p align="center"><img src="docs/images/intune/01-import-admx.png" alt="WinAutoRepair.admx 3.0 importado e disponível no Intune" width="80%"></p>

**2. Crie o perfil de configuração.** *Create › New policy › Windows 10 and later › Templates › Imported Administrative templates* (o Intune usa esse nome de plataforma também para o Windows 11). Em **Computer Configuration › WinAutoRepair**, habilite pelo menos:

| Configuração | Linha de base sugerida |
|---|---|
| **Enable automatic maintenance** | Enabled, Operation mode *Full* |
| **Maintenance schedule** | Enabled, Weekly, quarta-feira 02:00, atraso aleatório de 30 min, catch-up ligado (são também os padrões) |
| **Disk cleanup** | Enabled com os padrões, ou Not configured |
| **Agent self-update** | Opcional. Enabled com a origem vazia acompanha as versões oficiais do GitHub |
| **Uninstall protection** | Opcional. Enabled com um valor `sha256:<hex>` (veja abaixo) |

Tudo que você deixar *Not configured* usa os padrões internos descritos na [referência de políticas](docs/POLICIES.pt-BR.md). Atribua o perfil a grupos de **dispositivos**.

<p align="center"><img src="docs/images/intune/03-settings-list.png" alt="A categoria WinAutoRepair com as oito configurações" width="80%"></p>

**3. Implante o agente como app Win32** com `WinAutoRepair.intunewin`:

| Configuração | Valor |
|---|---|
| Comando de instalação | `msiexec /i "WinAutoRepair.msi" /qn /norestart` |
| Comando de desinstalação | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1 -Password "<senha de desinstalação>"` (script incluído no `.intunewin`; retire `-Password` quando a proteção contra desinstalação estiver desligada) |
| Comportamento de instalação | System |
| Requisitos | Arquitetura do sistema operacional: 64 bits (o próprio MSI recusa builds anteriores à 26100) |
| Regra de detecção | **Custom script** `Intune/Win32App/Detect-WinAutoRepair.ps1` (de `WinAutoRepair-IntuneScripts.zip`), executado em 64 bits, sem verificação de assinatura. Aceita qualquer versão igual ou superior à linha de base, então continua valendo após uma autoatualização. |
| Atribuição | Required, grupos de dispositivos |

> Não use detecção por código de produto do MSI junto com a autoatualização: cada versão tem um novo código de produto. O script de desinstalação do Intune remove o produto pelo `UpgradeCode` fixo, portanto também continua funcionando após autoatualizações.

**4. Monitore (opcional).** *Remediations* com `Intune/Remediation/*.ps1` e *Custom compliance* com `Intune/Compliance/*` mostram no portal o último resultado, falhas e dispositivos sem manutenção recente.

Passo a passo com capturas de tela: **[Wiki › Implantação no Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantacao-Intune)**.

---

## As oito políticas

Todas as políticas ficam em uma categoria, **Computer Configuration › Administrative Templates › WinAutoRepair**, e gravam em `HKLM\SOFTWARE\Policies\WinAutoRepair`. O agente as lê em tempo real (em segundos, sem reiniciar). *Disabled* e *Not configured* se comportam do mesmo jeito: valem os padrões internos, o que nas políticas 1, 3, 7 e 8 significa recurso desligado. Os nomes das políticas e das opções ficam em inglês porque o ADMX só tem o ADML en-US.

| # | Política | Finalidade | Padrões principais |
|---|---|---|---|
| 1 | **Enable automatic maintenance** | Liga a manutenção agendada; Operation mode *Full* (limpeza e depois reparo), *Repair only*, *Disk cleanup only* ou *Audit only*; log detalhado | Desligada. Modo Full, log detalhado desligado |
| 2 | **Maintenance schedule** | Diária, semanal, quinzenal, mensal em um dia, mensal no N-ésimo dia da semana ou a cada N horas; hora e minuto; atraso aleatório; catch-up | Semanal, quarta-feira 02:00, atraso de até 30 min, catch-up ligado |
| 3 | **Run maintenance now (on demand)** | Uma execução por novo *Run token*, com um escopo, mesmo com a manutenção agendada desligada; opcionalmente ignora as condições de energia e rede | Desligada. Escopo Full, condições respeitadas |
| 4 | **Power and network conditions** | Exigir tomada, bateria mínima, pausar com Economia de Bateria, sem download de reparo em redes limitadas | Tomada não exigida, mínimo de 20 %, Economia de Bateria ignorada, redes limitadas não baixam |
| 5 | **System repair (DISM and SFC)** | Origem de reparo do DISM (WIM, ESD ou pasta) e *usar só a origem* (`/LimitAccess`) | Vazia: Windows Update ou WSUS |
| 6 | **Disk cleanup** | Grupos de limpeza, idade dos itens da Lixeira, idade mínima dos arquivos | Tudo ligado, exceto Windows.old, drivers antigos e Reset base; Lixeira com itens de mais de 30 dias; arquivos com menos de 2 dias preservados |
| 7 | **Agent self-update** | Origem, versão fixada, impressão digital do assinante e agenda própria | Desligada. Origem vazia = versões oficiais do GitHub; semanal, terça-feira 12:00, atraso de até 120 min |
| 8 | **Uninstall protection** | Senha, ou `sha256:<hex>`, exigida para desinstalar | Desligada |

Todas as opções, valores de registro, faixas e padrões: **[docs/POLICIES.pt-BR.md](docs/POLICIES.pt-BR.md)** (gerado a partir do ADMX/ADML) e a **[referência de políticas na wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Referencia-de-Politicas)**.

---

## Limpeza de disco

<table><tr>
<td width="46%"><img src="docs/images/intune/09-cleanup.png" alt="Política Disk cleanup com seus valores padrão"></td>
<td valign="top">

A limpeza roda primeiro em um ciclo *Full*, como SYSTEM, em duas partes:

1. Um **limpador nativo** que visita todos os perfis listados no registro (contas locais, de domínio e Entra ID), as pastas temporárias do Windows e das contas de serviço do sistema e a Lixeira de cada unidade fixa.
2. O **`cleanmgr /sagerun:4242`** com apenas os manipuladores do Disk Cleanup que pertencem aos grupos habilitados (Delivery Optimization, logs de instalação, histórico do Defender, Windows.old e assim por diante).

Grupos: arquivos temporários, caches de navegadores, arquivos do Windows Update e limpeza do repositório de componentes, relatórios de erro e crash dumps, caches do sistema, Lixeira e os opcionais *Previous Windows installation*, *Old driver packages* e *Reset base*.

</td></tr></table>

O que ela nunca faz: seguir links ou junctions, apagar arquivos em uso, tocar em arquivos mais novos que a idade mínima (2 dias por padrão; vale o mais recente entre a data de criação e a de última gravação) ou tocar em cookies, senhas, favoritos, histórico e extensões. A Lixeira é limpa pela data de exclusão: itens excluídos há menos que o número de dias configurado (30 por padrão) permanecem. O modo *Audit only* mede o que seria liberado e não apaga nada. Detalhes: **[Wiki › Limpeza de Disco](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Limpeza-de-Disco)**.

---

## Reparo do sistema

Todo reparo segue esta ordem:

1. `DISM /Online /Cleanup-Image /RestoreHealth` (com a sua origem de reparo e `/LimitAccess` quando configurados).
2. `SFC /scannow`.
3. Uma segunda passada do SFC quando a primeira reparou arquivos ou não conseguiu reparar tudo.
4. Em ciclos que incluem limpeza e têm o grupo *Windows Update files* (ou *Reset base*) habilitado: limpeza do repositório de componentes (`DISM /StartComponentCleanup`, mais `/ResetBase` quando habilitado), no máximo a cada 7 dias e nunca com reinício pendente.

Salvaguardas: um **reinício pendente adia o reparo** para logo depois do próximo boot; em **rede limitada** e sem origem local o DISM só executa `/ScanHealth`; menos de 1 GB livre na unidade do sistema faz o reparo falhar em vez de começar; o agente **nunca reinicia o dispositivo** e gera o evento 1004 quando um reinício é necessário. DISM e SFC rodam ocultos, com prioridade abaixo do normal, dentro de um Job Object. Detalhes: **[Wiki › Reparo: DISM e SFC](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Reparo-DISM-e-SFC)**.

Se um reinício, desligamento ou queda de energia interromper um ciclo, o serviço encerra a árvore de ferramentas, guarda um checkpoint por etapa e retoma na etapa inacabada depois do próximo boot (no máximo 3 tentativas, para que um ciclo com falha não entre em laço).

---

## Proteção contra desinstalação

<table><tr>
<td width="46%"><img src="docs/images/intune/14-uninstall-protection.png" alt="Política Uninstall protection com um valor sha256"></td>
<td valign="top">

Com a política habilitada e uma senha definida, remover o agente sem a senha falha com o erro **1603** do Windows Installer, a desinstalação é revertida e o evento **1022** é registrado. Atualizações e autoatualizações nunca são bloqueadas.

```powershell
# Comando de desinstalação do app Win32 do Intune
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1 -Password "sua senha"

# Sem o Intune
msiexec /x {ProductCode} UNINSTALL_PASSWORD="sua senha" /qn
```

Para desinstalar em massa sem a senha, coloque a política em *Disabled* para o grupo, aguarde a aplicação e então desinstale.

</td></tr></table>

Guarde o valor da política como `sha256:<64 caracteres hexadecimais>` para que a senha em texto simples nunca fique nos dispositivos; o comando de desinstalação continua levando a senha em texto simples. O serviço restringe a chave de registro a SYSTEM (controle total) e Administrators (leitura). Isto é **resistência a adulteração por usuários e remoções acidentais, não uma barreira contra administradores locais**. Leia as ressalvas em [SECURITY.md](SECURITY.md#proteção-contra-desinstalação) e na [página da wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Protecao-da-Desinstalacao).

---

## Autoatualização do agente

O serviço pode se atualizar na própria agenda. Origem (vazia = versões oficiais do GitHub): `owner/repo`, uma URL HTTPS para `WinAutoRepair-update.json` ou `WinAutoRepair.msi`, ou um caminho UNC ou pasta. Opcionalmente, fixe uma versão e a impressão digital de um assinante.

Todo pacote é verificado antes da instalação: **SHA-256** da versão (`SHA256SUMS.txt` ou o manifesto) e/ou uma assinatura **Authenticode** da impressão digital fixada, o `UpgradeCode` do MSI e uma versão mais nova que a instalada (ou igual à fixada). Rebaixamento de versão nunca é instalado. A atualização espera enquanto a manutenção roda, respeita as condições de energia e rede e é confirmada depois que o serviço reinicia (eventos 1030 a 1034). Detalhes: **[Wiki › Autoatualização](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Autoatualizacao)**.

---

## Logs e eventos

Pasta: `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs` (coletada pelo *Collect diagnostics* do Intune).

| Arquivo | Conteúdo |
|---|---|
| `WinAutoRepair.log` | Log principal em CMTrace (UTF-8 com BOM), rotacionado aos 5 MB, 4 arquivos mantidos |
| `WinAutoRepair-Summary.json` | Resultado legível por máquina do último ciclo (`schemaVersion` 3.0) |
| `WinAutoRepair-DISM.log` | Log do DISM (`/LogLevel:3`) |
| `WinAutoRepair-SFC.log` | Linhas `[SR]` extraídas do `CBS.log` |
| `WinAutoRepair-SelfUpdate-msiexec.log` | Log detalhado do msiexec da última autoatualização |

**Log de Eventos** (*Application*, origem `WinAutoRepair`): `1000` sucesso · `1001` aviso · `1002` falha · `1003` adiado · `1004` reinício necessário · `1010` ciclo iniciado · `1011` interrompido, checkpoint salvo · `1020` serviço iniciado · `1021` desinstalado · `1022` desinstalação bloqueada · `1023` desinstalação autorizada · `1030` atualização disponível · `1031` atualizado · `1032` instalando atualização · `1033` falha na atualização · `1034` pacote de atualização rejeitado.

---

## Linha de comando

`C:\Program Files\WinAutoRepair\WinAutoRepair.exe` (também registrado em *App Paths*; a saída é em inglês):

```powershell
WinAutoRepair.exe status [--json]      # serviço, agenda, próxima execução, último resultado, estado da autoatualização
WinAutoRepair.exe policy [--json]      # política efetiva lida do registro (nunca mostra a senha)
WinAutoRepair.exe trigger              # pede ao serviço SYSTEM para iniciar um ciclo agora
WinAutoRepair.exe run [--force] [--audit | --repair-only | --cleanup-only] [--verbose]   # executa neste console (administrador)
WinAutoRepair.exe update [--check] [--json]   # verifica a origem, baixa e valida, nunca instala (0 = atual, 10 = atualização disponível, 1 = falha)
WinAutoRepair.exe update --now         # pede ao serviço para baixar, validar e instalar a atualização agora
WinAutoRepair.exe version
```

`run` respeita as condições de energia, a menos que você use `--force`, que também ignora a política *Enable automatic maintenance*. Referência completa: **[Wiki › CLI](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-CLI)**.

---

## Group Policy

1. Copie `ADMX/WinAutoRepair.admx` e `ADMX/en-US/WinAutoRepair.adml` para o Central Store (`\\<domínio>\SYSVOL\<domínio>\Policies\PolicyDefinitions` e sua pasta `en-US`).
2. Atribua o `WinAutoRepair.msi` com *Computer Configuration › Policies › Software Settings › Software installation* ou com a sua ferramenta de distribuição de software: `msiexec /i WinAutoRepair.msi /qn /norestart`.
3. Configure **Computer Configuration › Policies › Administrative Templates › WinAutoRepair**.

Em máquinas isoladas, `msiexec /i WinAutoRepair.msi /qn INSTALL_LOCAL_ADMX=1` também copia os modelos para `C:\Windows\PolicyDefinitions` (lembrado entre atualizações). Detalhes: **[Wiki › Implantação com GPO](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantacao-GPO)**.

---

## Como é testado

O CI roda a cada push na `main` e a cada pull request (pushes só de documentação são ignorados), em runners `windows-2025` do GitHub Actions (Windows build 26100):

- **25 testes xUnit**: cálculo de agenda, leitura de política, regras de limpeza, proteção contra desinstalação, máquina de estados da autoatualização e paridade entre o ADMX/ADML e o esquema em C#. Eles também rodam no Linux.
- **Testes de ponta a ponta como SYSTEM**: instalação do MSI e configuração do serviço; recarga de política ao vivo, inclusive uma rajada de 40 mudanças; uma **limpeza real em um segundo perfil de usuário** (temporários, caches de navegadores, crash dumps, miniaturas, Lixeira) que preserva arquivos recentes, arquivos em uso, favoritos e cookies, dados atrás de junctions e itens novos da Lixeira; o modo *Audit only* não altera nada; um **reparo real**: um arquivo protegido do sistema é corrompido, o serviço é parado no meio do DISM (a árvore de processos é encerrada), o ciclo retoma após o reinício e o SFC restaura o arquivo original; um ciclo por vez; **autoatualização 3.0.0 para 3.0.1** a partir de uma pasta, com um pacote adulterado rejeitado antes; **proteção contra desinstalação** (`msiexec /x` sem senha e com senha errada retorna 1603, a senha nunca aparece no log do MSI, o script do Intune com a senha remove tudo).
- Um teste negativo: no Windows Server 2022 (build 20348) o MSI recusa a instalação (1603).
- PSScriptAnalyzer nos scripts do PowerShell.

---

## Compilando a partir do código-fonte

Pré-requisitos no Windows: **.NET 8 SDK** (o WiX Toolset v5 e o `IntuneWinAppUtil.exe` são restaurados ou baixados automaticamente).

```powershell
dotnet test .\WinAutoRepair.sln -c Release      # testes unitários + paridade ADMX/ADML/C#
.\tools\Build-Release.ps1                       # dist\: MSI, .intunewin, ZIPs de ADMX e Intune, manifesto de atualização, SHA256SUMS.txt
python3 tools/New-PolicyReference.py            # regenera docs/POLICIES.md e docs/POLICIES.pt-BR.md a partir do ADMX/ADML
```

A versão do produto fica só em `Directory.Build.props`; os testes falham se os assemblies, o MSI ou o script de detecção divergirem. Detalhes: **[Wiki › Compilação](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Compilacao)**.

---

## Documentação

| | English | Português |
|---|---|---|
| Wiki | [Home](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki) | [Início](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio) |
| Implantação no Intune | [Deploy with Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Intune) | [Implantação no Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantacao-Intune) |
| Referência de políticas | [Wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Reference) · [docs/POLICIES.md](docs/POLICIES.md) | [Wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Referencia-de-Politicas) · [docs/POLICIES.pt-BR.md](docs/POLICIES.pt-BR.md) |
| Temas | [Uninstall Protection](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Uninstall-Protection) · [Disk Cleanup](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Disk-Cleanup) · [Repair: DISM and SFC](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Repair-DISM-and-SFC) · [Agent Self-Update](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Agent-Self-Update) | [Índice da wiki em português](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio) |
| Solução de problemas | [Troubleshooting](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Troubleshooting) | [Solução de problemas](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Solucao-de-Problemas) |
| Arquitetura | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | [docs/ARCHITECTURE.pt-BR.md](docs/ARCHITECTURE.pt-BR.md) |
| Segurança | [SECURITY.md](SECURITY.md) | [SECURITY.md](SECURITY.md#português) |
| Changelog | [CHANGELOG.md](CHANGELOG.md) | [CHANGELOG.md](CHANGELOG.md) |

---

## Licença

Distribuído sob a **[Licença MIT](LICENSE)** © Sérgio Sant'Ana Júnior.
