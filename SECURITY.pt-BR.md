[English](SECURITY.md) · **Português (Brasil)**

# Política de segurança

## Versões com suporte

| Versão | Com suporte |
|---|---|
| 1.2.x | Sim |
| 1.1.x | Não, atualize para a 1.2 |

As correções de segurança são publicadas como uma nova versão 1.2.x.

## Relatar uma vulnerabilidade

Não abra uma issue pública para um problema de segurança. Relate-o de forma privada pelo GitHub: [Security > Report a vulnerability](https://github.com/sesantanajr/Intune-WinAutoRepair/security/advisories/new).

Inclua a versão do agente, o build do Windows, a configuração de política envolvida (uma exportação de `HKLM\SOFTWARE\Policies\WinAutoRepair` sem a senha de desinstalação), as etapas para reproduzir e o impacto que você observou. Você deve receber uma confirmação de recebimento em até 7 dias. As correções são publicadas em uma nova versão, descrita no [changelog](CHANGELOG.pt-BR.md) e em um security advisory do GitHub.

## Modelo de ameaças

O WinAutoRepair é um serviço do Windows que roda como LocalSystem em cada dispositivo gerenciado. Os pontos abaixo descrevem em que ele confia e onde termina a proteção. A página da wiki [Segurança](https://github.com/sesantanajr/Intune-WinAutoRepair/wiki/pt-BR-Seguranca) traz os detalhes.

**O que roda como SYSTEM**

- O serviço e as ferramentas que ele inicia pelo caminho completo em `%SystemRoot%\System32`: `dism.exe`, `sfc.exe`, `cleanmgr.exe`, `chkdsk.exe` (somente com **Check the file system first**), `msiexec.exe` (somente na autoatualização) e `taskkill.exe` (somente quando o Job Object não consegue encerrar uma ferramenta). Os argumentos são passados sem shell. O agente não executa PowerShell.
- As ações personalizadas do MSI `uninstall-check` e `cleanup-uninstall`, como ações adiadas, sem impersonação.
- O agente não abre nenhuma porta de rede e não envia telemetria.

**Em que ele confia**

- `HKLM\SOFTWARE\Policies\WinAutoRepair`, gravada pelo Intune ou pela Política de Grupo (GPO). Somente SYSTEM e administradores podem gravar nela. Mesmo assim, cada valor é conferido em um esquema: números são ajustados ao limite mais próximo e valores malformados voltam aos padrões. As duas configurações que decidem qual código é instalado são mais rígidas: uma origem de atualização ou um thumbprint de assinatura que não pode estar certo bloqueia todas as atualizações até ser corrigido.
- `HKLM\SOFTWARE\WinAutoRepair`, a chave de estado do próprio agente, que só SYSTEM e administradores podem gravar.
- A origem de autoatualização configurada pela política, mas somente para pacotes que passam por todas as verificações abaixo.
- Nada que venha de perfis de usuário. O limpador trata as pastas graváveis pelo usuário como hostis: nunca segue uma junção (junction) nem um link simbólico e abre, confere e exclui cada arquivo pelo mesmo handle, de modo que um link trocado nesse intervalo não consegue redirecionar a exclusão.

**Controles locais**

- O mutex de execução `Global\WinAutoRepair.Execution` tem uma DACL para SYSTEM e Administrators; um mutex com esse nome criado por outra conta é ignorado, então um usuário padrão não consegue bloquear a manutenção.
- A DACL do serviço nega o direito de controle definido pelo usuário a logons interativos e de serviço, então somente SYSTEM e administradores conseguem enviar os códigos de controle `trigger` e `update --now`. `run`, `trigger`, `update` e `uninstall-check` terminam com o código de saída 5 quando não estão elevados.
- `policy`, `status`, `history` e os logs nunca exibem a senha de desinstalação.
- Para saber se o dispositivo está em uso, o agente pergunta ao Windows quais sessões estão abertas e desbloqueadas. Ele não registra quem está conectado nem o que a pessoa faz.

**Autoatualização**

A origem da atualização é um caminho de execução de código: o serviço instala o que baixa. Um pacote só é instalado quando:

- veio por HTTPS, com redirecionamentos somente HTTPS, ou do compartilhamento ou da pasta configurados, e tem no máximo 100 MB;
- corresponde ao SHA-256 que a origem publica (manifesto, `SHA256SUMS.txt` ou um arquivo `.sha256`) ou, quando a origem não publica hash, tem uma assinatura Authenticode válida do certificado fixado por thumbprint na política. Um pacote sem nenhum dos dois é rejeitado. Quando há um thumbprint definido, a assinatura é verificada além do hash;
- o `UpgradeCode`, o `ProductName` e o `ProductVersion` dele identificam a versão anunciada do WinAutoRepair;
- é mais novo que a versão instalada ou igual à versão fixada. Downgrades são recusados.

O pacote é baixado para `C:\Program Files\WinAutoRepair\Updates`, pasta em que só SYSTEM e Administrators podem gravar; uma junção no lugar dela é recusada. O Authenticode é verificado com `WinVerifyTrust`, sem verificação de revogação.

Limites: um hash publicado pela mesma origem do MSI não protege contra uma origem comprometida que publica os dois. As versões oficiais não são assinadas com Authenticode; a integridade delas se apoia no SHA-256 da versão, no HTTPS e em quem pode publicar neste repositório. Desde a 1.2.0, cada arquivo da versão também tem um atestado de procedência do build (build provenance attestation), que o vincula ao commit e ao workflow que o geraram. O agente não confere esse atestado; você pode conferir com a CLI do GitHub: `gh attestation verify WinAutoRepair.msi --repo sesantanajr/Intune-WinAutoRepair`. Se isso não for suficiente para você, hospede sua própria origem, fixe uma versão por anel e assine seus próprios builds com um thumbprint fixado.

**A proteção de desinstalação não é um limite de segurança**

A política **Uninstall protection** impede que usuários e ferramentas que não conhecem a senha removam o agente pelo Windows Installer. Ela não impede um administrador local, que pode assumir a propriedade da chave de política, parar ou excluir o serviço ou remover os arquivos. Outros limites:

- A forma `sha256:` é um SHA-256 sem salt. Use uma senha longa e aleatória.
- A senha em texto simples aparece no comando de desinstalação do aplicativo Win32 do Intune e pode aparecer na auditoria de linha de comando (evento 4688) do dispositivo. Limite quem pode ler o aplicativo e troque a senha depois de uma remoção em massa.
- Com a GPO, o valor fica em `Registry.pol` no SYSVOL, que qualquer usuário autenticado do domínio pode ler.
- A proteção é fail-open: o agente pode ser removido normalmente em **Not configured**, em **Disabled**, com uma senha vazia ou em um dispositivo que ainda não recebeu a política.
- Até o serviço aplicar a política pela primeira vez (no máximo 30 segundos depois que ela chega), a chave de política mantém as permissões que herda de `HKLM\SOFTWARE\Policies`.

## Checklist de hardening

1. Nos anéis de produção, use **Pin to version (empty = latest):** e mova a fixação depois da validação, ou use uma origem de atualização sob seu controle.
2. Para builds próprios, assine o MSI e defina **Signer certificate thumbprint (optional):**.
3. Em compartilhamentos de arquivos usados como origem de atualização ou de reparo, conceda leitura aos dispositivos e gravação somente aos administradores.
4. Use **Uninstall protection** com um valor `sha256:` e limite quem pode ler o aplicativo Win32 e o perfil no Intune.
5. Monitore os eventos 1022 (desinstalação bloqueada), 1033 (falha na atualização) e 1034 (pacote de atualização rejeitado).
