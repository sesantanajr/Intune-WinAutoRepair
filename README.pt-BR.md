<p align="center">
  <a href="README.md">English</a> · <b>Português (Brasil)</b> · <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio">Wiki</a> · <a href="docs/POLICIES.pt-BR.md">Referência de políticas</a> · <a href="docs/ARCHITECTURE.pt-BR.md">Arquitetura</a> · <a href="SECURITY.md#português">Segurança</a> · <a href="CHANGELOG.md">Changelog</a>
</p>

<p align="center"><img src="docs/images/cover.png" alt="Intune-WinAutoRepair 3.0: reparo silencioso do Windows e limpeza de disco de verdade, controlados pelo Intune" width="100%"></p>

<p align="center">
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml"><img src="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest"><img src="https://img.shields.io/github/v/release/sesantanajr/Intune-WinAutoRepair?label=release&logo=windows" alt="Última versão"></a>
  <img src="https://img.shields.io/badge/Windows%2011-24H2%2B%20(build%2026100)-0078D4?logo=windows11" alt="Windows 11 24H2 ou posterior">
  <img src="https://img.shields.io/badge/installer-MSI%20x64%20%2B%20.intunewin-0078D4?logo=windows" alt="Instalador MSI">
  <img src="https://img.shields.io/badge/runs%20as-NT%20AUTHORITY%5CSYSTEM-00A4EF" alt="Serviço SYSTEM">
  <img src="https://img.shields.io/badge/managed%20by-Intune%20%26%20GPO%20(ADMX)-0078D4" alt="Intune e GPO">
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="MIT"></a>
</p>

# Intune-WinAutoRepair

**Um agente de manutenção para Windows 11 24H2 ou posterior que limpa todos os perfis de usuário, repara o repositório de componentes e os arquivos de sistema com DISM e SFC, e é configurado somente por políticas ADMX no Microsoft Intune ou no Group Policy.**

O WinAutoRepair é um serviço nativo do Windows (`WinAutoRepair.exe`, .NET Framework 4.8, x64, executado como `NT AUTHORITY\SYSTEM`) instalado por um pacote do Windows Installer de 64 bits (`WinAutoRepair.msi`). Não há console para entrar nem script para agendar: você importa dois arquivos de modelo, define oito políticas e implanta o MSI como app Win32. Na agenda que você definir, o serviço libera espaço em disco em **todos os perfis de usuário**, executa **DISM** e **SFC**, grava logs CMTrace e um resumo JSON na pasta de logs do Intune Management Extension e volta a ficar em repouso. Ele nunca reinicia o dispositivo.

## Por que a 3.0

| | 3.0 |
|---|---|
| **Limpeza que realmente limpa** | A 2.x dependia do `cleanmgr`, que, executado como SYSTEM, só enxerga o perfil do SYSTEM; por isso as pastas temporárias, os caches de navegadores, os crash dumps e as Lixeiras dos usuários continuavam no disco. Na 3.0 um limpador nativo percorre **todos os perfis** (locais, de domínio e do Entra ID) e os manipuladores da Limpeza de Disco dos grupos habilitados ainda rodam no serviço SYSTEM. |
| **Reparo verificado** | `DISM /RestoreHealth`, depois `SFC /scannow`, depois uma segunda passada do SFC quando a primeira reparou arquivos ou não conseguiu reparar tudo. O CI prova de ponta a ponta: corrompe um arquivo de sistema protegido, para o serviço no meio do DISM e confere que o ciclo é retomado e que o SFC restaura o arquivo original. |
| **Proteção contra desinstalação que funciona com o Intune** | Com uma senha definida por política, `msiexec /x` sem ela falha com o erro 1603 e é revertido. O comando de desinstalação do app Win32 do Intune aceita a senha, então a desinstalação em massa continua possível. Atualizações e autoatualizações nunca são bloqueadas. |
| **Autoatualização controlada por ADMX** | Origem, versão fixada, impressão digital do assinante e agenda são configurações de política. Todo pacote é verificado (SHA-256 e/ou Authenticode, identidade do produto, versão) antes de o `msiexec` rodar, e rebaixamentos nunca são instalados. |
| **100% silencioso** | Um serviço na Session 0. DISM, SFC e `cleanmgr` rodam ocultos, com prioridade abaixo do normal, dentro de um Job Object. Sem interface de usuário e sem prompts, e o agente nunca reinicia o dispositivo (o evento 1004 informa que um reinício é necessário). |
| **Uma única plataforma suportada** | Windows 11, versão 24H2 (build 26100) ou posterior, 64 bits. O MSI recusa qualquer coisa mais antiga; assim há um único comportamento a testar, e o CI o testa. |

