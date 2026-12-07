# Changelog

## [1.0.0] - 2026-12-07

### Adicionado
- `ADMX/WinAutoRepair.admx` + ADML `en-US` (Intune) e `pt-BR` (GPO): 13 políticas de computador em 5 categorias
  (geral, agendamento e resiliência, reparo DISM/SFC, Limpeza de Disco, logs e reinicialização), sem dependências de outros ADMX.
- `src/WinAutoRepair.ps1`: mecanismo único executado como SYSTEM
  - tarefas `\WinAutoRepair\WinAutoRepair - Sync` (boot, retomada, a cada hora) e `\WinAutoRepair\WinAutoRepair - Maintenance` (agendamento da política);
  - DISM (CheckHealth/ScanHealth/RestoreHealth/inteligente, `/Source`, `/LimitAccess`, `/StartComponentCleanup`, `/ResetBase`);
  - SFC (`/scannow`, `/verifyonly`) com resultado independente de idioma (CBS.log `[SR]`);
  - Limpeza de Disco silenciosa (`cleanmgr /sagerun:4242`) com 28 itens selecionáveis e limpeza estendida (Lixeira por idade e Temp de todos os perfis);
  - execução perdida, retomada após reinício/desligamento (limite de tentativas), adiamento por bateria/espaço/reinicialização pendente;
  - execução sob demanda por token; reinicialização opcional pós-reparo;
  - logs CMTrace na pasta de logs do Intune (IME), rotação, resumo JSON estruturado (`WinAutoRepair-Status.json`), `-Mode Status -Json` e Log de Eventos (IDs 1000–1021).
- Scripts do Intune: detecção do app Win32, par de Correções (relatório de saúde e correção) e Conformidade Personalizada (`Discover-WinAutoRepairCompliance.ps1` + `WinAutoRepair-ComplianceRules.json`).
- `tools/Build-IntunePackage.ps1`: empacotamento automatizado de `WinAutoRepair.intunewin`, ZIPs e `SHA256SUMS.txt`.
- Documentação completa com diagramas Mermaid, referência automática de políticas (`docs/POLICIES.md`), capa e 8 prints reais do Windows.
- Testes Pester (unitários e integração em Windows Server 2022/2025), PSScriptAnalyzer e workflows de CI e release (`.intunewin`).
