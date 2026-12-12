[English](CHANGELOG.md) · **Português (Brasil)**

# Changelog

Todas as alterações relevantes deste projeto estão documentadas neste arquivo. O formato segue o [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/) e o projeto usa o [Versionamento Semântico](https://semver.org/lang/pt-BR/).

## [1.1.0] - 2026-12-12

Versão pública inicial.

### Plataforma e instalador

- Serviço do Windows `WinAutoRepair` (**WinAutoRepair Maintenance Agent**), executado como LocalSystem, com início automático atrasado e reinício em caso de falha. .NET Framework 4.8, x64.
- `WinAutoRepair.msi` de 64 bits (WiX v5) para Windows 11, versão 24H2 (build 26100) ou posterior. Em um Windows mais antigo ou de 32 bits, ou sem o .NET Framework 4.8, a instalação falha com 1603. Downgrades são recusados.
- Propriedades do MSI `INSTALL_LOCAL_ADMX=1` (copia os modelos para `C:\Windows\PolicyDefinitions`) e `UNINSTALL_PASSWORD`.
- `WinAutoRepair.intunewin` para um aplicativo Win32 do Intune, com o script de desinstalação incluído.

### Políticas

- Oito políticas de computador em uma categoria ADMX, **WinAutoRepair**, com um ADML em inglês: Enable automatic maintenance, Maintenance schedule, Run maintenance now (on demand), Power and network conditions, System repair (DISM and SFC), Disk cleanup, Agent self-update e Uninstall protection.
- Valores em `HKLM\SOFTWARE\Policies\WinAutoRepair`, aplicados em cerca de um segundo depois de uma alteração, sem reiniciar o serviço. Números fora da faixa são ajustados ao limite mais próximo e valores inválidos voltam aos padrões.
- Modos de operação: Full, Repair only, Disk cleanup only e Audit only.

### Agendamento

- Diária, semanal, a cada duas semanas, mensal em um dia do mês, mensal no N-ésimo dia da semana e a cada N horas, no horário local do dispositivo.
- Atraso aleatório determinístico por dispositivo (até 240 minutos) e recuperação da execução perdida (catch-up) quando o dispositivo estava desligado ou em suspensão.
- Execuções sob demanda por meio de um token de execução, com a opção de ignorar as condições de energia e de rede.

### Limpeza de disco

- Limpador nativo para todos os perfis de usuário do dispositivo: arquivos temporários, caches de navegadores (Edge, Chrome, Brave, Firefox, novo Teams), cache de download do Windows Update, relatórios de erro e dumps de falha, caches de shaders e de miniaturas e a Lixeira de todas as unidades fixas.
- Exclusão vinculada a handle, que nunca segue junções nem links simbólicos.
- Manipuladores da Limpeza de Disco do Windows por meio de `cleanmgr /sagerun:4242` no serviço SYSTEM, incluindo a remoção opcional da instalação anterior do Windows e de pacotes de drivers antigos.
- Limpeza do repositório de componentes no máximo a cada 7 dias, com `/ResetBase` opcional.
- O modo Audit informa quanto a limpeza liberaria.

### Reparo do sistema

- `DISM /RestoreHealth`, depois `SFC /scannow`, com uma segunda passagem do SFC quando a primeira reparou arquivos ou não conseguiu reparar todos.
- Resultado do DISM lido dos totais de corrupção no `CBS.log`; resultado do SFC lido das entradas `[SR]`.
- Origem de reparo opcional em WIM, ESD ou pasta, com ou sem o Windows Update.
- Reparo adiado para o próximo boot enquanto há uma reinicialização pendente e ignorado com menos de 1 GB livre na unidade do sistema.

### Confiabilidade

- Pontos de controle por etapa. Um ciclo interrompido por desligamento, reinicialização ou queda de energia é retomado após o próximo boot e pula as etapas já concluídas, em até três tentativas.
- Um ciclo por vez, por meio de um mutex de todo o sistema que usuários padrão não conseguem obter.
- As ferramentas rodam ocultas, com prioridade abaixo do normal, dentro de um Job Object com limites de tempo.
- Condições de energia e rede: energia da tomada, carga mínima da bateria, Economia de bateria e nenhum download de reparo em redes limitadas.
- O agente nunca reinicia o dispositivo; ele registra o evento 1004 quando é preciso reiniciar.

### Autoatualização

- Atualizações a partir das versões oficiais do GitHub, de outro repositório, de um manifesto ou MSI via HTTPS ou de um compartilhamento de arquivos, em agendamento próprio.
- Fixação de versão e um thumbprint de assinante fixado, opcional.
- Todo pacote tem o SHA-256 ou a assinatura fixada, a identidade do produto e a versão conferidos antes de o `msiexec` rodar. Downgrades nunca são instalados.
- Novas tentativas para erros de rede e instalações com falha, e eventos 1030 a 1034.

### Proteção de desinstalação

- A remoção exige uma senha, armazenada como texto simples ou como `sha256:<hex>`. Atualizações nunca são bloqueadas.
- O serviço restringe a chave de política a SYSTEM e a Administrators somente leitura enquanto a política está ativada.

### Linha de comando

- `WinAutoRepair.exe status`, `policy`, `run`, `trigger`, `update`, `version` e `help`, com saída em JSON para `status`, `policy` e `update`.

### Logs e monitoramento

- Log em formato CMTrace `WinAutoRepair.log` na pasta de logs do Intune Management Extension, com rotação, mais os logs do DISM e do SFC.
- `WinAutoRepair-Summary.json` com o resultado de cada etapa da última execução.
- Origem de eventos `WinAutoRepair` no log de eventos Application, eventos 1000 a 1034.
- Scripts do Intune: detecção pela versão, um script de desinstalação que localiza o produto pelo UpgradeCode, um par de Remediations e um script de conformidade personalizada com as regras dele.

### Compilação e publicação

- `tools/Build-Release.ps1` compila o MSI, o pacote `.intunewin` (com um `IntuneWinAppUtil.exe` fixado), os arquivos ZIP, o manifesto de autoatualização e o `SHA256SUMS.txt`.
- CI no Windows Server 2025 com testes de unidade, PSScriptAnalyzer e testes de ponta a ponta que instalam o MSI e executam reparos reais como SYSTEM.

[1.1.0]: https://github.com/sesantanajr/Intune-WinAutoRepair/releases/tag/v1.1.0
