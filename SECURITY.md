# Security Policy

**English** · [Português](#português)

## Supported versions

| Version | Supported |
|---|---|
| 3.0.x | Supported: security fixes (Windows 11, version 24H2 or later) |
| 2.x (2.1.x, 2.0.x) | Not supported. Upgrade to 3.0; 2.x policy values are not read by 3.0 and must be configured again (see the [changelog](CHANGELOG.md#300---2026-12-12)). |
| < 2.0 (PowerShell edition) | Not supported |

## Reporting a vulnerability

Please **do not open a public issue** for security problems. Use GitHub's private reporting: **[Security › Report a vulnerability](https://github.com/sesantanajr/Intune-WinAutoRepair/security/advisories/new)**.

Include the affected version, the policy configuration involved (an export of `HKLM\SOFTWARE\Policies\WinAutoRepair` **without the uninstall password**), reproduction steps and the impact you observed. You should receive an acknowledgement within 7 days. Fixes are released as a new version and described in the [CHANGELOG](CHANGELOG.md) and a GitHub Security Advisory.

## Security model

WinAutoRepair runs as **`NT AUTHORITY\SYSTEM`**. Everything that can change what it executes is protected accordingly:

| Surface | Protection |
|---|---|
| Configuration | Read only from `HKLM\SOFTWARE\Policies\WinAutoRepair`, which only administrators and the management channel (Intune Policy CSP, Group Policy) can write. Values are range-checked against a single schema; out-of-range numbers are clamped and malformed values fall back to the defaults. |
| Commands | Fixed binaries from `%SystemRoot%\System32`: `dism.exe`, `sfc.exe`, `cleanmgr.exe`, `msiexec.exe` (self-update) and `taskkill.exe` (fallback to end a process tree). Started with `UseShellExecute=false`, so policy strings (repair source, update source) are arguments, never shell input. No PowerShell runs in the agent. |
| Child processes | Run hidden, at below-normal priority, inside a Job Object: the whole tree is killed on timeout, service stop or if the agent dies. |
| Disk cleanup | Only fixed, well-known cache, temp, dump and Recycle Bin locations. Never follows symbolic links or junctions, skips files in use and files newer than the minimum age, and never touches cookies, passwords, bookmarks, history or extensions. `cleanmgr` runs only inside the SYSTEM service; from a console it is skipped. |
| CLI | `trigger`, `run`, `update` and `uninstall-check` require an elevated administrator or SYSTEM (exit code 5 otherwise); `trigger` and `update --now` only signal the service through the Service Control Manager, with no network port. `policy` and `status` never print the uninstall password. |
| Install folder | `C:\Program Files\WinAutoRepair` (inherits the Program Files ACLs). |
| Agent state | `HKLM\SOFTWARE\WinAutoRepair`, written by the service. |
| Self-update | See [Self-update integrity](#self-update-integrity). |
| Uninstall protection | See [Uninstall protection](#uninstall-protection). |

## Uninstall protection

**What it is.** Policy *Uninstall protection* (registry `UninstallProtection`) makes removal of the agent require a password. It is **tamper resistance against users and accidental removal. It is not a security boundary against local administrators.**

**How it works.**

1. The policy holds the password, or its hash written as `sha256:<64 hex characters>`. Only an *Enabled* policy with a non-empty password is active.
2. When the MSI is removed (`REMOVE=ALL`, and not as part of an upgrade) a **deferred custom action running as SYSTEM** executes `WinAutoRepair.exe uninstall-check "[UNINSTALL_PASSWORD]"` right after `InstallInitialize`, before anything is removed. The comparison is constant time; for a hash the supplied password is hashed with SHA-256 first.
3. A missing or wrong password makes the action exit with 1, Windows Installer rolls back and returns **1603**, and event **1022** is written. A correct password writes event **1023**.
4. `UNINSTALL_PASSWORD` is a hidden, secure MSI property and the custom action target is hidden, so the password is not written to the MSI log. The agent never logs it.
5. **Upgrades and self-updates are never blocked** (`UPGRADINGPRODUCTCODE`).
6. **Hardened registry key.** While the policy is enabled, the service restricts `HKLM\SOFTWARE\Policies\WinAutoRepair\UninstallProtection` to **SYSTEM (full control) and Administrators (read only)**, with inheritance removed. Users cannot read the value and administrators cannot change it without first taking ownership. Intune and Group Policy run as SYSTEM and keep working.
7. **`uninstall-check` refuses to run unelevated.** Because the key is unreadable for anyone but SYSTEM and Administrators, an unelevated run would see "not configured" and answer "allowed". It prints an error and exits with **5** instead, so it cannot be used to probe or to obtain a false "allowed". Exit codes: 0 allowed, 1 blocked, 5 not elevated.

**Intune Win32 app.** Use `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1 -Password "..."`. The script finds the product by its fixed `UpgradeCode` (the product code changes with every version) and passes the password as `UNINSTALL_PASSWORD`. The password must not contain double quotes (the script exits with 87 if it does). A mass uninstall without a password is possible by setting the policy to *Disabled* for the group, waiting for it to apply, and uninstalling.

**What it defends against**

- A user (with or without local administrator rights) removing the agent through Settings › Apps, Programs and Features or `msiexec /x` without knowing the password.
- Accidental removal by a deployment tool that is not aware of the password (the Intune uninstall without `-Password` fails with 1603 and the agent stays).

**What it does not defend against, and caveats**

- **Local administrators** can still defeat it: stop and delete the service, change files or registry values after taking ownership of the key, use offline tools, or edit the policy locally until the next policy refresh restores it. Anyone who can edit the Intune profile or the GPO can read or replace the password.
- **Prefer the `sha256:` form.** A plain-text value is readable by local administrators and by anyone with read access to the Intune profile. A hash is not reversible, but it is a plain, unsalted SHA-256: use a long random password, because an administrator who reads the hash can try guesses offline.
- **The uninstall command line carries the plain password.** It is part of the Win32 app definition in Intune and can appear in the Intune Management Extension logs and in process-creation auditing with command lines (event 4688). Restrict who can read the app, treat the password as a secret and rotate it after a mass uninstall.
- **Fail-open by design.** *Not configured*, *Disabled*, an empty password, or a device that has not received the policy yet can be uninstalled normally.
- **Short exposure window.** The key is hardened by the service within seconds of the policy arriving (at most one 30-second heartbeat). Until then it has the ACL inherited from `HKLM\SOFTWARE\Policies`, and it is not hardened while the service is stopped.
- There is no lockout or rate limiting; wrong attempts are only recorded as event 1022.
- It protects the MSI removal path only. It does not stop `sc stop`, `sc delete`, file deletion or disabling the service by an administrator.

## Self-update integrity

The update source is a **code-execution boundary**: the service runs as SYSTEM and installs what it downloads. Controls:

| Control | Detail |
|---|---|
| Transport | HTTPS only (a redirect that leaves HTTPS is rejected), or a UNC path or local folder. 100 MB size limit. The machine proxy is used. |
| Download folder | `%ProgramData%\WinAutoRepair\Updates`: ACL reset to SYSTEM and Administrators only, owner Administrators, inheritance disabled, so a user cannot swap the MSI between validation and installation. |
| Integrity evidence | A package is installed only with evidence: **SHA-256** (from `SHA256SUMS.txt`, a `.sha256` file or the `sha256` field of the JSON manifest) and/or a valid **Authenticode** signature. No evidence means rejected. |
| Signer pinning | With a **Signer certificate thumbprint** set, a valid Authenticode signature is mandatory and its certificate must match the thumbprint. |
| Package identity | The MSI `ProductName` and `UpgradeCode` must be this product's, and the `ProductVersion` must equal the version announced by the feed. |
| Version rules | Only a version **newer** than the installed one, or exactly the **pinned** version, is installed. **Downgrades are never installed** (version check plus the MSI `MajorUpgrade` rule). |
| Conditions | A scheduled update waits while a maintenance cycle runs, honors *Power and network conditions* and always defers on metered networks. `update --now` (an administrator request) skips the power and metered-network conditions but still waits for a running cycle. |
| Failure handling | Rejections (hash, signature, identity) raise event **1034** and are not retried until the next window. Transient errors retry every 60 minutes, up to 3 attempts, then event **1033**. A version that fails twice is skipped until a newer one exists. An install without confirmation after 45 minutes is declared failed. |

Limits to keep in mind:

- A SHA-256 that comes from the **same source** as the MSI detects corruption and mismatches, but **not a compromised source** that publishes a malicious MSI together with its hash. For that, sign the MSI with your own code-signing certificate and set the signer thumbprint.
- The **official releases are not Authenticode-signed** (the release workflow has no signing step). With the default source the evidence is the SHA-256 published in the same GitHub release, protected by HTTPS and by who can publish to the repository. A signer thumbprint can only be pinned to a package you sign yourself.
- Authenticode is checked with `WinVerifyTrust` **without revocation checks** (so it also works offline); the certificate chain must still be trusted.
- The default source is the official GitHub repository. In regulated environments use a source you control.
- The source is stored in clear text in the registry and is shown by `policy` and `status`: do not put credentials in it.

## Hardening checklist

1. Prefer a self-update source **you control** (internal HTTPS server, Azure Blob Storage, file share) in production, and promote versions ring by ring with **Pin to version**.
2. Sign `WinAutoRepair.msi` with your organization's code-signing certificate and set **Signer certificate thumbprint**.
3. File shares: write access only for administrators, read access for `Domain Computers`.
4. Use **Uninstall protection** with a `sha256:` value and a long random password; limit who can read the Win32 app and the profile in Intune; rotate the password after a mass uninstall.
5. Monitor events **1022** (uninstall blocked), **1033** and **1034** (Intune Remediations, Log Analytics or your SIEM).

---

## Português

### Versões suportadas

A linha **3.0.x** (Windows 11 24H2 ou posterior) recebe correções de segurança. A série **2.x** não é mais suportada: atualize para a 3.0 (os valores de política da 2.x não são lidos pela 3.0 e precisam ser configurados de novo) e as versões anteriores à 2.0 (edição em PowerShell) também não são suportadas.

### Como relatar uma vulnerabilidade

**Não abra uma issue pública.** Use o relato privado do GitHub: **[Security › Report a vulnerability](https://github.com/sesantanajr/Intune-WinAutoRepair/security/advisories/new)**. Informe a versão, a configuração de política envolvida (**sem a senha de desinstalação**), os passos para reproduzir e o impacto observado. A confirmação de recebimento ocorre em até 7 dias; a correção sai em nova versão, descrita no [CHANGELOG](CHANGELOG.md) e em um *Security Advisory*.

### Modelo de segurança

O WinAutoRepair roda como **`NT AUTHORITY\SYSTEM`**. A configuração vem apenas de `HKLM\SOFTWARE\Policies\WinAutoRepair` (gravável só por administradores e pelo canal de gerenciamento: Intune e GPO), com valores validados por faixa. Os comandos executados são binários fixos do `System32` (`dism.exe`, `sfc.exe`, `cleanmgr.exe`, `msiexec.exe` e, como alternativa para encerrar uma árvore de processos, `taskkill.exe`), iniciados sem shell, dentro de um Job Object que encerra toda a árvore em caso de limite de tempo, parada do serviço ou queda do agente. A limpeza só atua em locais conhecidos de cache, temporários, dumps e Lixeira, nunca segue links simbólicos ou junctions e não toca em cookies, senhas, favoritos, histórico e extensões; o `cleanmgr` só roda dentro do serviço SYSTEM (em um console ele é ignorado). A CLI exige administrador elevado para `trigger`, `run`, `update` e `uninstall-check` (código de saída 5 sem elevação) e não abre nenhuma porta de rede; `policy` e `status` nunca mostram a senha de desinstalação.

### Proteção contra desinstalação

**O que é.** A política *Uninstall protection* exige uma senha para remover o agente. É **resistência a adulteração por usuários e remoções acidentais; não é uma barreira de segurança contra administradores locais.**

**Como funciona.**

1. A política guarda a senha ou o hash no formato `sha256:<64 caracteres hexadecimais>`. Só uma política *Enabled* com senha não vazia fica ativa.
2. Ao remover o MSI (`REMOVE=ALL`, fora de uma atualização), uma **ação personalizada adiada, executada como SYSTEM**, roda `WinAutoRepair.exe uninstall-check "[UNINSTALL_PASSWORD]"` logo após `InstallInitialize`, antes de qualquer remoção. A comparação é em tempo constante; com hash, a senha informada passa antes por SHA-256.
3. Senha ausente ou errada faz a ação retornar 1, o Windows Installer reverte e retorna **1603**, e o evento **1022** é gravado. Senha correta grava o evento **1023**.
4. `UNINSTALL_PASSWORD` é uma propriedade oculta e segura do MSI e o destino da ação personalizada é oculto, então a senha não vai para o log do MSI. O agente nunca a registra.
5. **Atualizações e autoatualizações nunca são bloqueadas** (`UPGRADINGPRODUCTCODE`).
6. **Chave de registro protegida.** Com a política habilitada, o serviço restringe `HKLM\SOFTWARE\Policies\WinAutoRepair\UninstallProtection` a **SYSTEM (controle total) e Administrators (somente leitura)**, sem herança. Usuários não leem o valor e administradores não o alteram sem antes assumir a propriedade da chave. Intune e Group Policy rodam como SYSTEM e continuam funcionando.
7. **`uninstall-check` se recusa a rodar sem elevação.** Como a chave só é legível por SYSTEM e Administrators, uma execução sem elevação enxergaria "não configurado" e responderia "permitido". Em vez disso o comando mostra um erro e termina com **5**, então não serve para sondar nem para obter um "permitido" falso. Códigos de saída: 0 permitido, 1 bloqueado, 5 sem elevação.

**App Win32 do Intune.** Use `powershell.exe -NoProfile -ExecutionPolicy Bypass -File .\Uninstall-WinAutoRepair.ps1 -Password "..."`. O script localiza o produto pelo `UpgradeCode` fixo (o código do produto muda a cada versão) e repassa a senha como `UNINSTALL_PASSWORD`. A senha não pode conter aspas duplas (o script termina com código 87 se contiver). É possível desinstalar em massa sem senha colocando a política em *Disabled* para o grupo, aguardando a aplicação e desinstalando.

**Contra o que protege**

- Um usuário (com ou sem direitos de administrador local) removendo o agente por Configurações › Aplicativos, Programas e Recursos ou `msiexec /x` sem saber a senha.
- Remoção acidental por uma ferramenta de implantação que desconhece a senha (a desinstalação do Intune sem `-Password` falha com 1603 e o agente permanece).

**Contra o que não protege, e ressalvas**

- **Administradores locais** ainda conseguem burlar: parar e excluir o serviço, alterar arquivos ou valores de registro depois de assumir a propriedade da chave, usar ferramentas offline ou editar a política localmente até a próxima atualização de política restaurá-la. Quem pode editar o perfil do Intune ou a GPO consegue ler ou trocar a senha.
- **Prefira a forma `sha256:`.** Um valor em texto simples é legível por administradores locais e por quem tem leitura no perfil do Intune. O hash não é reversível, mas é um SHA-256 simples, sem sal: use uma senha longa e aleatória, porque um administrador que leia o hash pode testar palpites offline.
- **A linha de comando de desinstalação carrega a senha em texto simples.** Ela faz parte da definição do app Win32 no Intune e pode aparecer nos logs do Intune Management Extension e na auditoria de criação de processos com linha de comando (evento 4688). Restrinja quem lê o app, trate a senha como segredo e troque-a depois de uma desinstalação em massa.
- **Falha aberta por projeto.** *Not configured*, *Disabled*, senha vazia ou um dispositivo que ainda não recebeu a política podem ser desinstalados normalmente.
- **Janela curta de exposição.** O serviço protege a chave em segundos após a chegada da política (no máximo um ciclo de 30 segundos). Até lá ela tem a ACL herdada de `HKLM\SOFTWARE\Policies`, e não é protegida enquanto o serviço estiver parado.
- Não há bloqueio por tentativas nem limite de taxa; tentativas erradas só geram o evento 1022.
- Protege apenas o caminho de remoção do MSI. Não impede `sc stop`, `sc delete`, exclusão de arquivos ou a desativação do serviço por um administrador.

### Integridade da autoatualização

A origem da atualização é uma **fronteira de execução de código**: o serviço roda como SYSTEM e instala o que baixa. Controles:

- **Transporte:** somente HTTPS (redirecionamento que sai do HTTPS é rejeitado), caminho UNC ou pasta local, limite de 100 MB, proxy da máquina.
- **Pasta de download:** `%ProgramData%\WinAutoRepair\Updates`, ACL restrita a SYSTEM e Administradores, dono Administradores, sem herança.
- **Evidência de integridade obrigatória:** **SHA-256** (`SHA256SUMS.txt`, arquivo `.sha256` ou campo `sha256` do manifesto JSON) e/ou assinatura **Authenticode** válida. Sem evidência, o pacote é rejeitado.
- **Fixação do assinante:** com **Signer certificate thumbprint** definido, a assinatura Authenticode é obrigatória e o certificado precisa coincidir com a impressão digital.
- **Identidade e versão:** o `ProductName` e o `UpgradeCode` do MSI precisam ser os deste produto, a `ProductVersion` precisa ser a anunciada pela origem e só se instala versão **mais nova** ou exatamente a **fixada**. **Rebaixamento nunca é instalado.**
- **Condições:** uma atualização agendada espera enquanto a manutenção roda, respeita *Power and network conditions* e sempre adia em rede limitada. `update --now` (pedido de um administrador) ignora as condições de energia e de rede limitada, mas ainda espera um ciclo em andamento.
- **Falhas:** rejeições geram o evento **1034** e não repetem até a próxima janela; erros transitórios repetem a cada 60 minutos, até 3 tentativas, e então geram o evento **1033**; uma versão que falha duas vezes é ignorada até sair uma mais nova; uma instalação sem confirmação em 45 minutos é dada como falha.

Limites: um SHA-256 vindo da **mesma origem** do MSI detecta corrupção e divergência, mas **não uma origem comprometida** que publique um MSI malicioso junto com o hash; para isso, assine o MSI com o seu certificado e defina a impressão digital do assinante. A assinatura é verificada com `WinVerifyTrust` **sem consulta de revogação** (funciona offline); a cadeia ainda precisa ser confiável. As **versões oficiais não têm assinatura Authenticode** (o workflow de release não tem etapa de assinatura): com a origem padrão a evidência é o SHA-256 publicado na mesma versão do GitHub, protegido pelo HTTPS e por quem pode publicar no repositório; a impressão digital do assinante só pode ser fixada em um pacote que você mesmo assina. A origem padrão é o repositório oficial no GitHub; em ambientes regulados use uma origem sob seu controle. A origem fica em texto claro no registro e aparece em `policy`/`status`: não coloque credenciais nela.

### Recomendações

1. Em produção, prefira uma origem **sob seu controle** (HTTPS interno, Azure Blob Storage, compartilhamento) e promova versões por anel com **Pin to version**.
2. Assine o MSI com o certificado de assinatura de código da sua organização e defina **Signer certificate thumbprint**.
3. Compartilhamentos: escrita só para administradores, leitura para `Domain Computers` (Computadores do domínio).
4. Use **Uninstall protection** com valor `sha256:` e uma senha longa e aleatória; limite quem lê o app Win32 e o perfil no Intune; troque a senha depois de uma desinstalação em massa.
5. Monitore os eventos **1022** (desinstalação bloqueada), **1033** e **1034**.
