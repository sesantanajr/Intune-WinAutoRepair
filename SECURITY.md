# Security Policy

**English** · [Português](#português)

## Supported versions

| Version | Supported |
|---|---|
| 2.1.x | ✅ Security fixes |
| 2.0.x | ⚠️ Upgrade to 2.1 (fixes are not backported) |
| < 2.0 (PowerShell edition) | ❌ |

## Reporting a vulnerability

Please **do not open a public issue** for security problems. Use GitHub's private reporting: **[Security › Report a vulnerability](https://github.com/sesantanajr/Intune-WinAutoRepair/security/advisories/new)**.

Include the affected version, the policy configuration involved (export of `HKLM\SOFTWARE\Policies\WinAutoRepair` without secrets), reproduction steps and the impact you observed. You should receive an acknowledgement within 7 days. Fixes are released as a new version and described in the [CHANGELOG](CHANGELOG.md) and a GitHub Security Advisory.

## Security model

WinAutoRepair runs as **`NT AUTHORITY\SYSTEM`**. Everything that can change what it executes is protected accordingly:

| Surface | Protection |
|---|---|
| Configuration | Read only from `HKLM\SOFTWARE\Policies\WinAutoRepair` (writable by administrators, Intune and Group Policy). Values are range-checked against a single schema. |
| Commands | Only fixed binaries from `%SystemRoot%\System32` (`dism.exe`, `sfc.exe`, `cleanmgr.exe`, `msiexec.exe`). No PowerShell, no shell interpolation of policy strings. |
| CLI | `trigger`, `run` and `update` require an elevated administrator; `trigger`/`update --now` only signal the service through the SCM. |
| Install folder | `C:\Program Files\WinAutoRepair` (inherits Program Files ACLs). |
| Self-update downloads | `%ProgramData%\WinAutoRepair\Updates`, ACL reset to SYSTEM + Administrators only, owner Administrators, inheritance disabled. |
| Self-update transport | HTTPS only (redirects that leave HTTPS are rejected) or SMB/local paths. 100 MB size limit. |
| Self-update integrity | A package is installed only with integrity evidence: SHA-256 (policy, JSON manifest, `SHA256SUMS.txt`, `.sha256`) and/or a valid Authenticode signature. Optional *Require signature* and signer-thumbprint pinning. The MSI `UpgradeCode` must be this product's and `ProductVersion` must match the announced, newer version. Rejections raise event **1034**. |
| Downgrades | Blocked by the MSI `MajorUpgrade` rule and by the version check. |

## Hardening checklist for self-update

1. Prefer a source **you control** (internal HTTPS server, Azure Blob Storage, file share) in production, and promote versions ring by ring with **Pin to version**.
2. Sign `WinAutoRepair.msi` with your organization's code-signing certificate and enable **Require signature** + **Signer thumbprint**; or set **Expected SHA-256** for each pinned version.
3. File shares: write access only for administrators, read access for `Domain Computers`.
4. Do not put credentials in the source or proxy URL — they are stored in the registry in clear text and shown by `policy`/`status`. Use machine authentication (computer account on SMB, network-level access controls for HTTPS).
5. Monitor events **1033/1034** (Intune Remediations, Log Analytics or your SIEM).

---

## Português

### Versões suportadas

A linha **2.1.x** recebe correções de segurança. Usuários da 2.0.x devem atualizar para a 2.1; versões anteriores à 2.0 (edição em PowerShell) não são suportadas.

### Como relatar uma vulnerabilidade

**Não abra uma issue pública.** Use o relato privado do GitHub: **[Security › Report a vulnerability](https://github.com/sesantanajr/Intune-WinAutoRepair/security/advisories/new)**. Informe a versão, a configuração de política envolvida (sem segredos), os passos para reproduzir e o impacto observado. A confirmação de recebimento ocorre em até 7 dias; a correção sai em nova versão, descrita no [CHANGELOG](CHANGELOG.md) e em um *Security Advisory*.

### Modelo de segurança

O WinAutoRepair roda como **`NT AUTHORITY\SYSTEM`**. A configuração vem apenas de `HKLM\SOFTWARE\Policies\WinAutoRepair` (gravável só por administradores, Intune e GPO), os comandos executados são binários fixos do `System32` e a CLI exige administrador elevado para `trigger`, `run` e `update`.

Na **autoatualização**, o pacote é baixado só por HTTPS (ou SMB/caminho local) para `%ProgramData%\WinAutoRepair\Updates` (ACL restrita a SYSTEM e Administradores) e **só é instalado com evidência de integridade**: SHA-256 (política, manifesto JSON, `SHA256SUMS.txt`, `.sha256`) e/ou assinatura Authenticode válida, com opção de exigir assinatura e fixar a impressão digital do certificado. O `UpgradeCode` do MSI precisa ser o deste produto e a `ProductVersion`, a versão anunciada e mais nova. Pacotes rejeitados geram o evento **1034**; rebaixamentos de versão são bloqueados.

### Recomendações

1. Em produção, prefira uma origem **sob seu controle** (HTTPS interno, Azure Blob Storage, compartilhamento) e promova versões por anel com **Fixar versão**.
2. Assine o MSI com o certificado da sua organização e habilite **Exigir assinatura Authenticode válida** + **Thumbprint do certificado do assinante**, ou informe o **SHA-256 esperado** de cada versão fixada.
3. Compartilhamentos: escrita só para administradores, leitura para `Domain Computers` (Computadores do domínio).
4. Não coloque credenciais na URL de origem ou do proxy: elas ficam em texto claro no registro e aparecem em `policy`/`status`.
5. Monitore os eventos **1033/1034**.
