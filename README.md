![Intune-WinAutoRepair](docs/assets/cover.svg)

# Intune-WinAutoRepair

**Manutenção preventiva e corretiva do Windows por Microsoft Intune e GPO.** Projeto Jornada 365.

[![Validate maintenance package](https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/validate.yml/badge.svg)](https://github.com/sesantanajr/Intune-WinAutoRepair/actions/workflows/validate.yml)

> 1.0.0-preview.1 — candidato a piloto; não implantar em produção sem validação em Windows 10 e 11. Os testes de CI não executam reparos reais.

## O que a solução faz

- Configuração por ADMX/ADML (Machine/HKLM), sem sessão de usuário, sem serviço externo.
- DISM RestoreHealth antes do SFC /scannow quando ambos estão habilitados.
- Cleanmgr /sagerun:4871 com categorias explícitas, sem chamar /sageset interativo.
- Task Scheduler SYSTEM, verificação a cada 5 minutos e disparo 2 minutos após boot.
- Checkpoint persistente por etapa, recuperação de execução perdida ou interrompida, retry após 60 minutos de erro, exclusão mútua.
- Logs por etapa, exit codes, saída nativa, rotação do log principal e retenção de 30 dias dos arquivos do projeto.
- Nenhuma reinicialização forçada; aguarda reboot normal quando DISM retorna 3010.

### Arquitetura

```mermaid
flowchart TD
  A[Intune Win32 / GPO] --> B[Install.ps1]
  C[ADMX + ADML] --> D[HKLM Policies]
  B --> E[Task Scheduler / SYSTEM]
  D --> E
  E --> F{Slot pendente?}
  F -->|Nao| G[Encerrar]
  F -->|Sim| H[DISM se habilitado]
  H --> I[SFC se habilitado]
  I --> J[Cleanmgr se habilitado]
  J --> K[Checkpoint e logs]
  H -->|Reboot necessario| L[Aguardar boot]
  L --> E
```

## Requisitos

Windows 10/11 64-bit, Windows PowerShell 5.1, Task Scheduler, permissões SYSTEM e ferramentas nativas. Valide arquitetura ARM64 em piloto separado; Windows 10 deve estar em edição/canal ainda suportado ou coberto por ESU quando aplicável. Sem módulos externos. O ADMX por si só não instala nem executa o agente. A importação personalizada no Intune permanece em preview conforme Microsoft Learn.

## 1. Implantar o agente como Win32

Crie uma pasta de origem contendo somente Install.ps1, Uninstall.ps1 e src/ (Detect.ps1 fica fora, para upload da regra). Use a ferramenta oficial [Microsoft Win32 Content Prep Tool](https://github.com/microsoft/Microsoft-Win32-Content-Prep-Tool):

```powershell
IntuneWinAppUtil.exe -c C:\WinAutoRepair\Package -s Install.ps1 -o C:\WinAutoRepair\Output -q
```

No Intune: Apps > Windows > Add > Windows app (Win32). Selecione o .intunewin.

| Campo | Valor |
|---|---|
| Install command | `powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File .\Install.ps1` |
| Uninstall command | `powershell.exe -NoProfile -NonInteractive -ExecutionPolicy Bypass -File .\Uninstall.ps1` |
| Install behavior | System |
| Device restart behavior | No specific action |
| Architecture | 64-bit, inicialmente x64 |
| Detection rules | Use a custom detection script: Detect.ps1 |
| Run script as 32-bit process | No |
| Assignment | Required para grupo de dispositivos piloto |

O instalador relança PowerShell nativo se iniciado em processo 32-bit num Windows 64-bit. Os scripts precisam ser empacotados de fonte confiável; Bypass é por processo, não altera política global e não contorna WDAC/AppLocker. Configure assinatura/controle de aplicações conforme a organização.

## 2. Importar ADMX e ADML

Intune admin center > Devices > Manage devices > Configuration > Import ADMX > Import.

![Captura oficial de importação ADMX — Microsoft Learn](https://learn.microsoft.com/en-us/intune/device-configuration/settings-catalog/media/import-custom-admx-templates/import-admx.png)

Selecione os arquivos:

- [WinAutoRepair.admx](admx/WinAutoRepair.admx)
- [WinAutoRepair.adml](admx/en-US/WinAutoRepair.adml)

Idioma en-US; sem dependência de Windows.admx. Aguarde Available.

![Captura oficial de status de importação — Microsoft Learn](https://learn.microsoft.com/en-us/intune/device-configuration/settings-catalog/media/import-custom-admx-templates/imported-templates-refresh-delete.png)

## 3. Criar perfil de configuração

Devices > Configuration > Create > New policy > Windows 10 and later > Templates > Imported Administrative templates (Preview).

![Captura oficial de criação de perfil — Microsoft Learn](https://learn.microsoft.com/en-us/intune/device-configuration/settings-catalog/media/import-custom-admx-templates/select-imported-administrative-templates.png)

Abra a categoria Jornada 365 - WinAutoRepair. Exemplo ilustrativo (não é print de tenant real):

![Exemplo de configuração](docs/assets/policy-example.svg)

| Política | Sugestão para piloto |
|---|---|
| Enable WinAutoRepair | Enabled |
| Weekly maintenance schedule | Sunday / 03:00 (hora local) |
| Run DISM RestoreHealth | Enabled |
| Run SFC scannow | Enabled |
| Run selective Disk Cleanup | Disabled até validar reparo |
| Cleanup - Thumbnails / Delivery Optimization / DirectX shader cache | Opt-in após validação |
| Outras categorias de limpeza | Disabled ou Not configured |

Dias são nomes em inglês separados por vírgula (Sunday,Monday,Tuesday,Wednesday,Thursday,Friday,Saturday). Hora HH:mm de 24h. Exemplo Sunday,Wednesday e 03:00. Atribua a grupos de **dispositivos**; habilite o agente e a política primeiro em laboratório.

### Categorias de limpeza

| Categoria | Consideração |
|---|---|
| Temporary files | Regras nativas de temporários |
| Thumbnails | Cache reconstruível |
| Delivery Optimization files | Cache de distribuição |
| DirectX shader cache | Cache reconstruível |
| Windows error reports | Perda de evidência diagnóstica |
| System memory dumps | Perda de evidência de crash |
| System minidumps | Perda de evidência de crash |
| Windows Update cleanup | Pode reduzir opções de reversão |
| Downloaded Program Files | Cache ActiveX/Java legado, não Downloads |

Todas desligadas por padrão; habilitar Run selective Disk Cleanup exige pelo menos uma categoria selecionada. O perfil 4871 é reservado ao projeto. O motor escreve 0 ou 2 nos StateFlags4871 dos handlers instalados; não toca nos outros perfis. Handlers ausentes são registrados; se nenhum existe, a etapa falha. Cleanmgr pode enumerar todas as unidades, e SYSTEM não representa todos os perfis de usuário. Não seleciona Downloads pessoais, Lixeira, instalações anteriores nem perfis de usuário. Não usa /verylowdisk, não remove WinSxS manualmente nem /ResetBase.

## 4. Comportamento de recuperação

| Cenário | Resultado previsto |
|---|---|
| PC desligado no horário | Último slot devido fica elegível no boot ou próxima verificação |
| Reinício no DISM/SFC/Cleanmgr | Etapa não confirmada é repetida; etapas confirmadas são preservadas |
| DISM retorna 3010 | Aguarda reinício normal antes de avançar |
| Erro de ferramenta | Retry em 60 minutos; preserva checkpoints |
| Execuções simultâneas | IgnoreNew + mutex e verificação de processos |
| Política desabilitada | Não inicia novas etapas; não interrompe ferramenta em execução |
| Notebook na bateria | Permitido; não acorda PC nem força reinício |

Primeira ativação ou alteração efetiva da política torna elegível o último horário semanal, inclusive anterior à atribuição. Múltiplos slots perdidos são consolidados; não há replay de todos os dias. Hora local, resolução de até cinco minutos sob condições normais, mais atrasos do Windows. Uma execução pendente da mesma configuração tem prioridade até concluir; falhas persistentes continuam tentando a cada hora enquanto a política estiver ativa. O watchdog não mata processos de reparo ao atingir quatro horas: a recuperação depende de o processo nativo terminar. Fast Startup, suspensão, relógio alterado e servicing concorrente podem adiar execução.

## 5. Logs e validação

Pasta preferencial:
`C:\ProgramData\Microsoft\IntuneManagementExtension\Logs`

Fallback (IME inexistente, ACL não confiável ou reparse point):
`C:\Program Files\Jornada365-WinAutoRepair\Logs`

- WinAutoRepair-engine.log: eventos, categorias disponíveis, checkpoints, códigos de saída e erros.
- WinAutoRepair-*.stdout.log / *.stderr.log: saída dos utilitários.
- WinAutoRepair-*.dism.log: log próprio do DISM.
- CBS.log: evidência adicional do SFC em %windir%\Logs\CBS.
- state.json e state.json.bak: estado persistente em Program Files, restrito a SYSTEM/Administradores.

```powershell
Get-ScheduledTask -TaskName Jornada365-WinAutoRepair
Get-ScheduledTaskInfo -TaskName Jornada365-WinAutoRepair
Get-ItemProperty 'HKLM:\SOFTWARE\Policies\Jornada365\WinAutoRepair'
Get-Content "$env:ProgramFiles\Jornada365-WinAutoRepair\state.json"
Get-Content "$env:ProgramData\Microsoft\IntuneManagementExtension\Logs\WinAutoRepair-engine.log" -Tail 50
```

Resultado 0 significa que a ferramenta retornou 0; não certifica integridade nem comprova a limpeza de cada categoria. Valide o stdout, CBS e DISM logs. A detecção Win32 comprova presença do agente, versão, principal e gatilhos, não saúde do SO nem aplicação da política. Em caso de estado corrompido, preserve logs e backups, desabilite a política/tarefa, aguarde fim de qualquer operação e examine o estado antes de restaurar ou remover manualmente.

## 6. GPO on-premises

Copie o ADMX para PolicyDefinitions do Central Store e o ADML para en-US. Computer Configuration > Policies > Administrative Templates > Jornada 365 - WinAutoRepair. Distribua o agente por mecanismo corporativo de instalação SYSTEM separado. Evite atribuições conflitantes entre MDM e GPO.

## 7. Testes e rollback

```powershell
powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\tests\Test-Engine.ps1
```

CI em Windows Server 2022 com PowerShell 5.1: parser, agendamento, validação de política, seleção, persistência e referências XML, além de smoke test de instalação, detecção e remoção no contexto SYSTEM sem política ativa. A validação XML não substitui ingestão real do Intune. Nenhum comando de manutenção é chamado pelos testes.

Antes de produção, execute [o checklist de laboratório](docs/validation.md). Para rollback, desabilite o master switch, aguarde término da ferramenta em execução, retire a atribuição do perfil, desinstale o Win32. O desinstalador preserva logs/estado e não remove registro gerenciado por MDM/GPO. Reserve o perfil 4871 exclusivamente a este projeto e não o invoque manualmente.

## Referências Microsoft

- [Import custom ADMX/ADML](https://learn.microsoft.com/en-us/intune/device-configuration/settings-catalog/import-custom-admx-templates) (capturas acima)
- [Repair a Windows image](https://learn.microsoft.com/en-us/windows-hardware/manufacture/desktop/repair-a-windows-image)
- [DISM e SFC](https://learn.microsoft.com/en-us/troubleshoot/windows-server/installing-updates-features-roles/fix-windows-update-errors)
- [Cleanmgr](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/cleanmgr)
- [Disk Cleanup handlers e StateFlags](https://learn.microsoft.com/en-us/windows/win32/lwef/disk-cleanup)
- [Task Scheduler StartWhenAvailable](https://learn.microsoft.com/en-us/windows/win32/taskschd/tasksettings-startwhenavailable)
- [Win32 app management](https://learn.microsoft.com/en-us/intune/intune-service/apps/apps-win32-app-management)

**Jornada 365** — [jornada365.cloud](https://jornada365.cloud)