> **Atualizando da 2.x:** o ADMX foi reescrito (8 políticas em uma categoria, em vez de 16 em 8), então **os valores de política da 2.x são ignorados** e as configurações precisam ser refeitas. Remova os perfis que usam o modelo da 2.x e o próprio modelo da 2.x antes de importar os arquivos da 3.0 (substituir um ADMX importado no lugar não é algo que este projeto testa). Veja a [página de atualização na wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Atualizando-da-2x) e o [changelog](CHANGELOG.md#300---2026-12-12).

## Download

Versão **3.0.0**. Links diretos para os arquivos da [versão mais recente](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest):

| Arquivo | Para que serve |
|---|---|
| [**WinAutoRepair.msi**](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.msi) | O agente: pacote Windows Installer de 64 bits (silencioso: `msiexec /i WinAutoRepair.msi /qn`) |
| [**WinAutoRepair.intunewin**](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.intunewin) | O mesmo MSI empacotado para um aplicativo Win32 do Intune, com o script de desinstalação |
| [**WinAutoRepair.admx**](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.admx) | Modelo de política: envie no Intune (*Import ADMX*) ou copie para `PolicyDefinitions` |
| [**WinAutoRepair.adml**](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.adml) | Arquivo de idioma inglês (en-US) do modelo, enviado junto com o ADMX |
| [WinAutoRepair-ADMX.zip](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair-ADMX.zip) | O ADMX e o `en-US\WinAutoRepair.adml` na estrutura de pastas |
| [WinAutoRepair-IntuneScripts.zip](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair-IntuneScripts.zip) | Scripts de detecção, desinstalação, correção e conformidade personalizada |
| [SHA256SUMS.txt](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/SHA256SUMS.txt) | SHA-256 de cada arquivo, para conferir o download |

## Conteúdo

- [Download](#download)
- [Requisitos](#requisitos)
- [Início rápido com o Microsoft Intune](#início-rápido-com-o-microsoft-intune)
- [As oito políticas](#as-oito-políticas)
- [Como funciona um ciclo de manutenção](#como-funciona-um-ciclo-de-manutenção)
- [Proteção contra desinstalação](#proteção-contra-desinstalação)
- [Autoatualização do agente](#autoatualização-do-agente)
- [Como fica em um dispositivo](#como-fica-em-um-dispositivo)
- [Linha de comando](#linha-de-comando)
- [Logs e eventos](#logs-e-eventos)
- [Group Policy](#group-policy)
- [Segurança](#segurança)
- [Como é testado](#como-é-testado)
- [Compilando a partir do código-fonte](#compilando-a-partir-do-código-fonte)
- [Documentação](#documentação)

---

## Requisitos

| Item | Requisito |
|---|---|
| Sistema operacional | Windows 11, versão 24H2 (build 26100) ou posterior, 64 bits. O MSI verifica o número da build, não a edição (o CI roda no Windows Server 2025, que também é a build 26100). Em uma build mais antiga a instalação falha com o erro 1603; o CI verifica isso no Windows Server 2022, build 20348. |
| Runtime | .NET Framework 4.8 ou posterior (nativo no Windows 11; o MSI verifica) |
| Gerenciamento | Microsoft Intune (*Imported Administrative templates*) ou Group Policy do Active Directory |
| O que é instalado | Por máquina, em `C:\Program Files\WinAutoRepair`: o serviço `WinAutoRepair` ("WinAutoRepair Maintenance Agent", `LocalSystem`, início automático atrasado, reinício após 60 segundos em caso de falha), os modelos em `C:\Program Files\WinAutoRepair\PolicyDefinitions` e a entrada em `App Paths` para `WinAutoRepair.exe` |

Instalar só o MSI ainda não faz nada: enquanto a política **Enable automatic maintenance** não estiver *Enabled*, não há execuções agendadas, e a autoatualização e a proteção contra desinstalação também vêm desligadas por padrão.

---

## Início rápido com o Microsoft Intune

Baixe a **[versão mais recente](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest)**. Ela contém `WinAutoRepair.intunewin`, `WinAutoRepair.msi`, `WinAutoRepair.admx`, `WinAutoRepair.adml`, `WinAutoRepair-ADMX.zip`, `WinAutoRepair-IntuneScripts.zip`, `WinAutoRepair-update.json` e `SHA256SUMS.txt`.

**1. Importe os modelos.** *Devices › Configuration › Import ADMX*: envie `ADMX/WinAutoRepair.admx` junto com `ADMX/en-US/WinAutoRepair.adml` (ambos estão em `WinAutoRepair-ADMX.zip`) e aguarde o status *Available*. Só o ADML en-US é distribuído, então os nomes das políticas e das opções ficam em inglês no Intune e no Group Policy.

<p align="center"><img src="docs/images/intune/01-import-admx.png" alt="WinAutoRepair.admx 3.0 importado e com status Available no Intune" width="80%"></p>

**2. Crie o perfil de configuração.** *Create › New policy › Windows 10 and later › Templates › Imported Administrative templates* (o Intune usa esse nome de plataforma também para o Windows 11). As configurações ficam em **Computer Configuration › WinAutoRepair**. Uma primeira linha de base sensata:

| Configuração | Linha de base sugerida |
|---|---|
| **Enable automatic maintenance** | Enabled, Operation mode *Full* |
| **Maintenance schedule** | Enabled, Weekly, quarta-feira 02:00, atraso aleatório de 30 minutos, catch-up ligado (são também os padrões) |
| **Disk cleanup** | Enabled com os padrões, ou Not configured |
| **Agent self-update** | Opcional. Enabled com a origem vazia acompanha as versões oficiais do GitHub |
| **Uninstall protection** | Opcional. Enabled com um valor `sha256:<hex>` (veja abaixo) |

Tudo que você deixar *Not configured* usa os padrões internos listados na [referência de políticas](docs/POLICIES.pt-BR.md). As configurações são de dispositivo: atribua o perfil a grupos de **dispositivos**.

<p align="center"><img src="docs/images/intune/03-settings-list.png" alt="A categoria WinAutoRepair com suas oito configurações, todas Not configured" width="80%"></p>

<p align="center"><img src="docs/images/intune/15-settings-enabled.png" alt="As mesmas oito configurações com o estado Enabled" width="80%"></p>

**3. Implante o agente como app Win32** com `WinAutoRepair.intunewin`:

| Configuração | Valor |
|---|---|
| Comando de instalação | `msiexec /i "WinAutoRepair.msi" /qn /norestart` |
| Comando de desinstalação | `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1 -Password "<senha de desinstalação>"`. O script está dentro do `.intunewin`; retire `-Password` quando a proteção contra desinstalação estiver desligada. |
| Comportamento de instalação | System |
| Requisitos | Arquitetura do sistema operacional: 64 bits. O próprio MSI recusa builds anteriores à 26100 (a tentativa de instalação falha com o erro 1603), então nenhuma outra regra de requisito é necessária para a correção. |
| Regra de detecção | **Custom script** `Intune/Win32App/Detect-WinAutoRepair.ps1` (de `WinAutoRepair-IntuneScripts.zip`). Aceita qualquer versão igual ou superior à `$RequiredVersion` definida no script (ajuste-a para a versão do pacote que você enviar), então continua valendo após uma autoatualização. |
| Atribuição | Required, grupos de dispositivos |

> Não use detecção por código de produto do MSI junto com a autoatualização: cada versão tem um novo código de produto. O script de desinstalação localiza o produto pelo `UpgradeCode` fixo, portanto também continua funcionando após autoatualizações.

**4. Monitore (opcional).** *Remediations* com `Intune/Remediation/*.ps1` e *Custom compliance* com `Intune/Compliance/*` mostram no portal o último resultado, as falhas e os dispositivos sem manutenção recente.

Passo a passo com todas as telas: **[Wiki › Implantação no Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantacao-Intune)**.

---

## As oito políticas

Todas as políticas ficam em uma única categoria, **Computer Configuration › Administrative Templates › WinAutoRepair**, e gravam em `HKLM\SOFTWARE\Policies\WinAutoRepair`. O agente as lê em tempo real (em segundos, sem reiniciar). *Disabled* e *Not configured* se comportam do mesmo jeito: valem os padrões internos, o que, nas políticas 1, 3, 7 e 8, significa que o recurso fica desligado.

| # | Política | Finalidade | Padrões principais |
|---|---|---|---|
| 1 | **Enable automatic maintenance** | Liga a manutenção agendada. Operation mode *Full* (limpeza e depois reparo), *Repair only*, *Disk cleanup only* ou *Audit only*; log detalhado | Desligada. Modo Full, log detalhado desligado |
| 2 | **Maintenance schedule** | Diária, semanal, quinzenal, mensal em um dia, mensal no enésimo dia da semana ou a cada N horas; hora e minuto; atraso aleatório; catch-up | Semanal, quarta-feira 02:00, atraso aleatório de até 30 min, catch-up ligado |
| 3 | **Run maintenance now (on demand)** | Uma execução para cada novo *Run token*, com um escopo, mesmo com a manutenção agendada desligada; opcionalmente ignora as condições de energia e rede | Desligada. Escopo Full, condições respeitadas |
| 4 | **Power and network conditions** | Exigir tomada, carga mínima da bateria, pausar durante a Economia de Bateria, não baixar arquivos de reparo em redes limitadas | Tomada não exigida, mínimo de 20 %, Economia de Bateria ignorada, redes limitadas não baixam arquivos de reparo |
| 5 | **System repair (DISM and SFC)** | Origem de reparo do DISM (WIM, ESD ou pasta) e *usar somente a origem de reparo* (`/LimitAccess`) | Vazio: Windows Update, ou WSUS conforme configurado |
| 6 | **Disk cleanup** | Grupos de limpeza, idade da Lixeira, idade mínima dos arquivos | Todos os grupos ligados, exceto Previous Windows installation, Old driver packages e Reset base; itens da Lixeira excluídos há mais de 30 dias; arquivos com menos de 2 dias são preservados |
| 7 | **Agent self-update** | Origem, versão fixada, impressão digital do assinante e agenda própria | Desligada. Origem vazia = versões oficiais do GitHub; semanal, terça-feira 12:00, atraso de até 120 min |
| 8 | **Uninstall protection** | Senha, ou `sha256:<hex>`, exigida para desinstalar | Desligada |

Todas as opções, valores de registro, faixas e padrões estão na **[referência de políticas](docs/POLICIES.pt-BR.md)** (gerada a partir do ADMX/ADML) e na **[referência de políticas da wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Referencia-de-Politicas)**.

---

## Como funciona um ciclo de manutenção

Um ciclo começa a partir de uma de cinco origens, nesta ordem de prioridade: a retomada de um ciclo interrompido, um reparo que foi adiado por reinício pendente, uma execução sob demanda (**Run maintenance now**, um novo *Run token*), um `trigger` local e a agenda (incluindo o catch-up de uma ocorrência perdida enquanto o dispositivo estava desligado). Só um ciclo roda por vez em um dispositivo.

Antes de começar, o ciclo verifica as **condições de energia e rede** (política 4). Depois, no modo *Full*:

1. **Limpeza de disco**, como SYSTEM, em duas partes: um **limpador nativo** que percorre todos os perfis, as pastas temporárias do Windows e das contas de serviço do sistema e a Lixeira de todas as unidades fixas; depois os **manipuladores da Limpeza de Disco** (`cleanmgr /sagerun:4242`) dos grupos habilitados.
2. **Reparo**: `DISM /RestoreHealth`, `SFC /scannow` e uma segunda passada do SFC quando necessário.
3. **Limpeza do repositório de componentes** (`DISM /StartComponentCleanup`), no máximo a cada 7 dias, nunca com reinício pendente.
4. **Resultado**: evento 1000 (sucesso), 1001 (aviso) ou 1002 (falha), o log CMTrace e o `WinAutoRepair-Summary.json`. O evento 1004 é acrescentado quando um reinício é necessário.

### Limpeza de disco

<table><tr>
<td width="46%"><img src="docs/images/intune/09-cleanup.png" alt="Política Disk cleanup no Intune com seus valores padrão"></td>
<td valign="top">

O limpador nativo visita todos os perfis listados no registro (contas locais, de domínio e do Entra ID), então também alcança usuários que não estão com a sessão aberta.

Grupos: arquivos temporários, caches de navegadores (Edge, Chrome, Brave, Firefox, o cache do novo Teams, INetCache), arquivos do Windows Update e limpeza do repositório de componentes, relatórios de erro e crash dumps, caches do sistema (miniaturas, shaders, histórico do Defender), a Lixeira e os grupos opcionais *Previous Windows installation*, *Old driver packages* e *Reset base*.

**Os manipuladores da Limpeza de Disco (`cleanmgr`) rodam somente dentro do serviço SYSTEM.** O `cleanmgr` foi feito para um usuário interativo e pode esperar para sempre por uma janela oculta fora do SYSTEM; por isso, um `WinAutoRepair.exe run` no console ignora essa etapa ("Disk Cleanup handlers run only in the SYSTEM service") e ainda executa o limpador nativo e a limpeza do repositório de componentes. Os grupos opcionais *Previous Windows installation* e *Old driver packages* são executados por esses manipuladores, então só têm efeito nas execuções iniciadas pelo serviço (agenda, sob demanda, `trigger`).

</td></tr></table>

O que a limpeza nunca faz: seguir links ou junctions, excluir arquivos em uso, tocar em arquivos mais novos que a idade mínima (2 dias por padrão, medida pelo mais recente entre a data de criação e a da última gravação) ou tocar em cookies, senhas, favoritos, histórico e extensões. A Lixeira é limpa pela data de exclusão: itens excluídos há menos do que o número de dias configurado (30 por padrão) permanecem. *Audit only* mede o que seria liberado e não exclui nada. Detalhes: **[Wiki › Limpeza de disco](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Limpeza-de-Disco)**.

### Reparo do sistema

1. `DISM /Online /Cleanup-Image /RestoreHealth` (com a sua origem de reparo e `/LimitAccess` quando configurados).
2. `SFC /scannow`.
3. Uma segunda passada do SFC quando a primeira reparou arquivos ou não conseguiu reparar tudo.

Salvaguardas: um **reinício pendente adia o reparo** para logo depois do próximo boot; em uma **rede limitada** sem origem local o DISM só executa `/ScanHealth`; menos de 1 GB livre na unidade do sistema faz o reparo falhar em vez de começar; o agente **nunca reinicia o dispositivo** e gera o evento 1004 quando um reinício é necessário. *Ignore power and network conditions* (política 3, ou `run --force`) também ignora o adiamento por reinício pendente e a verificação de espaço livre. Detalhes: **[Wiki › Reparo: DISM e SFC](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Reparo-DISM-e-SFC)**.

### Interrupções

Se um reinício, desligamento ou queda de energia interromper um ciclo, o serviço encerra a árvore de ferramentas, guarda um checkpoint por etapa e retoma a etapa inacabada depois do próximo boot (no máximo 3 tentativas, para que um ciclo com falha não entre em laço). Uma execução sob demanda iniciada com *Ignore power and network conditions* é retomada com o mesmo bypass; uma execução agendada é retomada sob as condições normais.

---

## Proteção contra desinstalação

<table><tr>
<td width="46%"><img src="docs/images/intune/14-uninstall-protection.png" alt="Política Uninstall protection no Intune com um valor sha256"></td>
<td valign="top">

Com a política habilitada e uma senha definida, remover o agente sem a senha falha com o erro **1603** do Windows Installer, a desinstalação é revertida e o evento **1022** é registrado. Uma senha correta registra o evento **1023**. Atualizações e autoatualizações nunca são bloqueadas.

```powershell
# Comando de desinstalação do app Win32 do Intune
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1 -Password "sua senha"

# Sem o Intune
msiexec /x {ProductCode} UNINSTALL_PASSWORD="sua senha" /qn
```

Para desinstalar em massa sem senha, coloque a política em *Disabled* para o grupo, espere a aplicação e então desinstale.

</td></tr></table>

A verificação roda dentro do MSI como uma ação personalizada adiada executada como SYSTEM (`WinAutoRepair.exe uninstall-check`), antes de qualquer remoção. A propriedade `UNINSTALL_PASSWORD` e a linha de comando da ação são ocultas, então a senha não vai para o log do MSI. O serviço restringe `HKLM\SOFTWARE\Policies\WinAutoRepair\UninstallProtection` a SYSTEM (controle total) e Administrators (leitura).

Guarde o valor da política como `sha256:<64 caracteres hexadecimais>` para que a senha em texto simples nunca fique nos dispositivos; o comando de desinstalação ainda carrega a senha em texto simples, que o Intune mantém na definição do app e que pode aparecer nos logs do Intune Management Extension. Isto é **resistência a adulteração contra usuários e remoções acidentais, não uma barreira contra administradores locais**. Leia as ressalvas no [SECURITY.md](SECURITY.md#proteção-contra-desinstalação) e na [página da wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Protecao-da-Desinstalacao).

---

## Autoatualização do agente

O serviço pode se atualizar sozinho na própria agenda (política 7). A **Source** (vazia = as versões oficiais do GitHub) pode ser `owner/repo`, uma URL HTTPS para `WinAutoRepair-update.json` ou `WinAutoRepair.msi`, ou um caminho UNC ou pasta. Opcionalmente, fixe uma versão e a impressão digital de um assinante.

Antes de o `msiexec` rodar, todo pacote é verificado:

- **A evidência de integridade é obrigatória**: um SHA-256 da versão (`SHA256SUMS.txt`, um arquivo `.sha256` ou o manifesto) que confira e/ou uma assinatura **Authenticode** válida. Com a impressão digital do assinante definida, a assinatura é obrigatória e o certificado precisa coincidir.
- **Identidade do produto**: o `ProductName` do MSI é `WinAutoRepair`, o `UpgradeCode` é o deste produto e o `ProductVersion` é igual à versão anunciada pela origem.
- **Versão**: mais nova que a instalada, ou exatamente a versão fixada. **Rebaixamentos nunca são instalados.**

Uma atualização agendada espera enquanto a manutenção roda, espera uma rede sem limite de dados e respeita as condições de energia, e é confirmada depois de o serviço reiniciar (eventos 1030 a 1034). `WinAutoRepair.exe update --now` inicia uma atualização imediatamente, mesmo com a política não habilitada; ele ignora as condições de energia e de rede limitada, mas ainda espera um ciclo de manutenção em andamento. As versões oficiais **não têm assinatura Authenticode**; por isso, com a origem padrão, a evidência é o SHA-256 publicado na mesma versão. Para fixar um assinante, assine o MSI com o seu próprio certificado e hospede-o em uma origem sob seu controle (veja o [SECURITY.md](SECURITY.md#integridade-da-autoatualização)). Detalhes: **[Wiki › Autoatualização](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Autoatualizacao)**.

---

## Como fica em um dispositivo

Estas capturas de tela foram feitas em um runner Windows Server 2025 (build 26100, a mesma base de manutenção do Windows 11 24H2) com o MSI 3.0.0 e os modelos instalados; a captura é automatizada pelo [workflow de screenshots](.github/workflows/screenshots.yml), que as atualiza sempre que a ferramenta de captura muda.

**Editor de Política de Grupo Local.** Os modelos adicionam uma categoria com oito configurações. O painel de ajuda mostra o mesmo texto que o Intune mostra.

<p align="center"><img src="docs/images/screens/gpedit-tree.png" alt="Editor de Política de Grupo Local com a categoria WinAutoRepair e suas oito configurações" width="80%"></p>

**Uma caixa de diálogo de política.** *Disk cleanup* com todas as opções, seus padrões e o texto de ajuda completo. As demais caixas seguem o mesmo layout; as duas próximas mostram as configurações de agenda e de autoatualização.

<p align="center"><img src="docs/images/screens/gpedit-cleanup.png" alt="A caixa de diálogo da política Disk cleanup" width="70%"></p>

<table><tr>
<td width="50%"><img src="docs/images/screens/gpedit-schedule.png" alt="A caixa de diálogo da política Maintenance schedule"></td>
<td width="50%"><img src="docs/images/screens/gpedit-selfupdate.png" alt="A caixa de diálogo da política Agent self-update"></td>
</tr></table>

**O serviço.** `WinAutoRepair Maintenance Agent` no console de Serviços, com a sua descrição. Ele roda como LocalSystem e inicia com início automático atrasado.

<p align="center"><img src="docs/images/screens/services-msi.png" alt="Console de Serviços com o WinAutoRepair Maintenance Agent selecionado" width="80%"></p>

**A política no registro.** Cada configuração é um valor simples em `HKLM\SOFTWARE\Policies\WinAutoRepair` (aqui, a chave `Schedule` com seus valores padrão), gravado pelo Intune ou pelo Group Policy e lido em tempo real pelo serviço.

<p align="center"><img src="docs/images/screens/regedit.png" alt="Editor do Registro mostrando HKLM\SOFTWARE\Policies\WinAutoRepair\Schedule" width="80%"></p>

---

## Linha de comando

`C:\Program Files\WinAutoRepair\WinAutoRepair.exe` (também registrado em *App Paths*; a saída é em inglês):

```powershell
WinAutoRepair.exe status [--json]      # serviço, agenda, próxima execução, último resultado, estado da autoatualização
WinAutoRepair.exe policy [--json]      # política efetiva lida do registro (nunca mostra a senha)
WinAutoRepair.exe trigger              # pede ao serviço SYSTEM que inicie um ciclo agora (administrador)
WinAutoRepair.exe run [--force] [--audit | --repair-only | --cleanup-only] [--verbose]   # executa neste console (administrador)
WinAutoRepair.exe update [--check] [--json]   # verifica a origem, baixa e valida, nunca instala (0 = atual, 10 = atualização disponível, 1 = falha)
WinAutoRepair.exe update --now         # pede ao serviço que baixe, valide e instale a atualização agora
WinAutoRepair.exe version
WinAutoRepair.exe help
```

- `trigger`, `run` e `update` exigem um prompt elevado (caso contrário, código de saída 5). `status` e `policy` não exigem.
- `trigger` inicia um ciclo no serviço com o Operation mode efetivo, mesmo que *Enable automatic maintenance* não esteja habilitada. Ele respeita as condições de energia e rede.
- `run` executa no console em que você está, então os manipuladores da Limpeza de Disco são ignorados (veja [Limpeza de disco](#limpeza-de-disco)). Exige que *Enable automatic maintenance* esteja habilitada e respeita as condições de energia e rede, a menos que você acrescente `--force`, que ignora as duas coisas. `--audit`, `--repair-only` e `--cleanup-only` substituem o Operation mode.

<p align="center"><img src="docs/images/screens/console-run.png" alt="Um PowerShell elevado executando WinAutoRepair.exe run --cleanup-only --force" width="90%"></p>

A execução acima liberou 307,8 MB nos perfis do dispositivo, ignorou os manipuladores da Limpeza de Disco por não ser o serviço SYSTEM, limpou o repositório de componentes e terminou em 15 segundos.

<p align="center"><img src="docs/images/screens/console-status.png" alt="Saída de WinAutoRepair.exe status" width="80%"></p>

O `status` mostra a configuração e o estado efetivos: se a manutenção está habilitada, a agenda e a próxima execução, a última execução e o resultado, o espaço liberado, qualquer adiamento ou reinício pendente, se a proteção contra desinstalação está ligada e a origem, a agenda e a próxima verificação da autoatualização. Referência completa: **[Wiki › CLI](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-CLI)**.

---

## Logs e eventos

Pasta: `C:\ProgramData\Microsoft\IntuneManagementExtension\Logs` (coletada pelo *Collect diagnostics* do Intune).

| Arquivo | Conteúdo |
|---|---|
| `WinAutoRepair.log` | Log CMTrace principal (UTF-8 com BOM), rotacionado em 5 MB, 4 arquivos mantidos |
| `WinAutoRepair-Summary.json` | Resultado legível por máquina do último ciclo (`schemaVersion` 3.0) |
| `WinAutoRepair-DISM.log` | Log do DISM (`/LogLevel:3`) |
| `WinAutoRepair-SFC.log` | Linhas `[SR]` extraídas do `CBS.log` |
| `WinAutoRepair-SelfUpdate-msiexec.log` | Log detalhado do msiexec da última autoatualização |

<p align="center"><img src="docs/images/screens/cmtrace.png" alt="WinAutoRepair.log em um visualizador no estilo CMTrace: um ciclo de reparo retomado depois de um reinício" width="90%"></p>

As entradas acima vêm do log real do agente (um ciclo de reparo retomado depois de o serviço reiniciar: DISM, SFC, a segunda passada do SFC e o resumo); a janela é uma renderização no estilo do CMTrace.

**Log de eventos** (*Application*, origem `WinAutoRepair`): `1000` sucesso · `1001` aviso · `1002` falha · `1003` adiado · `1004` reinício necessário · `1010` ciclo iniciado · `1011` interrompido, checkpoint salvo · `1020` serviço iniciado · `1021` desinstalado · `1022` desinstalação bloqueada · `1023` desinstalação autorizada · `1030` atualização disponível · `1031` atualizado · `1032` instalando atualização · `1033` falha na atualização · `1034` pacote de atualização rejeitado.

---

## Group Policy

1. Copie `ADMX/WinAutoRepair.admx` e `ADMX/en-US/WinAutoRepair.adml` para o Central Store (`\\<domínio>\SYSVOL\<domínio>\Policies\PolicyDefinitions` e a pasta `en-US` dele).
2. Atribua o `WinAutoRepair.msi` com *Computer Configuration › Policies › Software Settings › Software installation*, ou com a sua ferramenta de distribuição de software: `msiexec /i WinAutoRepair.msi /qn /norestart`.
3. Configure **Computer Configuration › Policies › Administrative Templates › WinAutoRepair** (veja [as capturas do Editor de Política de Grupo](#como-fica-em-um-dispositivo)).

Em máquinas autônomas, `msiexec /i WinAutoRepair.msi /qn INSTALL_LOCAL_ADMX=1` também copia os modelos para `C:\Windows\PolicyDefinitions` (a escolha é lembrada nas atualizações). Detalhes: **[Wiki › Implantação com Group Policy](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantacao-GPO)**.

---

## Segurança

O agente roda como SYSTEM, então o que ele executa é rigidamente limitado: configuração somente a partir da chave de política (com valores validados por faixa), binários fixos do `System32` iniciados sem shell, processos filhos em um Job Object, uma limpeza restrita a locais conhecidos de cache, temporários, dumps e Lixeira que nunca segue links, e pacotes de autoatualização baixados para uma pasta restrita a SYSTEM e Administradores e instalados somente depois de verificados. O modelo de ameaças completo, incluindo contra o que a proteção contra desinstalação protege e contra o que não protege, está no **[SECURITY.md](SECURITY.md#português)**. Relate vulnerabilidades de forma privada pelo GitHub (*Security › Report a vulnerability*), não em uma issue pública.

---

## Como é testado

O CI roda a cada push em `main` (pushes só de documentação são ignorados) e a cada pull request, em runners `windows-2025` do GitHub Actions (build 26100 do Windows):

- **26 testes xUnit**: cálculo de agenda, carregamento de política, regras de limpeza, proteção contra desinstalação, a máquina de estados da autoatualização e a paridade entre o ADMX/ADML e o esquema de políticas em C#. Eles também rodam no Linux.
- **Testes de ponta a ponta como SYSTEM** (Pester): instalação do MSI e configuração do serviço; recarga da política em tempo real, incluindo uma rajada de 40 alterações; uma **limpeza real em um segundo perfil de usuário** (arquivos temporários, caches do Edge, Chrome e Firefox, INetCache, crash dumps, relatórios de erro, miniaturas, caches de shaders, Lixeira) que preserva arquivos recentes, arquivos em uso, favoritos e cookies, dados atrás de junctions e itens novos da Lixeira; *Audit only* não altera nada; um **reparo real**: um arquivo de sistema protegido (`tree.com`) é corrompido, o serviço é parado no meio do DISM (a árvore de processos é encerrada), o ciclo é retomado depois do reinício e o SFC restaura o arquivo original; um ciclo por vez; **autoatualização 3.0.0 para 3.0.1** a partir de uma pasta, com um pacote adulterado rejeitado antes; **proteção contra desinstalação** (`msiexec /x` sem senha e com senha errada retorna 1603, a senha nunca aparece no log do MSI, o script do Intune com a senha remove tudo).
- Um teste negativo: no Windows Server 2022 (build 20348) o MSI se recusa a instalar (1603).
- PSScriptAnalyzer nos scripts PowerShell.

O que o CI não consegue provar: o comportamento do portal do Intune (os passos do app Win32 e do perfil acima seguem as capturas de tela feitas em um centro de administração real, mas nenhum teste automatizado dirige o portal) e o comportamento em notebooks físicos (as condições de bateria e de rede limitada são testadas em unidade com entradas simuladas).

---

## Compilando a partir do código-fonte

Pré-requisitos no Windows: **.NET 8 SDK** (o WiX Toolset v5 e o `IntuneWinAppUtil.exe` são restaurados ou baixados automaticamente).

```powershell
dotnet test .\WinAutoRepair.sln -c Release      # testes de unidade + paridade ADMX/ADML/C#
.\tools\Build-Release.ps1                       # dist\: MSI, .intunewin, ZIPs do ADMX e do Intune, manifesto de atualização, SHA256SUMS.txt
.\tools\Build-Release.ps1 -Version 3.0.1 -OutputDirectory .\dist-next -SkipIntuneWin   # um pacote de teste mais novo (usado pelo teste de autoatualização)
python3 tools/New-PolicyReference.py            # regenera docs/POLICIES.md e docs/POLICIES.pt-BR.md a partir do ADMX/ADML
python3 tools/New-PolicyReference.py --check    # falha quando esses dois arquivos estão desatualizados
```

A versão do produto fica somente em `Directory.Build.props`; os testes falham se os assemblies, o MSI ou o script de detecção divergirem. O workflow de release publica os arquivos quando uma tag `v*` é enviada. Detalhes: **[Wiki › Compilação](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Compilacao)**.

---

## Documentação

| | English | Português |
|---|---|---|
| Wiki | [Home](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki) | [Início](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio) |
| Implantação no Intune | [Deploy with Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Deploy-with-Intune) | [Implantação no Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantacao-Intune) |
| Referência de políticas | [Wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Policy-Reference) · [docs/POLICIES.md](docs/POLICIES.md) | [Wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Referencia-de-Politicas) · [docs/POLICIES.pt-BR.md](docs/POLICIES.pt-BR.md) |
| Tópicos | [Uninstall Protection](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Uninstall-Protection) · [Disk Cleanup](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Disk-Cleanup) · [Repair: DISM and SFC](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Repair-DISM-and-SFC) · [Agent Self-Update](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Agent-Self-Update) | [Proteção da desinstalação](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Protecao-da-Desinstalacao) · [Limpeza de disco](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Limpeza-de-Disco) · [Reparo: DISM e SFC](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Reparo-DISM-e-SFC) · [Autoatualização](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Autoatualizacao) |
| Atualizando da 2.x | [Upgrading from 2.x](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Upgrading-from-2.x) | [Atualizando da 2.x](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Atualizando-da-2x) |
| Solução de problemas | [Troubleshooting](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/Troubleshooting) | [Solução de problemas](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Solucao-de-Problemas) |
| Arquitetura | [docs/ARCHITECTURE.md](docs/ARCHITECTURE.md) | [docs/ARCHITECTURE.pt-BR.md](docs/ARCHITECTURE.pt-BR.md) |
| Segurança | [SECURITY.md](SECURITY.md) | [SECURITY.md](SECURITY.md#português) |
| Changelog | [CHANGELOG.md](CHANGELOG.md) | [CHANGELOG.md](CHANGELOG.md) |

---

## Licença

Distribuído sob a **[Licença MIT](LICENSE)** © Sérgio Sant'Ana Júnior.
