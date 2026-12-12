@{
    Severity     = @('Error', 'Warning')
    ExcludeRules = @(
        'PSAvoidUsingWriteHost',                       # colored output in interactive mode only
        'PSAvoidUsingEmptyCatchBlock',                 # intentional best-effort cleanup
        'PSUseShouldProcessForStateChangingFunctions', # non-interactive engine (SYSTEM)
        'PSUseSingularNouns',
        'PSReviewUnusedParameter',                     # script parameters used at script scope
        'PSUseDeclaredVarsMoreThanAssignments'         # false positives with variables shared across Pester blocks
    )
}
