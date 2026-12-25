<p align="center">
  <a href="README.md">English</a> · <b>Português (Brasil)</b> · <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio">Wiki</a> · <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest">Versão mais recente</a>
</p>

<p align="center"><img src="docs/images/cover.png" alt="WinAutoRepair: reparo do Windows e limpeza de disco gerenciados por política do Intune"></p>

<p align="center">
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml"><img src="https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/ci.yml/badge.svg" alt="CI"></a>
  <a href="https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest"><img src="https://img.shields.io/github/v/release/sesantanajr/Intune-WinAutoRepair?label=release" alt="Versão mais recente"></a>
  <a href="LICENSE"><img src="https://img.shields.io/badge/license-MIT-green" alt="Licença MIT"></a>
</p>

# Intune-WinAutoRepair

O WinAutoRepair é um agente de manutenção para Windows 11 que você implanta e configura pelo Microsoft Intune ou pela Política de Grupo (GPO). Ele roda como um serviço do Windows na conta LocalSystem e, no agendamento que você definir, libera espaço em disco em todos os perfis de usuário, repara o repositório de componentes com o DISM e os arquivos do sistema com o SFC e registra o resultado em um log no formato CMTrace, em um resumo em JSON e no log de eventos Application. Ele nunca exibe janela, nunca solicita nada ao usuário e nunca reinicia o dispositivo. Dez políticas ADMX controlam tudo o que ele faz.

A [wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio) é o manual do administrador. Esta página é uma visão geral resumida.

## Download

