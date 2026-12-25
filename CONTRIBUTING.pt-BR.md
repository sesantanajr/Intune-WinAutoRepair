[English](CONTRIBUTING.md) · **Português (Brasil)**

# Como contribuir

Obrigado por dedicar seu tempo a melhorar o WinAutoRepair.

## Relatar problemas

Abra uma [issue](https://github.com/sesantanajr/Intune-WinAutoRepair/issues/new/choose) com a versão do agente, o build do Windows, a forma como as políticas são entregues e o trecho relevante do `WinAutoRepair.log`. Antes, remova os nomes de dispositivos, usuários e tenants. Problemas de segurança seguem pela [política de segurança](SECURITY.pt-BR.md), não por issues.

## Alterar o código

O repositório compila no Windows com o SDK do .NET 10:

```powershell
dotnet test tests\WinAutoRepair.Core.Tests
.\tools\Build-Release.ps1 -OutputDirectory .\dist
```

O `Build-Release.ps1` gera o MSI, o pacote `.intunewin`, os arquivos ADMX/ADML, os arquivos ZIP, o manifesto de autoatualização e o `SHA256SUMS.txt`. No Windows, os testes de unidade rodam duas vezes, no .NET Framework 4.8 (o runtime do agente) e no .NET 10; no Linux e no macOS, rodam somente no .NET 10. Os testes de ponta a ponta em `tests/Integration.Windows.Tests.ps1` instalam o MSI e alteram a máquina, então rodam somente na CI, em um runner descartável hospedado pelo GitHub.

Algumas regras mantêm o agente previsível em dispositivos gerenciados:

- O agente nunca exibe janela, nunca solicita nada e nunca reinicia o dispositivo.
- Tudo o que ele faz é controlado pelas dez políticas ADMX. Uma nova configuração precisa de um elemento ADMX, de um rótulo e um texto de ajuda no ADML, de um padrão e uma faixa em `PolicyModel.cs`, de um teste de unidade, do `docs/POLICIES.md` regenerado (`python3 tools/New-PolicyReference.py`) e de uma atualização na página da wiki dessa política. A lista completa está em [docs/ARCHITECTURE.pt-BR.md](docs/ARCHITECTURE.pt-BR.md).
- A limpeza exclui somente o que um grupo de limpeza descreve. Tudo o que o Windows ou um aplicativo não consegue recriar permanece.
- Os scripts do PowerShell precisam rodar no Windows PowerShell 5.1 como SYSTEM e passar no PSScriptAnalyzer com as configurações deste repositório.
- Uma correção vem com um teste que falha sem ela.

Os pull requests executam os testes de unidade, compilam o MSI e rodam os testes de ponta a ponta como SYSTEM no Windows Server 2025 (build 26100) e no Windows 11 em Arm. Eles primeiro instalam a 1.1.0 publicada e deixam que ela se atualize sozinha. Um job separado confere que o MSI se recusa a instalar no Windows Server 2022.

As decisões maiores ficam registradas em [docs/decisions](docs/decisions), por exemplo [por que o agente é escrito em C#](docs/decisions/0001-csharp-or-rust.pt-BR.md).
