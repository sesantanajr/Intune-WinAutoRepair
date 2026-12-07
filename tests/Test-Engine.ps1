# No servicing or registry changes. Run using Windows PowerShell 5.1.
$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
. "$root\src\Engine.ps1"
function Assert-Equal($Actual,$Expected) {
    if ($Actual -ne $Expected) { throw "Expected '$Expected', got '$Actual'" }
}
Get-ChildItem $root -Filter *.ps1 -Recurse | ForEach-Object {
    $tokens=$null; $errors=$null
    $null=[System.Management.Automation.Language.Parser]::ParseFile($_.FullName,[ref]$tokens,[ref]$errors)
    if ($errors.Count) { throw "$($_.Name): $($errors.Message -join '; ')" }
}
Assert-Equal (Get-LatestSlot -Now ([datetime]'2026-12-07T02:00:00') -Days Monday -Time '03:00') '202611300300'
Assert-Equal (Get-LatestSlot -Now ([datetime]'2026-12-07T03:00:00') -Days Monday -Time '03:00') '202612070300'
Assert-Equal (Get-LatestSlot -Now ([datetime]'2026-12-09T08:00:00') -Days @('Sunday','Wednesday') -Time '03:00') '202612090300'
$invalid=$false
try { $null=Get-LatestSlot -Now (Get-Date) -Days Monday -Time '25:00' } catch { $invalid=$true }
Assert-Equal $invalid $true
$p=Get-MaintenancePolicy ([pscustomobject]@{Enabled=1;Days='Sunday,Wednesday';Time='03:00';RunSFC=1;RunDISM=1})
Assert-Equal ($p.Steps -join ',') 'DISM,SFC'
Assert-Equal (Get-MaintenancePolicy ([pscustomobject]@{Enabled=0})) $null
$invalid=$false
try { $null=Get-MaintenancePolicy ([pscustomobject]@{Enabled=1;Days='Sunday';Time='03:00';RunCleanup=1}) } catch { $invalid=$true }
Assert-Equal $invalid $true
$p=Get-MaintenancePolicy ([pscustomobject]@{Enabled=1;Days='Sunday';Time='03:00';RunCleanup=1;CleanThumbnails=1})
Assert-Equal ($p.Categories -join ',') 'Thumbnail Cache'
$s=Get-NextState -State $null -Slot '202612070300' -Config 'a'
$s.Completed=@('DISM')
$s2=Get-NextState -State $s -Slot '202612070300' -Config 'a'
Assert-Equal ($s2.Completed -join ',') 'DISM'
$s.Done=$true
Assert-Equal (Get-NextState -State $s -Slot '202612070300' -Config 'a').Done $true
Assert-Equal (Get-NextState -State $s -Slot '202612140300' -Config 'a').Done $false
Assert-Equal (Get-NextState -State $s -Slot '202612070300' -Config 'b').Done $false
Assert-Equal (Get-NextState -State $s -Slot '202611300300' -Config 'a').Slot '202612070300'
$tmp=Join-Path ([IO.Path]::GetTempPath()) ("war-{0}.json" -f [guid]::NewGuid())
try {
    Save-RunState $s $tmp
    Assert-Equal (Read-RunState $tmp).Slot '202612070300'
    $s.Done=$false; Save-RunState $s $tmp
    Assert-Equal (Read-RunState $tmp).Done $false
} finally { Remove-Item -LiteralPath $tmp,"$tmp.bak","$tmp.new" -Force -ErrorAction SilentlyContinue }
[xml]$admx=Get-Content "$root\admx\WinAutoRepair.admx" -Raw
[xml]$adml=Get-Content "$root\admx\en-US\WinAutoRepair.adml" -Raw
$ns=New-Object Xml.XmlNamespaceManager($admx.NameTable)
$ns.AddNamespace('p','http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions')
$ns2=New-Object Xml.XmlNamespaceManager($adml.NameTable)
$ns2.AddNamespace('p','http://schemas.microsoft.com/GroupPolicy/2006/07/PolicyDefinitions')
$ids=@($adml.SelectNodes('//p:string',$ns2) | ForEach-Object { $_.id })
foreach ($m in [regex]::Matches($admx.OuterXml,'\$\((?:string)\.([^)]+)\)')) {
    if ($m.Groups[1].Value -notin $ids) { throw "Missing ADML string: $m" }
}
$policies=$admx.SelectNodes('//p:policy',$ns)
Assert-Equal $policies.Count 14
foreach ($policy in $policies) { Assert-Equal $policy.class 'Machine' }
foreach ($field in @('Days','Time')) {
    Assert-Equal @($admx.SelectNodes("//p:text[@id='$field']",$ns)).Count 1
    Assert-Equal @($adml.SelectNodes("//p:textBox[@refId='$field']",$ns2)).Count 1
}
'All non-destructive checks passed.'