Versão 1.2.0 ([o que há de novo](CHANGELOG.pt-BR.md#120---2026-12-25)). Links diretos para os arquivos da versão mais recente:

| Arquivo | Para que serve |
|---|---|
| [WinAutoRepair.msi](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.msi) | O agente, como pacote do Windows Installer de 64 bits. |
| [WinAutoRepair.intunewin](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.intunewin) | O aplicativo Win32 do Intune: o MSI e o script de desinstalação. |
| [WinAutoRepair.admx](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.admx) | Definições de política, para o Intune ou para o Repositório Central (Central Store) da Política de Grupo. |
| [WinAutoRepair.adml](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair.adml) | Texto das políticas em inglês (en-US) que acompanha o ADMX. |
| [WinAutoRepair-ADMX.zip](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair-ADMX.zip) | Os dois arquivos de modelo na estrutura do Repositório Central. |
| [WinAutoRepair-IntuneScripts.zip](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/WinAutoRepair-IntuneScripts.zip) | Scripts de detecção e de desinstalação para o aplicativo Win32, um par de scripts de Remediations e um script de conformidade personalizada. |
| [SHA256SUMS.txt](https://github.com/sesantanajr/Intune-WinAutoRepair/releases/latest/download/SHA256SUMS.txt) | Hash SHA-256 de cada arquivo da versão. |

Já usa a 1.1.0? A nova versão é instalada por cima da antiga e mantém o agendamento, o estado e as políticas. O [changelog](CHANGELOG.pt-BR.md#como-atualizar-a-partir-da-110) diz o que fazer com os modelos de política.

## Requisitos

- Windows 11, versão 24H2 (build 26100) ou posterior, 64 bits (x64). O MSI recusa builds mais antigos com o erro 1603.
- .NET Framework 4.8 ou posterior, que já vem com o Windows 11.
- Microsoft Intune (aplicativos Win32 e Imported Administrative templates) ou Política de Grupo do Active Directory.

## Início rápido com o Intune

1. No centro de administração do Intune, acesse **Devices** > **Configuration** > **Import ADMX** e importe o `WinAutoRepair.admx` com o `WinAutoRepair.adml`.
2. Acesse **Apps** > **Windows** > **Create** > **Windows app (Win32)** e carregue o `WinAutoRepair.intunewin`. Defina o comando de instalação como `msiexec /i "WinAutoRepair.msi" /qn /norestart`, o comando de desinstalação como `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1`, o comportamento de instalação como **System**, o sistema operacional mínimo como **Windows 11 24H2** e a regra de detecção como o script personalizado `Detect-WinAutoRepair.ps1`, que está no ZIP de scripts.
3. Crie um perfil de configuração a partir de **Imported Administrative templates**. Em **Computer Configuration** > **WinAutoRepair**, ative **Enable automatic maintenance** com **Operation mode** definido como **Audit only (report, change nothing)** no primeiro piloto.
4. Atribua o aplicativo e o perfil a um grupo de dispositivos piloto.
5. Em um dispositivo piloto, execute `"C:\Program Files\WinAutoRepair\WinAutoRepair.exe" status` em um prompt elevado.

![As configurações do WinAutoRepair em um perfil de configuração do Intune](docs/images/intune/15-settings-enabled.png)

*O Intune com os modelos da versão 1.1. A versão 1.2 acrescenta duas políticas a esta lista.*

O procedimento completo, com todos os campos do aplicativo Win32, das Remediations e da conformidade, está em [Primeiros passos](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Primeiros-Passos) e [Implantar com o Intune](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantar-com-Intune). Para o Active Directory, consulte [Implantar com Política de Grupo (GPO)](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantar-com-GPO).

## As dez políticas

| Política | O que controla |
|---|---|
| [Enable automatic maintenance](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Politica-Manutencao-Automatica) | Ativa a manutenção agendada e define o modo de operação: Full, Repair only, Disk cleanup only ou Audit only. |
| [Maintenance schedule](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Politica-Agendamento) | Diária, semanal, a cada duas semanas, mensal ou a cada N horas; horário, atraso aleatório por dispositivo e recuperação da execução perdida (catch-up). |
| [Run maintenance now (on demand)](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Politica-Executar-Agora) | Uma execução nos dispositivos de destino para cada novo token de execução. |
| [Power and network conditions](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Politica-Energia-e-Rede) | Energia da tomada (AC), carga mínima da bateria, Economia de bateria, downloads de reparo em redes limitadas e manter o dispositivo acordado durante uma execução. |
| [Wait until nobody is using the device](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Politica-Esperar-o-Usuario) | Nova na 1.2. Segura uma execução enquanto alguém está com a sessão aberta e desbloqueada, até uma espera máxima. |
| [System repair (DISM and SFC)](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Politica-Reparo-do-Sistema) | Uma origem de reparo em WIM, ESD ou pasta, se o DISM pode usar o Windows Update e uma verificação opcional do sistema de arquivos antes do reparo. |
| [Disk cleanup](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Politica-Limpeza-de-Disco) | Quais grupos de limpeza são executados, a retenção da Lixeira, a idade mínima dos arquivos e as pastas que nunca são limpas. |
| [Clean up when disk space is low](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Politica-Pouco-Espaco-em-Disco) | Nova na 1.2. Uma limpeza fora do agendamento quando a unidade do sistema fica sem espaço. |
| [Agent self-update](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Politica-Autoatualizacao) | Origem da atualização, fixação de versão, impressão digital (thumbprint) do assinante e agendamento da atualização. |
| [Uninstall protection](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Politica-Protecao-de-Desinstalacao) | Uma senha, ou o hash SHA-256 dela, necessária para remover o agente. |

Todas as configurações, nomes de valor, faixas e padrões estão listados em [docs/POLICIES.pt-BR.md](docs/POLICIES.pt-BR.md).

## Como funciona

O serviço lê `HKLM\SOFTWARE\Policies\WinAutoRepair` e aplica uma alteração cerca de 10 segundos depois que o último valor chega, sem reiniciar. Quando chega a hora de uma execução, ele verifica as condições de energia e se alguém está usando o dispositivo, limpa arquivos temporários, caches, dumps e a Lixeira em todos os perfis (sem seguir links), executa os manipuladores da Limpeza de Disco do Windows, repara o repositório de componentes com `DISM /RestoreHealth` e os arquivos do sistema com `SFC /scannow` e, no máximo a cada 7 dias, faz a limpeza do repositório de componentes. Uma reinicialização pendente adia o reparo para depois do próximo boot. Um ciclo interrompido por um desligamento é retomado após a reinicialização e pula as etapas que já foram concluídas. Só um ciclo roda por vez, e `WinAutoRepair.exe history` mostra os dez últimos. Entre duas execuções o serviço descansa: os testes de ponta a ponta medem no máximo 16 ms de processador em um minuto e 17 MB de memória.

![WinAutoRepair.exe status em um dispositivo](docs/images/screens/console-status.png)

Os detalhes estão em [Como funciona](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Como-Funciona) e, para quem contribui com o código, em [docs/ARCHITECTURE.pt-BR.md](docs/ARCHITECTURE.pt-BR.md). O agente é escrito em C#; [este registro](docs/decisions/0001-csharp-or-rust.pt-BR.md) explica, com medições, por que a versão 1.2 não foi reescrita em Rust.

## Documentação

- [Página inicial da wiki](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Inicio)
- [Linha de comando](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Linha-de-Comando)
- [Logs, eventos e monitoramento](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Logs-Eventos-e-Monitoramento)
- [Solução de problemas](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Solucao-de-Problemas)
- [Segurança](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Seguranca) e a [política de segurança](SECURITY.pt-BR.md)
- [Changelog](CHANGELOG.pt-BR.md)

## Compilação

No Windows, com o SDK do .NET 10:

```powershell
dotnet test WinAutoRepair.sln -c Release
.\tools\Build-Release.ps1
```

O `Build-Release.ps1` grava o MSI, o pacote `.intunewin`, os modelos, o ZIP de scripts, o manifesto de autoatualização e o `SHA256SUMS.txt` em `.\dist`. Consulte [Compilar o código-fonte](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Compilar-o-Codigo).

## Como contribuir

Issues e pull requests são bem-vindos. Leia o [CONTRIBUTING.pt-BR.md](CONTRIBUTING.pt-BR.md) antes. Relate problemas de segurança de forma privada, como descrito em [SECURITY.pt-BR.md](SECURITY.pt-BR.md).

## Licença

[MIT](LICENSE) © 2026 Sérgio Sant'Ana Júnior
