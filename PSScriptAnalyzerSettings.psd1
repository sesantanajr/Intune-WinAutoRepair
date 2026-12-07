@{
    Severity     = @('Error', 'Warning')
    ExcludeRules = @(
        'PSAvoidUsingWriteHost',                       # saída colorida apenas no modo interativo
        'PSAvoidUsingEmptyCatchBlock',                 # limpezas "best effort" intencionais
        'PSUseShouldProcessForStateChangingFunctions', # mecanismo não interativo (SYSTEM)
        'PSUseSingularNouns',
        'PSReviewUnusedParameter',                     # parâmetros do script usados em escopo de script
        'PSUseDeclaredVarsMoreThanAssignments'         # falsos positivos com variáveis usadas em blocos de teste do Pester
    )
}
