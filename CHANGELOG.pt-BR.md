[English](CHANGELOG.md) · **Português (Brasil)**

# Changelog

Todas as alterações relevantes deste projeto estão documentadas neste arquivo. O formato segue o [Keep a Changelog](https://keepachangelog.com/pt-BR/1.1.0/) e o projeto usa o [Versionamento Semântico](https://semver.org/lang/pt-BR/).

## [1.2.0] - 2026-12-25

Duas políticas novas, três configurações novas nas que já existiam, um histórico das últimas execuções e a correção de todos os defeitos encontrados em uma revisão completa do agente, dos modelos e dos scripts. O agente continua sendo um programa pequeno em C# sobre o .NET Framework do Windows 11; [o registro da decisão](docs/decisions/0001-csharp-or-rust.pt-BR.md) explica por que ele não foi reescrito em Rust.

### Como atualizar a partir da 1.1.0

- Instale o novo MSI por cima do antigo, atualize o aplicativo no Intune ou deixe a **Agent self-update** fazer isso: dispositivos com essa política ativada e sem versão fixada se atualizam sozinhos. O agendamento, o estado e as políticas são mantidos, e nenhuma execução começa por causa da atualização.
- Os modelos da 1.1 continuam funcionando. Os novos só são necessários para alterar as configurações novas; até lá, o agente usa os padrões delas. O Intune não aceita um ADMX alterado por cima de um já importado: siga [Atualizar os modelos](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Implantar-com-Intune#atualizar-os-modelos).
- Duas coisas mudam mesmo sem alterar nenhuma política. Uma execução na tomada agora mantém o dispositivo acordado. E uma origem de atualização que não seja um repositório do GitHub, um endereço HTTPS ou uma pasta falha com o evento 1033, em vez de ser trocada pelo repositório oficial.

### Adicionado

- Política **Wait until nobody is using the device**: uma execução que chegou na hora espera enquanto alguém está com a sessão aberta e desbloqueada e começa quando o dispositivo fica 5 minutos sem uso, ou depois da espera máxima que você definir.
- Política **Clean up when disk space is low**: uma limpeza fora do agendamento quando o espaço livre da unidade do sistema fica abaixo de um limite. Ela nunca altera o resultado da última manutenção, lido pelos scripts do Intune.
- **Power and network conditions**: *Keep the device awake during maintenance (on AC power)*, ligada por padrão.
- **System repair**: *Check the file system first*, que executa o `chkdsk /scan` antes do DISM. Desligada por padrão.
- **Disk cleanup**: *Never clean these folders or files*, uma lista de caminhos que a limpeza não toca, com curingas e as pastas de cada usuário.
- `WinAutoRepair.exe history`: as últimas 10 execuções com os resultados, também em JSON e no `WinAutoRepair-Summary.json` (`schemaVersion` 1.1).
- Avisos, no log e em `WinAutoRepair.exe policy`, sobre configurações que não fazem o que parecem: um token de execução vazio, um caminho relativo, um hash ou thumbprint com tamanho errado, uma origem de atualização com erro de digitação.
- O `status` mostra o espaço livre, a política de pouco espaço em disco e a última limpeza.
- A linha `Policy applied` do log também cita as duas políticas novas e o run token; assim, você vê na hora o que uma mudança ligou.
- O que fazer em mais 12 erros do DISM, no log e no evento 1002.
- Evento 1024 e uma linha no log quando um erro inesperado encerra o serviço, com o erro e o ponto do código. O Windows inicia o serviço de novo depois de um minuto.
- O cache web do novo Outlook faz parte dos caches de navegadores.

### Corrigido

- Uma execução que esperava pela bateria mantinha um núcleo do processador totalmente ocupado até o carregador ser conectado. O serviço agora descansa entre duas verificações.
- Os resultados do SFC eram lidos pelo texto em inglês ou português. Em outros idiomas, um sistema reparado ou danificado podia aparecer como íntegro. O agente agora usa as mensagens dos arquivos de idioma do próprio dispositivo, e um resultado que ele não reconhece vira um aviso.
- Arquivos com caminho de mais de 260 caracteres nunca eram limpos.
- Pastas que continham uma junção ou um link simbólico antigo ficavam para sempre. O próprio link antigo agora é removido; o destino dele continua intocado.
- Uma pasta vazia recém-criada, que podia ser de um instalador em andamento, era removida. As pastas agora precisam ser mais antigas que a idade mínima dos arquivos, como os arquivos.
- Um dispositivo que teve o relógio adiantado uma vez parava o agendamento até aquela data. Agora ele continua pelo relógio corrigido.
- Uma viagem para outro fuso podia repetir uma execução, uma troca de fuso só era percebida depois de reiniciar o serviço, e uma execução em um horário que o horário de verão pula era registrada como perdida.
- Um ciclo interrompido por uma reinicialização esquecia o que as etapas concluídas tinham encontrado: a segunda passagem do SFC era pulada e o resumo perdia os resultados delas.
- Uma correção do relógio podia parecer uma reinicialização ou esconder uma. A reinicialização agora é reconhecida por uma chave do Registro que o Windows descarta a cada início.
- Uma política que a Política de Grupo ou o Intune estava regravando podia ser lida pela metade e cancelar uma execução que já devia começar. O agente agora espera a política ficar 10 segundos sem mudar.
- Os limites de tempo contavam o período em que o dispositivo estava suspenso; por isso, o DISM ou o SFC podiam ser encerrados logo depois de o dispositivo acordar.
- Uma origem de reparo terminada em barra invertida quebrava a linha de comando do DISM.
- Linhas do log podiam se perder quando o serviço e um comando no console gravavam ao mesmo tempo, e o `WinAutoRepair-Summary.json` sumia por um instante enquanto era substituído.
- O `update --now` esperava atrás de uma manutenção que também estava esperando. O `update --check` cancelava as novas tentativas do serviço e podia excluir o pacote que ele estava instalando.
- O `status` continuava mostrando um motivo de espera antigo, mostrava uma execução cancelada com o motivo da anterior e dizia *Off* para a proteção de desinstalação quando não tinha permissão para lê-la.
- Com o catch-up desligado, uma execução agendada ou verificação de atualização que chegava na hora enquanto o agente estava ocupado com outra execução era descartada como perdida.
- Um token de execução que ignora as condições esperava atrás de uma execução interrompida que também estava esperando a bateria.
- O `run` às vezes era recusado porque o serviço estava olhando o bloqueio naquele momento.
- Um erro enquanto o agente consultava o estado da energia durante uma execução podia encerrar o serviço. Um erro dentro do loop do serviço agora é registrado com o ponto do código.

### Segurança

- Um **Signer certificate thumbprint** que não pode ser um thumbprint agora bloqueia toda atualização até ser corrigido. Até a 1.1.0 ele era ignorado, e o pacote era aceito só pelo hash.
- Uma origem de atualização com erro de digitação é recusada. Nenhum pacote vem de um lugar que você não escolheu.
- **Run token** e **Password** são campos obrigatórios nos editores de política; assim, uma senha vazia não pode ser salva por engano.
- Os arquivos da versão têm um [atestado de procedência da compilação](https://docs.github.com/actions/security-for-github-actions/using-artifact-attestations) que os liga ao commit e ao workflow que os gerou.

### Compilação e testes

- O .NET 10 (LTS) substitui o .NET 8, que saiu de suporte em novembro de 2026. Os testes de unidade rodam no .NET Framework 4.8, o mesmo runtime do agente, e no .NET 10.
- 275 testes de unidade (63 na 1.1.0). Os testes de ponta a ponta também atualizam um dispositivo a partir da 1.1.0 publicada.
- Os testes de ponta a ponta conferem que o serviço roda como um processo x64 de 64 bits. Eles também rodam no Windows 11 em Arm, onde o Windows emula x64.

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

[1.2.0]: https://github.com/sesantanajr/Intune-WinAutoRepair/releases/tag/v1.2.0
[1.1.0]: https://github.com/sesantanajr/Intune-WinAutoRepair/releases/tag/v1.1.0
