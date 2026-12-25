#requires -Version 5.1
<#
.SYNOPSIS
    Captures REAL screenshots of WinAutoRepair on a Windows machine (used by .github/workflows/screenshots.yml).

.DESCRIPTION
    Runs on a disposable Windows machine (a GitHub-hosted windows-2025 runner, Windows Server 2025 = build 26100)
    with an interactive desktop:
      * installs ADMX\WinAutoRepair.admx and ADMX\en-US\WinAutoRepair.adml in C:\Windows\PolicyDefinitions
        (the policy templates are English only);
      * writes a realistic configuration to the local GPO (Machine\Registry.pol) and applies it with gpupdate,
        so HKLM\SOFTWARE\Policies\WinAutoRepair is populated and gpedit.msc shows the policies as "Enabled";
      * builds and installs WinAutoRepair.msi (tools\Build-Release.ps1), then runs a real disk cleanup
        (WinAutoRepair.exe run --cleanup-only --force) in a visible console, followed by WinAutoRepair.exe status,
        an on-demand audit in the service and WinAutoRepair.exe history;
      * drives gpedit.msc, services.msc and regedit.exe with UI Automation and saves PNG screenshots.

    Output PNG files: gpedit-tree.png, one gpedit-<policy>.png per policy dialog (see Invoke-GpeditCaptures),
    services-msi.png, regedit.png, console-run.png, console-status.png, console-history.png.

    DO NOT run this on a production machine: it overwrites the local Group Policy object and system settings.

.PARAMETER Part
    Ui      : gpedit (tree + policy dialogs), Windows Services and Registry Editor.
    Console : PowerShell console with "run --cleanup-only --force", "status" and "history", plus the real logs.
    All     : both.

.PARAMETER OutDir
    Output folder for the PNG files, logs and debug material.
#>
[CmdletBinding()]
param(
    [ValidateSet('All', 'Ui', 'Console')]
    [string]$Part = 'All',

    [string]$OutDir = (Join-Path $env:TEMP 'war-screens'),

    [string]$RepoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..\..')).Path,

    [int]$Width = 1920,

    [int]$Height = 1080
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'

$DebugDir = Join-Path $OutDir 'debug'
$null = New-Item -Path $OutDir, $DebugDir -ItemType Directory -Force

Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Windows.Forms, System.Drawing

Add-Type -TypeDefinition @'
using System;
using System.Runtime.InteropServices;
public static class WarNative {
    [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
    [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
    [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
    [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
    [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
    [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
    [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
    [DllImport("user32.dll")] public static extern bool SetCursorPos(int x, int y);
    [DllImport("user32.dll")] public static extern void mouse_event(uint f, int dx, int dy, uint data, UIntPtr extra);
    [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
    [DllImport("user32.dll")] public static extern int GetSystemMetrics(int i);
    [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint param, IntPtr vparam, uint winIni);
    [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
    [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
    [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint msg, IntPtr w, IntPtr l);
    [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
    [StructLayout(LayoutKind.Sequential)] public struct RECT { public int Left, Top, Right, Bottom; }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    public struct DEVMODE {
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmDeviceName;
        public short dmSpecVersion; public short dmDriverVersion; public short dmSize; public short dmDriverExtra;
        public int dmFields;
        public int dmPositionX; public int dmPositionY; public int dmDisplayOrientation; public int dmDisplayFixedOutput;
        public short dmColor; public short dmDuplex; public short dmYResolution; public short dmTTOption; public short dmCollate;
        [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string dmFormName;
        public short dmLogPixels; public int dmBitsPerPel; public int dmPelsWidth; public int dmPelsHeight;
        public int dmDisplayFlags; public int dmDisplayFrequency;
        public int dmICMMethod; public int dmICMIntent; public int dmMediaType; public int dmDitherType;
        public int dmReserved1; public int dmReserved2; public int dmPanningWidth; public int dmPanningHeight;
    }
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern bool EnumDisplaySettings(string dev, int mode, ref DEVMODE dm);
    [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ChangeDisplaySettings(ref DEVMODE dm, int flags);

    public static DEVMODE NewDevMode() { DEVMODE d = new DEVMODE(); d.dmSize = (short)Marshal.SizeOf(typeof(DEVMODE)); return d; }

    public static bool Focus(IntPtr h) {
        IntPtr fg = GetForegroundWindow();
        uint me = GetCurrentThreadId();
        uint other = GetWindowThreadProcessId(fg, IntPtr.Zero);
        uint target = GetWindowThreadProcessId(h, IntPtr.Zero);
        AttachThreadInput(me, other, true); AttachThreadInput(me, target, true);
        BringWindowToTop(h); bool ok = SetForegroundWindow(h);
        AttachThreadInput(me, other, false); AttachThreadInput(me, target, false);
        return ok;
    }
}
'@

[void][WarNative]::SetProcessDPIAware()
# Allow this process to move other windows to the foreground (SPI_SETFOREGROUNDLOCKTIMEOUT = 0).
[void][WarNative]::SystemParametersInfo(0x2001, 0, [IntPtr]::Zero, 0x3)

$UIA = [System.Windows.Automation.AutomationElement]
$TS = [System.Windows.Automation.TreeScope]
$CT = [System.Windows.Automation.ControlType]

function Write-Step { param([string]$Text) Write-Host ("[{0:HH:mm:ss}] {1}" -f (Get-Date), $Text) -ForegroundColor Cyan }

# ======================================================================================================
#  Screen helpers
# ======================================================================================================
function Get-ScreenSize { return @([WarNative]::GetSystemMetrics(0), [WarNative]::GetSystemMetrics(1)) }

function Set-ScreenResolution {
    param([int]$W, [int]$H)
    $modes = New-Object System.Collections.Generic.List[string]
    $i = 0
    $dm = [WarNative]::NewDevMode()
    while ([WarNative]::EnumDisplaySettings($null, $i, [ref]$dm)) { $modes.Add(('{0}x{1}x{2}' -f $dm.dmPelsWidth, $dm.dmPelsHeight, $dm.dmBitsPerPel)); $i++; $dm = [WarNative]::NewDevMode() }
    Write-Host ("Display modes: {0}" -f (($modes | Select-Object -Unique) -join ', '))
    $candidates = @(@($W, $H), @(1920, 1080), @(1680, 1050), @(1600, 900), @(1440, 900), @(1366, 768), @(1280, 1024), @(1280, 800))
    foreach ($c in $candidates) {
        $cur = [WarNative]::NewDevMode()
        [void][WarNative]::EnumDisplaySettings($null, -1, [ref]$cur)
        if ($cur.dmPelsWidth -eq $c[0] -and $cur.dmPelsHeight -eq $c[1]) { Write-Host "Resolution already $($c[0])x$($c[1])"; return }
        $cur.dmPelsWidth = $c[0]; $cur.dmPelsHeight = $c[1]; $cur.dmFields = 0x00080000 -bor 0x00100000
        $r = [WarNative]::ChangeDisplaySettings([ref]$cur, 0)
        Write-Host ("ChangeDisplaySettings {0}x{1} -> {2}" -f $c[0], $c[1], $r)
        if ($r -eq 0) { Start-Sleep -Seconds 3; break }
    }
    if ((Get-ScreenSize)[0] -lt 1200 -and (Get-Command Set-DisplayResolution -ErrorAction SilentlyContinue)) {
        try { Set-DisplayResolution -Width $W -Height $H -Force -ErrorAction Stop; Start-Sleep -Seconds 3 } catch { Write-Host "Set-DisplayResolution failed: $_" }
    }
    $s = Get-ScreenSize
    Write-Host ("Screen size now: {0}x{1}" -f $s[0], $s[1])
}

function Save-ScreenRect {
    param([int]$X, [int]$Y, [int]$W, [int]$H, [Parameter(Mandatory)][string]$Path)
    $s = Get-ScreenSize
    if ($X -lt 0) { $W += $X; $X = 0 }
    if ($Y -lt 0) { $H += $Y; $Y = 0 }
    if ($X + $W -gt $s[0]) { $W = $s[0] - $X }
    if ($Y + $H -gt $s[1]) { $H = $s[1] - $Y }
    $bmp = New-Object System.Drawing.Bitmap $W, $H
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    try {
        $g.CopyFromScreen($X, $Y, 0, 0, (New-Object System.Drawing.Size $W, $H))
        $bmp.Save($Path, [System.Drawing.Imaging.ImageFormat]::Png)
        # crude "is it black?" check for the log
        $sum = 0; $n = 0
        for ($i = 1; $i -lt 10; $i++) { for ($j = 1; $j -lt 10; $j++) { $p = $bmp.GetPixel([int]($W * $i / 10), [int]($H * $j / 10)); $sum += $p.R + $p.G + $p.B; $n++ } }
        Write-Host ("Saved {0} ({1}x{2}, avg brightness {3:N0})" -f $Path, $W, $H, ($sum / $n / 3))
    }
    finally { $g.Dispose(); $bmp.Dispose() }
}

function Save-FullScreen {
    param([string]$Name)
    $s = Get-ScreenSize
    try { Save-ScreenRect -X 0 -Y 0 -W $s[0] -H $s[1] -Path (Join-Path $DebugDir "$Name.png") } catch { Write-Host "Full screen capture failed: $_" }
}

function Get-WindowBounds {
    param([IntPtr]$Hwnd)
    $r = New-Object WarNative+RECT
    $hr = [WarNative]::DwmGetWindowAttribute($Hwnd, 9, [ref]$r, [System.Runtime.InteropServices.Marshal]::SizeOf($r))
    if ($hr -ne 0) { [void][WarNative]::GetWindowRect($Hwnd, [ref]$r) }
    return $r
}

function Save-Window {
    param([IntPtr]$Hwnd, [Parameter(Mandatory)][string]$Name, [int]$Pad = 0)
    [void][WarNative]::Focus($Hwnd)
    Start-Sleep -Milliseconds 1500
    $r = Get-WindowBounds -Hwnd $Hwnd
    Save-ScreenRect -X ($r.Left - $Pad) -Y ($r.Top - $Pad) -W ($r.Right - $r.Left + 2 * $Pad) -H ($r.Bottom - $r.Top + 2 * $Pad) -Path (Join-Path $OutDir $Name)
}

function Set-WindowBox {
    param([IntPtr]$Hwnd, [int]$X, [int]$Y, [int]$W, [int]$H)
    [void][WarNative]::ShowWindow($Hwnd, 9) # SW_RESTORE
    [void][WarNative]::SetWindowPos($Hwnd, [IntPtr]::Zero, $X, $Y, $W, $H, 0x0040)
    Start-Sleep -Milliseconds 800
}

# ======================================================================================================
#  UI Automation helpers
# ======================================================================================================
function Wait-Element {
    param(
        [Parameter(Mandatory)]$Parent,
        [string]$Name,
        $ControlType,
        [System.Windows.Automation.TreeScope]$Scope = [System.Windows.Automation.TreeScope]::Descendants,
        [int]$TimeoutSec = 30,
        [switch]$Like,
        [string]$ClassName
    )
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        $conds = @()
        if ($ClassName) { $conds += New-Object System.Windows.Automation.PropertyCondition($UIA::ClassNameProperty, $ClassName) }
        if ($ControlType) { $conds += New-Object System.Windows.Automation.PropertyCondition($UIA::ControlTypeProperty, $ControlType) }
        if ($Name -and -not $Like) { $conds += New-Object System.Windows.Automation.PropertyCondition($UIA::NameProperty, $Name) }
        $cond = if ($conds.Count -eq 0) { [System.Windows.Automation.Condition]::TrueCondition }
        elseif ($conds.Count -eq 1) { $conds[0] }
        else { New-Object System.Windows.Automation.AndCondition -ArgumentList (,[System.Windows.Automation.Condition[]]$conds) }
        try {
            if ($Like) {
                foreach ($e in $Parent.FindAll($Scope, $cond)) { if ($e.Current.Name -like "*$Name*") { return $e } }
            }
            else {
                $e = $Parent.FindFirst($Scope, $cond)
                if ($e) { return $e }
            }
        }
        catch { }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    throw "UI element not found: '$Name' ($ControlType)"
}

function Wait-TopWindow {
    param([string]$Name, [string]$ClassName, [int]$TimeoutSec = 60, [switch]$Like)
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        foreach ($w in $UIA::RootElement.FindAll($TS::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
            try {
                $n = $w.Current.Name; $c = $w.Current.ClassName
                $okName = (-not $Name) -or ($(if ($Like) { $n -like "*$Name*" } else { $n -eq $Name }))
                $okClass = (-not $ClassName) -or ($c -eq $ClassName)
                if ($okName -and $okClass) { return $w }
            }
            catch { }
        }
        Start-Sleep -Milliseconds 500
    } while ((Get-Date) -lt $deadline)
    throw "Top-level window not found: '$Name' [$ClassName]"
}

function Write-UiaTree {
    param($Element, [string]$Path, [int]$MaxDepth = 12)
    $walker = [System.Windows.Automation.TreeWalker]::ControlViewWalker
    $sb = New-Object System.Text.StringBuilder
    $visit = {
        param($el, $depth)
        if ($depth -gt $MaxDepth) { return }
        try { [void]$sb.AppendLine(('{0}{1} "{2}" [{3}] id={4}' -f ('  ' * $depth), $el.Current.ControlType.ProgrammaticName, $el.Current.Name, $el.Current.ClassName, $el.Current.AutomationId)) } catch { }
        $child = $walker.GetFirstChild($el)
        $count = 0
        while ($child -and $count -lt 300) { & $visit $child ($depth + 1); $child = $walker.GetNextSibling($child); $count++ }
    }
    try { & $visit $Element 0 } catch { [void]$sb.AppendLine("walk error: $_") }
    [IO.File]::WriteAllText($Path, $sb.ToString(), (New-Object Text.UTF8Encoding($true)))
}

function Write-TopWindows {
    param([string]$Tag)
    $lines = foreach ($w in $UIA::RootElement.FindAll($TS::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
        try { '"{0}" [{1}] hwnd={2} pid={3}' -f $w.Current.Name, $w.Current.ClassName, $w.Current.NativeWindowHandle, $w.Current.ProcessId } catch { }
    }
    [IO.File]::WriteAllLines((Join-Path $DebugDir "windows-$Tag.txt"), [string[]]$lines, (New-Object Text.UTF8Encoding($true)))
}

function Get-Pattern {
    param($Element, $Pattern)
    $p = $null
    if ($Element.TryGetCurrentPattern($Pattern, [ref]$p)) { return $p }
    return $null
}

function Invoke-Click {
    param($Element, [switch]$Double)
    $pt = $null
    try { $pt = $Element.GetClickablePoint() } catch { $b = $Element.Current.BoundingRectangle; $pt = New-Object System.Windows.Point(($b.Left + $b.Width / 2), ($b.Top + $b.Height / 2)) }
    [void][WarNative]::SetCursorPos([int]$pt.X, [int]$pt.Y)
    Start-Sleep -Milliseconds 150
    $times = if ($Double) { 2 } else { 1 }
    for ($i = 0; $i -lt $times; $i++) {
        [WarNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero)
        [WarNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 80
    }
    # park the mouse in a neutral place so no tooltip/hover shows up in the screenshot
    Start-Sleep -Milliseconds 300
}

function Invoke-Drag {
    param([int]$X1, [int]$Y1, [int]$X2, [int]$Y2)
    [void][WarNative]::SetCursorPos($X1, $Y1); Start-Sleep -Milliseconds 200
    [WarNative]::mouse_event(0x0002, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 200
    $steps = 10
    for ($i = 1; $i -le $steps; $i++) {
        $cx = [int]($X1 + ($X2 - $X1) * $i / $steps); $cy = [int]($Y1 + ($Y2 - $Y1) * $i / $steps)
        $sz = Get-ScreenSize
        [WarNative]::mouse_event(0x8001, [int]($cx * 65535 / ($sz[0] - 1)), [int]($cy * 65535 / ($sz[1] - 1)), 0, [UIntPtr]::Zero)
        Start-Sleep -Milliseconds 40
    }
    [WarNative]::mouse_event(0x0004, 0, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 500
}

function Set-PaneWidth {
    <# Drags the splitter at the right edge of $Element (tree pane) so the pane gets $Width pixels wide. #>
    param($Element, [int]$Width)
    $b = $Element.Current.BoundingRectangle
    Write-Host ("Pane rect before: {0}" -f $b)
    foreach ($off in 2, 4, 1, 6, 3, 8, 0) {
        $b = $Element.Current.BoundingRectangle
        if ($b.Width -ge $Width - 20) { break }
        $x = [int]$b.Right + $off; $y = [int]($b.Top + $b.Height / 2)
        Invoke-Drag -X1 $x -Y1 $y -X2 ([int]$b.Left + $Width + $off) -Y2 $y
        Start-Sleep -Milliseconds 500
    }
    Write-Host ("Pane rect after: {0}" -f $Element.Current.BoundingRectangle)
    $h = [IntPtr]$Element.Current.NativeWindowHandle
    if ($h -ne [IntPtr]::Zero) { [void][WarNative]::SendMessage($h, 0x0114, [IntPtr]6, [IntPtr]::Zero) } # WM_HSCROLL, SB_LEFT
}

function Invoke-LineDown {
    <# Scrolls a list or a tree down by $Lines lines. #>
    param($Element, [int]$Lines)
    $h = [IntPtr]$Element.Current.NativeWindowHandle
    if ($h -eq [IntPtr]::Zero) { return }
    for ($i = 0; $i -lt $Lines; $i++) { [void][WarNative]::SendMessage($h, 0x0115, [IntPtr]1, [IntPtr]::Zero) } # WM_VSCROLL, SB_LINEDOWN
}

function Set-ListColumnsAuto {
    param($List, [int]$Columns = 3)
    $h = [IntPtr]$List.Current.NativeWindowHandle
    if ($h -eq [IntPtr]::Zero) { return }
    for ($c = 0; $c -lt $Columns; $c++) { [void][WarNative]::SendMessage($h, 0x101E, [IntPtr]$c, [IntPtr](-2)) } # LVM_SETCOLUMNWIDTH, LVSCW_AUTOSIZE_USEHEADER
}

function Send-Keys {
    param([IntPtr]$Hwnd, [string]$Keys, [int]$WaitMs = 700)
    [void][WarNative]::Focus($Hwnd)
    Start-Sleep -Milliseconds 200
    [System.Windows.Forms.SendKeys]::SendWait($Keys)
    Start-Sleep -Milliseconds $WaitMs
}

function Move-MouseAway { $s = Get-ScreenSize; [void][WarNative]::SetCursorPos($s[0] - 2, [int]($s[1] / 2)) }

function Select-TreePath {
    <# Expands a TreeView path (list of item names) and selects the last item. #>
    param($Window, [string[]]$Path)
    $current = Wait-Element -Parent $Window -ControlType $CT::Tree -TimeoutSec 60
    $item = $null
    for ($i = 0; $i -lt $Path.Count; $i++) {
        $name = $Path[$i]
        $item = $null
        try { $item = Wait-Element -Parent $current -Name $name -ControlType $CT::TreeItem -Scope $TS::Children -TimeoutSec 20 }
        catch { $item = Wait-Element -Parent $current -Name $name -ControlType $CT::TreeItem -Scope $TS::Descendants -TimeoutSec 20 }
        $scroll = Get-Pattern $item ([System.Windows.Automation.ScrollItemPattern]::Pattern)
        if ($scroll) { try { $scroll.ScrollIntoView() } catch { } }
        if ($i -lt $Path.Count - 1) {
            $ec = Get-Pattern $item ([System.Windows.Automation.ExpandCollapsePattern]::Pattern)
            if ($ec -and $ec.Current.ExpandCollapseState -ne [System.Windows.Automation.ExpandCollapseState]::Expanded) {
                try { $ec.Expand() } catch { Write-Host "Expand failed for '$name': $_" }
                Start-Sleep -Milliseconds 1500
            }
        }
        $current = $item
    }
    $sel = Get-Pattern $item ([System.Windows.Automation.SelectionItemPattern]::Pattern)
    if ($sel) { $sel.Select() } else { Invoke-Click $item }
    Start-Sleep -Seconds 2
    return $item
}

# ======================================================================================================
#  ADML strings
# ======================================================================================================
$AdmlEn = Join-Path $RepoRoot 'ADMX\en-US\WinAutoRepair.adml'
[xml]$AdmlXml = [IO.File]::ReadAllText($AdmlEn, [Text.Encoding]::UTF8)
$AdmlStrings = @{}
foreach ($s in $AdmlXml.policyDefinitionResources.resources.stringTable.string) { $AdmlStrings[$s.id] = $s.InnerText }
function S { param([string]$Id) if (-not $AdmlStrings.ContainsKey($Id)) { throw "ADML string '$Id' not found" }; return $AdmlStrings[$Id] }

# ======================================================================================================
#  Setup: ADMX + local GPO (Registry.pol) + registry + IME folder
# ======================================================================================================
function Install-Admx {
    Write-Step 'Installing ADMX and en-US ADML into C:\Windows\PolicyDefinitions'
    $pd = Join-Path $env:SystemRoot 'PolicyDefinitions'
    $d = Join-Path $pd 'en-US'
    if (-not (Test-Path $d)) { $null = New-Item $d -ItemType Directory -Force }
    Copy-Item (Join-Path $RepoRoot 'ADMX\WinAutoRepair.admx') $pd -Force
    Copy-Item $AdmlEn (Join-Path $d 'WinAutoRepair.adml') -Force
}

function Get-PolicyEntries {
    $k = 'Software\Policies\WinAutoRepair'
    $e = New-Object System.Collections.Generic.List[object]
    $add = { param($sub, $name, $value) $key = if ($sub) { "$k\$sub" } else { $k }; $e.Add([pscustomobject]@{ Key = $key; Name = $name; Value = $value }) }

    # 1 - Enable automatic maintenance: Full (disk cleanup, then DISM + SFC), verbose logging off
    & $add '' 'Enabled' 1
    & $add '' 'OperationMode' 1
    & $add '' 'VerboseLogging' 0
    # 2 - Maintenance schedule: weekly on Wednesday at 02:00, random delay up to 30 minutes, catch-up on
    & $add 'Schedule' 'Configured' 1
    & $add 'Schedule' 'Frequency' 2
    & $add 'Schedule' 'Hour' 2
    & $add 'Schedule' 'Minute' 0
    foreach ($d in 'Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday') { & $add 'Schedule' $d ([int]($d -eq 'Wednesday')) }
    & $add 'Schedule' 'DayOfMonth' 15
    & $add 'Schedule' 'MonthlyWeekOrdinal' 3
    & $add 'Schedule' 'IntervalHours' 24
    & $add 'Schedule' 'RandomJitterMinutes' 30
    & $add 'Schedule' 'CatchUpIfMissed' 1
    # 4 - Power and network conditions
    & $add 'Safeguards' 'Configured' 1
    & $add 'Safeguards' 'RequireAcPower' 0
    & $add 'Safeguards' 'MinBatteryPercent' 20
    & $add 'Safeguards' 'PauseOnBatterySaver' 0
    & $add 'Safeguards' 'SkipDismOnMeteredNetwork' 1
    & $add 'Safeguards' 'KeepAwake' 1
    # 5 - Wait until nobody is using the device: up to 24 hours
    & $add 'UserActivity' 'Enabled' 1
    & $add 'UserActivity' 'MaxWaitHours' 24
    # 7 - Disk cleanup: the defaults of the ADML presentation (they match the schema defaults), and two sample exclusions
    & $add 'Cleanup' 'Configured' 1
    $cleanup = $AdmlXml.policyDefinitionResources.resources.presentationTable.presentation | Where-Object { $_.id -eq 'WAR_Cleanup' }
    if (-not $cleanup) { throw "ADML presentation 'WAR_Cleanup' not found" }
    foreach ($cb in $cleanup.checkBox) { & $add 'Cleanup' $cb.refId ([int]($cb.defaultChecked -eq 'true')) }
    foreach ($nb in $cleanup.decimalTextBox) { & $add 'Cleanup' $nb.refId ([int]$nb.defaultValue) }
    & $add 'Cleanup' 'ExcludedPaths' 'C:\Windows\Temp\Contoso;%LOCALAPPDATA%\Temp\ContosoApp'
    # 8 - Clean up when disk space is low: below 10 GB, at most once a day
    & $add 'LowDiskSpace' 'Enabled' 1
    & $add 'LowDiskSpace' 'FreeSpaceThresholdGB' 10
    & $add 'LowDiskSpace' 'MinIntervalHours' 24
    # 9 - Agent self-update: enabled with the defaults (official GitHub releases, weekly on Tuesday at 12:00, delay up to 120 minutes)
    & $add 'SelfUpdate' 'Enabled' 1
    & $add 'SelfUpdate' 'Source' ''
    & $add 'SelfUpdate' 'TargetVersion' ''
    & $add 'SelfUpdate' 'SignerThumbprint' ''
    & $add 'SelfUpdate' 'Frequency' 2
    & $add 'SelfUpdate' 'Hour' 12
    & $add 'SelfUpdate' 'Minute' 0
    foreach ($d in 'Sunday', 'Monday', 'Tuesday', 'Wednesday', 'Thursday', 'Friday', 'Saturday') { & $add 'SelfUpdate' $d ([int]($d -eq 'Tuesday')) }
    & $add 'SelfUpdate' 'DayOfMonth' 1
    & $add 'SelfUpdate' 'MonthlyWeekOrdinal' 2
    & $add 'SelfUpdate' 'IntervalHours' 24
    & $add 'SelfUpdate' 'RandomJitterMinutes' 120
    & $add 'SelfUpdate' 'CatchUpIfMissed' 1
    # Not configured on purpose: Run maintenance now (OnDemand), System repair (Repair) and Uninstall protection.
    return $e
}

function Write-RegistryPol {
    <# Writes a PReg (Registry.pol) file: header 'PReg' v1, entries [key;value;type;size;data] in UTF-16LE. #>
    param([string]$Path, $Entries)
    $u = [Text.Encoding]::Unicode
    $ms = New-Object IO.MemoryStream
    $w = New-Object IO.BinaryWriter($ms)
    $w.Write([uint32]0x67655250); $w.Write([uint32]1)
    $sep = $u.GetBytes(';')
    foreach ($e in $Entries) {
        $w.Write($u.GetBytes('[')); $w.Write($u.GetBytes($e.Key + [char]0)); $w.Write($sep)
        $w.Write($u.GetBytes($e.Name + [char]0)); $w.Write($sep)
        if ($e.Value -is [string]) { $type = 1; $data = $u.GetBytes($e.Value + [char]0) }
        else { $type = 4; $data = [BitConverter]::GetBytes([uint32]$e.Value) }
        $w.Write([uint32]$type); $w.Write($sep); $w.Write([uint32]$data.Length); $w.Write($sep); $w.Write($data); $w.Write($u.GetBytes(']'))
    }
    $w.Flush()
    [IO.File]::WriteAllBytes($Path, $ms.ToArray())
}

function Set-Policy {
    Write-Step 'Writing the local GPO (Machine\Registry.pol) and HKLM\SOFTWARE\Policies\WinAutoRepair'
    $entries = Get-PolicyEntries
    $gp = Join-Path $env:SystemRoot 'System32\GroupPolicy'
    $null = New-Item (Join-Path $gp 'Machine') -ItemType Directory -Force
    Write-RegistryPol -Path (Join-Path $gp 'Machine\Registry.pol') -Entries $entries
    $ini = "[General]`r`ngPCFunctionalityVersion=2`r`ngPCMachineExtensionNames=[{35378EAC-683F-11D2-A89A-0080C7FC6CC5}{D02B1F72-3407-48AE-BA88-E8213C6761F1}]`r`nVersion=1`r`n"
    [IO.File]::WriteAllText((Join-Path $gp 'gpt.ini'), $ini, [Text.Encoding]::ASCII)

    # Direct write as well (identical values), in case gpupdate is slow on the runner.
    foreach ($e in $entries) {
        $p = "HKLM:\$($e.Key)"
        if (-not (Test-Path $p)) { $null = New-Item $p -Force }
        if ($e.Value -is [string]) { $null = New-ItemProperty $p -Name $e.Name -Value $e.Value -PropertyType String -Force }
        else { $null = New-ItemProperty $p -Name $e.Name -Value ([int]$e.Value) -PropertyType DWord -Force }
    }
    try { & gpupdate.exe /target:computer /force /wait:120 | Out-Host } catch { Write-Host "gpupdate failed: $_" }
    & reg.exe query 'HKLM\SOFTWARE\Policies\WinAutoRepair' /s | Out-File (Join-Path $DebugDir 'policy-registry.txt') -Encoding utf8

    # Emulate an Intune-managed device so the engine logs to the IME log folder.
    $null = New-Item 'C:\ProgramData\Microsoft\IntuneManagementExtension\Logs' -ItemType Directory -Force
}

function Install-Engine {
    Write-Step 'Building and installing WinAutoRepair.msi (/qn)'
    $distDir = Join-Path $RepoRoot 'dist'
    $msi = Join-Path $distDir 'WinAutoRepair.msi'
    if (-not (Test-Path -LiteralPath $msi)) {
        & powershell.exe -NoProfile -ExecutionPolicy Bypass -File (Join-Path $RepoRoot 'tools\Build-Release.ps1') -OutputDirectory $distDir -SkipIntuneWin | Out-Host
    }
    $p = Start-Process -FilePath 'msiexec.exe' -ArgumentList "/i `"$msi`" /qn /norestart" -Wait -PassThru
    Write-Host "MSI install exit code: $($p.ExitCode)"
    if ($p.ExitCode -ne 0) { throw "MSI install failed ($($p.ExitCode))" }
    Start-Sleep -Seconds 3
}

function Stop-Apps { foreach ($n in 'mmc', 'regedit') { Get-Process $n -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue }; Start-Sleep -Seconds 1 }

# ======================================================================================================
#  Captures: Group Policy editor
# ======================================================================================================
function Get-MainBox {
    $s = Get-ScreenSize
    $w = [Math]::Min(1400, $s[0] - 20); $h = [Math]::Min(860, $s[1] - 60)
    return @(10, 10, $w, $h)
}

function Find-Dialog {
    param($Main, [string]$Name, [int]$TimeoutSec = 15)
    $cond = New-Object System.Windows.Automation.AndCondition -ArgumentList (,[System.Windows.Automation.Condition[]]@(
        (New-Object System.Windows.Automation.PropertyCondition($UIA::ControlTypeProperty, $CT::Window)),
        (New-Object System.Windows.Automation.PropertyCondition($UIA::NameProperty, $Name))))
    $deadline = (Get-Date).AddSeconds($TimeoutSec)
    do {
        foreach ($scope in @(@($UIA::RootElement, $TS::Children), @($Main, $TS::Descendants))) {
            try { $d = $scope[0].FindFirst($scope[1], $cond); if ($d) { return $d } } catch { }
        }
        try {
            $mainPid = $Main.Current.ProcessId
            foreach ($w in $UIA::RootElement.FindAll($TS::Children, [System.Windows.Automation.Condition]::TrueCondition)) {
                if ($w.Current.ProcessId -eq $mainPid -and $w.Current.ClassName -eq '#32770') { Write-Host "Dialog found by class: '$($w.Current.Name)'"; return $w }
            }
        }
        catch { }
        Start-Sleep -Milliseconds 700
    } while ((Get-Date) -lt $deadline)
    return $null
}

function Open-PolicyDialog {
    param($Main, [string]$PolicyName)
    $item = Wait-Element -Parent $Main -Name $PolicyName -ControlType $CT::ListItem -TimeoutSec 30
    $sel = Get-Pattern $item ([System.Windows.Automation.SelectionItemPattern]::Pattern)
    if ($sel) { $sel.Select() }
    Start-Sleep -Milliseconds 500
    [void][WarNative]::Focus([IntPtr]$Main.Current.NativeWindowHandle)
    Invoke-Click $item -Double
    $dlg = Find-Dialog -Main $Main -Name $PolicyName -TimeoutSec 15
    if ($dlg) { return $dlg }
    Write-Host 'Double-click did not open the dialog; trying Enter.'
    try { $item.SetFocus() } catch { }
    [System.Windows.Forms.SendKeys]::SendWait('{ENTER}')
    $dlg = Find-Dialog -Main $Main -Name $PolicyName -TimeoutSec 20
    if ($dlg) { return $dlg }
    throw "Policy dialog '$PolicyName' not found"
}

function Save-PolicyDialog {
    param($Main, [string]$PolicyName, [string]$FileName, [int]$DialogWidth = 1180)
    $dlg = Open-PolicyDialog -Main $Main -PolicyName $PolicyName
    $h = [IntPtr]$dlg.Current.NativeWindowHandle
    $s = Get-ScreenSize
    $dh = [Math]::Min(1000, $s[1] - 50)
    Set-WindowBox -Hwnd $h -X ([int](($s[0] - $DialogWidth) / 2)) -Y 5 -W $DialogWidth -H $dh
    # The picture shows the options of every policy, also of one that is not configured (nothing is saved).
    # UI Automation exposes the option button as a pane, so it is clicked with a message.
    try {
        $enabled = Wait-Element -Parent $dlg -Name 'Enabled' -TimeoutSec 10
        [void][WarNative]::SendMessage([IntPtr]$enabled.Current.NativeWindowHandle, 0x00F5, [IntPtr]::Zero, [IntPtr]::Zero) # BM_CLICK
        Start-Sleep -Seconds 1
    }
    catch { Write-Host "Option 'Enabled' not found: $_" }
    Write-UiaTree -Element $dlg -Path (Join-Path $DebugDir "$FileName.uia.txt") -MaxDepth 8
    Move-MouseAway
    Save-Window -Hwnd $h -Name $FileName
    try { $cancel = Wait-Element -Parent $dlg -Name 'Cancel' -ControlType $CT::Button -TimeoutSec 5; ($cancel.GetCurrentPattern([System.Windows.Automation.InvokePattern]::Pattern)).Invoke() }
    catch { [void][WarNative]::Focus($h); [System.Windows.Forms.SendKeys]::SendWait('{ESC}') }
    Start-Sleep -Seconds 2
}

function Open-Gpedit {
    <# Opens gpedit.msc and navigates to Computer Configuration > Administrative Templates > WinAutoRepair by
       double-clicking the folders in the result pane (the scope tree items are not exposed to UI Automation). #>
    param([string]$Tag)
    Stop-Apps
    Start-Process mmc.exe -ArgumentList 'gpedit.msc'
    $main = Wait-TopWindow -Name 'Local Group Policy Editor' -TimeoutSec 90
    $hwnd = [IntPtr]$main.Current.NativeWindowHandle
    $box = Get-MainBox
    Set-WindowBox -Hwnd $hwnd -X $box[0] -Y $box[1] -W $box[2] -H $box[3]
    [void][WarNative]::Focus($hwnd)
    $tree = Wait-Element -Parent $main -ControlType $CT::Tree -TimeoutSec 30
    Set-PaneWidth -Element $tree -Width 430
    foreach ($name in @('Computer Configuration', 'Administrative Templates', (S 'WAR_Root'))) {
        $list = Wait-Element -Parent $main -Name 'Console Embedded Window Results' -ControlType $CT::List -TimeoutSec 30
        $item = Wait-Element -Parent $list -Name $name -ControlType $CT::ListItem -TimeoutSec 60
        Write-Host "Opening folder '$name'"
        [void][WarNative]::Focus($hwnd)
        $sel = Get-Pattern $item ([System.Windows.Automation.SelectionItemPattern]::Pattern)
        if ($sel) { $sel.Select() }
        Invoke-Click $item -Double
        Start-Sleep -Seconds 3
    }
    Save-FullScreen "gpedit-$Tag"
    $h = [IntPtr]$tree.Current.NativeWindowHandle
    if ($h -ne [IntPtr]::Zero) { [void][WarNative]::SendMessage($h, 0x0114, [IntPtr]6, [IntPtr]::Zero) }
    return $main
}

function Invoke-GpeditCaptures {
    Write-Step 'Group Policy editor'
    # Tree: the WinAutoRepair category with its 10 policies ("Enable automatic maintenance" selected).
    try {
        $main = Open-Gpedit -Tag 'tree-nav'
        $hwnd = [IntPtr]$main.Current.NativeWindowHandle
        $list = Wait-Element -Parent $main -Name 'Console Embedded Window Results' -ControlType $CT::List -TimeoutSec 30
        $item = Wait-Element -Parent $list -Name (S 'WAR_Maintenance') -ControlType $CT::ListItem -TimeoutSec 30
        $sel = Get-Pattern $item ([System.Windows.Automation.SelectionItemPattern]::Pattern)
        if ($sel) { $sel.Select() }
        Set-ListColumnsAuto -List $list -Columns 2
        Write-UiaTree -Element $main -Path (Join-Path $DebugDir 'gpedit.uia.txt')
        Move-MouseAway
        Start-Sleep -Seconds 2
        Save-Window -Hwnd $hwnd -Name 'gpedit-tree.png'
    }
    catch { Write-Host "gpedit-tree failed: $_"; Save-FullScreen 'gpedit-tree-error'; Write-TopWindows 'gpedit' }

    # Policy dialogs: one gpedit session each, so a failure does not affect the next capture.
    $dialogs = @(
        @{ Tag = 'cleanup'; Policy = 'WAR_Cleanup'; File = 'gpedit-cleanup.png'; Width = 1180 },
        @{ Tag = 'schedule'; Policy = 'WAR_Schedule'; File = 'gpedit-schedule.png'; Width = 1100 },
        @{ Tag = 'selfupdate'; Policy = 'WAR_SelfUpdate'; File = 'gpedit-selfupdate.png'; Width = 1100 },
        @{ Tag = 'safeguards'; Policy = 'WAR_Safeguards'; File = 'gpedit-safeguards.png'; Width = 1100 },
        @{ Tag = 'useractivity'; Policy = 'WAR_UserActivity'; File = 'gpedit-useractivity.png'; Width = 1100 },
        @{ Tag = 'repair'; Policy = 'WAR_Repair'; File = 'gpedit-repair.png'; Width = 1100 },
        @{ Tag = 'lowdiskspace'; Policy = 'WAR_LowDiskSpace'; File = 'gpedit-lowdiskspace.png'; Width = 1100 }
    )
    foreach ($dlg in $dialogs) {
        try {
            $main = Open-Gpedit -Tag ("{0}-nav" -f $dlg.Tag)
            Save-PolicyDialog -Main $main -PolicyName (S $dlg.Policy) -FileName $dlg.File -DialogWidth $dlg.Width
        }
        catch { Write-Host ("{0} failed: {1}" -f $dlg.File, $_); Save-FullScreen ("gpedit-{0}-error" -f $dlg.Tag); Write-TopWindows $dlg.Tag }
    }
    Stop-Apps
}

# ======================================================================================================
#  Captures: Windows Services and Registry Editor
# ======================================================================================================
function Invoke-ServicesCapture {
    Write-Step 'Windows Services (services.msc)'
    Stop-Apps
    Start-Process mmc.exe -ArgumentList 'services.msc'
    $main = Wait-TopWindow -Name 'Services' -TimeoutSec 90
    $hwnd = [IntPtr]$main.Current.NativeWindowHandle
    $box = Get-MainBox
    Set-WindowBox -Hwnd $hwnd -X $box[0] -Y $box[1] -W $box[2] -H $box[3]
    try {
        Start-Sleep -Seconds 3
        $list = Wait-Element -Parent $main -ClassName 'SysListView32' -TimeoutSec 30
        try {
            $item = Wait-Element -Parent $list -Name 'WinAutoRepair Maintenance Agent' -ControlType $CT::ListItem -TimeoutSec 20
            $scroll = Get-Pattern $item ([System.Windows.Automation.ScrollItemPattern]::Pattern)
            if ($scroll) { try { $scroll.ScrollIntoView() } catch { } }
            $sel = Get-Pattern $item ([System.Windows.Automation.SelectionItemPattern]::Pattern)
            if ($sel) { $sel.Select() } else { Invoke-Click $item }
        }
        catch {
            Invoke-Click $list
            Send-Keys -Hwnd $hwnd -Keys 'WinAutoRepair' -WaitMs 2000
        }
        Set-ListColumnsAuto -List $list -Columns 5
        Invoke-LineDown -Element $list -Lines 4 # the horizontal scroll bar covers the last row
        Start-Sleep -Seconds 2
        Move-MouseAway
        Save-Window -Hwnd $hwnd -Name 'services-msi.png'
    }
    catch { Write-Host "services.msc failed: $_"; Save-FullScreen 'services-error'; Write-UiaTree -Element $main -Path (Join-Path $DebugDir 'services.uia.txt') }
    Stop-Apps
}

function Invoke-RegeditCapture {
    Write-Step 'Registry Editor'
    Stop-Apps
    $k = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Applets\Regedit'
    if (-not (Test-Path $k)) { $null = New-Item $k -Force }
    Set-ItemProperty $k -Name LastKey -Value 'Computer\HKEY_LOCAL_MACHINE\SOFTWARE\Policies\WinAutoRepair\Schedule'
    Start-Process regedit.exe
    try {
        $main = Wait-TopWindow -Name 'Registry Editor' -TimeoutSec 60
        $hwnd = [IntPtr]$main.Current.NativeWindowHandle
        $s = Get-ScreenSize
        Set-WindowBox -Hwnd $hwnd -X 10 -Y 10 -W ([Math]::Min(1180, $s[0] - 20)) -H ([Math]::Min(640, $s[1] - 60))
        Start-Sleep -Seconds 2
        try {
            $tree = Wait-Element -Parent $main -ClassName 'SysTreeView32' -TimeoutSec 10
            Set-PaneWidth -Element $tree -Width 400
            Invoke-LineDown -Element $tree -Lines 12 # shows the subkeys of WinAutoRepair
            $list = Wait-Element -Parent $main -ClassName 'SysListView32' -TimeoutSec 10
            Set-ListColumnsAuto -List $list -Columns 3
        }
        catch { Write-Host "regedit layout tweak failed: $_" }
        Move-MouseAway
        Save-Window -Hwnd $hwnd -Name 'regedit.png'
    }
    catch { Write-Host "regedit failed: $_"; Save-FullScreen 'regedit-error'; Write-TopWindows 'regedit' }
    Stop-Apps
}

# ======================================================================================================
#  Captures: PowerShell console (real run)
# ======================================================================================================
function Set-ConsoleLook {
    # Classic Windows PowerShell look (blue background), Consolas 16.
    foreach ($k in @('HKCU:\Console', 'HKCU:\Console\%SystemRoot%_System32_WindowsPowerShell_v1.0_powershell.exe')) {
        if (-not (Test-Path $k)) { $null = New-Item $k -Force }
        Set-ItemProperty $k -Name FaceName -Value 'Consolas'
        Set-ItemProperty $k -Name FontFamily -Value 0x36 -Type DWord
        Set-ItemProperty $k -Name FontSize -Value 0x00100000 -Type DWord
        Set-ItemProperty $k -Name FontWeight -Value 400 -Type DWord
        Set-ItemProperty $k -Name ColorTable05 -Value 0x00562401 -Type DWord
        Set-ItemProperty $k -Name ColorTable06 -Value 0x00F0EDEE -Type DWord
        Set-ItemProperty $k -Name ScreenColors -Value 0x56 -Type DWord
        Set-ItemProperty $k -Name PopupColors -Value 0xF3 -Type DWord
        Set-ItemProperty $k -Name QuickEdit -Value 0 -Type DWord
        Set-ItemProperty $k -Name CursorSize -Value 25 -Type DWord
    }
    # Make sure the legacy console host is used (not Windows Terminal) so the window can be captured.
    $t = 'HKCU:\Console\%%Startup'
    if (-not (Test-Path $t)) { $null = New-Item $t -Force }
    Set-ItemProperty $t -Name DelegationConsole -Value '{B23D10C0-E52E-411E-9D5B-C09FDF709C7D}'
    Set-ItemProperty $t -Name DelegationTerminal -Value '{B23D10C0-E52E-411E-9D5B-C09FDF709C7D}'
}

function Start-ConsoleCommand {
    param([string]$Arguments, [string]$DoneFile, [int]$Cols = 140, [int]$Rows = 38)
    $engine = 'C:\Program Files\WinAutoRepair\WinAutoRepair.exe'
    $launcher = Join-Path $env:TEMP ("war-console-{0}.ps1" -f ([guid]::NewGuid().ToString('N').Substring(0, 8)))
    $content = @"
`$Host.UI.RawUI.WindowTitle = 'Administrator: Windows PowerShell'
try {
    `$raw = `$Host.UI.RawUI
    `$raw.BufferSize = New-Object Management.Automation.Host.Size($Cols, 3000)
    `$max = `$raw.MaxPhysicalWindowSize
    `$raw.WindowSize = New-Object Management.Automation.Host.Size([Math]::Min($Cols, `$max.Width), [Math]::Min($Rows, `$max.Height))
} catch { }
Clear-Host
Set-Location C:\
Write-Host -NoNewline 'PS C:\> '
Write-Host "& '$engine' $Arguments"
& '$engine' $($Arguments -split ' ')
Set-Content -Path '$DoneFile' -Value `$LASTEXITCODE
"@
    [IO.File]::WriteAllText($launcher, $content, (New-Object Text.UTF8Encoding($true)))
    $p = Start-Process powershell.exe -ArgumentList @('-NoLogo', '-NoExit', '-ExecutionPolicy', 'Bypass', '-File', "`"$launcher`"") -PassThru
    $deadline = (Get-Date).AddSeconds(30)
    while ($p.MainWindowHandle -eq [IntPtr]::Zero -and (Get-Date) -lt $deadline) { Start-Sleep -Milliseconds 500; $p.Refresh() }
    return $p
}

function Wait-File {
    param([string]$Path, [int]$TimeoutMin)
    $deadline = (Get-Date).AddMinutes($TimeoutMin)
    $lastShot = Get-Date
    while (-not (Test-Path $Path) -and (Get-Date) -lt $deadline) {
        Start-Sleep -Seconds 10
        if (((Get-Date) - $lastShot).TotalMinutes -ge 5) { Save-FullScreen ("console-progress-{0:HHmmss}" -f (Get-Date)); $lastShot = Get-Date }
    }
    return (Test-Path $Path)
}

function Invoke-ConsoleCaptures {
    Write-Step 'PowerShell console: WinAutoRepair.exe run --cleanup-only --force (real disk cleanup)'
    Set-ConsoleLook
    $done = Join-Path $env:TEMP 'war-run.done'
    Remove-Item $done -ErrorAction SilentlyContinue
    $p = Start-ConsoleCommand -Arguments 'run --cleanup-only --force' -DoneFile $done -Cols 140 -Rows 34
    Write-Host ("Console pid {0} hwnd {1}" -f $p.Id, $p.MainWindowHandle)
    if ($p.MainWindowHandle -ne [IntPtr]::Zero) { [void][WarNative]::SetWindowPos($p.MainWindowHandle, [IntPtr]::Zero, 20, 20, 0, 0, 0x0001 -bor 0x0040) }
    Save-FullScreen 'console-start'
    if (-not (Wait-File -Path $done -TimeoutMin 40)) { Write-Host 'The run did not finish in time.' }
    else { Write-Host ("Run exit code: {0}" -f (Get-Content $done)) }
    Start-Sleep -Seconds 2
    $p.Refresh()
    try { Save-Window -Hwnd $p.MainWindowHandle -Name 'console-run.png' } catch { Write-Host "console-run capture failed: $_"; Save-FullScreen 'console-run-error' }
    try { $p.Kill() } catch { }
    Start-Sleep -Seconds 1

    Write-Step 'PowerShell console: WinAutoRepair.exe status'
    $done2 = Join-Path $env:TEMP 'war-status.done'
    Remove-Item $done2 -ErrorAction SilentlyContinue
    $p2 = Start-ConsoleCommand -Arguments 'status' -DoneFile $done2 -Cols 120 -Rows 40
    if ($p2.MainWindowHandle -ne [IntPtr]::Zero) { [void][WarNative]::SetWindowPos($p2.MainWindowHandle, [IntPtr]::Zero, 20, 20, 0, 0, 0x0001 -bor 0x0040) }
    $null = Wait-File -Path $done2 -TimeoutMin 3
    Start-Sleep -Seconds 2
    $p2.Refresh()
    try { Save-Window -Hwnd $p2.MainWindowHandle -Name 'console-status.png' } catch { Write-Host "console-status capture failed: $_"; Save-FullScreen 'console-status-error' }
    try { $p2.Kill() } catch { }

    Write-Step 'PowerShell console: WinAutoRepair.exe history'
    if (-not (Invoke-OnDemandAudit -TimeoutMin 40)) { Write-Host 'The on-demand audit did not finish in time.' }
    $done3 = Join-Path $env:TEMP 'war-history.done'
    Remove-Item $done3 -ErrorAction SilentlyContinue
    $p3 = Start-ConsoleCommand -Arguments 'history' -DoneFile $done3 -Cols 120 -Rows 14
    if ($p3.MainWindowHandle -ne [IntPtr]::Zero) { [void][WarNative]::SetWindowPos($p3.MainWindowHandle, [IntPtr]::Zero, 20, 20, 0, 0, 0x0001 -bor 0x0040) }
    $null = Wait-File -Path $done3 -TimeoutMin 3
    Start-Sleep -Seconds 2
    $p3.Refresh()
    try { Save-Window -Hwnd $p3.MainWindowHandle -Name 'console-history.png' } catch { Write-Host "console-history capture failed: $_"; Save-FullScreen 'console-history-error' }
    try { $p3.Kill() } catch { }
}

function Invoke-OnDemandAudit {
    <# A run token for the service, so the history shows more than the console run. The conditions are ignored: the
       desktop of the runner is an unlocked session, and "Wait until nobody is using the device" would hold the run back. #>
    param([int]$TimeoutMin)
    $key = 'HKLM:\SOFTWARE\Policies\WinAutoRepair\OnDemand'
    $null = New-Item $key -Force
    $null = New-ItemProperty $key -Name RunToken -Value 'TICKET-1042' -PropertyType String -Force
    $null = New-ItemProperty $key -Name Scope -Value 4 -PropertyType DWord -Force
    $null = New-ItemProperty $key -Name BypassSafeguards -Value 1 -PropertyType DWord -Force
    $null = New-ItemProperty $key -Name Enabled -Value 1 -PropertyType DWord -Force
    $deadline = (Get-Date).AddMinutes($TimeoutMin)
    do {
        Start-Sleep -Seconds 15
        $json = & 'C:\Program Files\WinAutoRepair\WinAutoRepair.exe' history --json | Out-String
        $finished = $json -match '"reason":\s*"OnDemand"'
    } while (-not $finished -and (Get-Date) -lt $deadline)
    Remove-Item $key -Recurse -Force
    return $finished
}

function Copy-Logs {
    $logDir = Join-Path $OutDir 'logs'
    $null = New-Item $logDir -ItemType Directory -Force
    Copy-Item 'C:\ProgramData\Microsoft\IntuneManagementExtension\Logs\WinAutoRepair*' $logDir -Force -ErrorAction SilentlyContinue
    try { Get-EventLog -LogName Application -Source WinAutoRepair -Newest 30 -ErrorAction Stop | Format-List TimeGenerated, EntryType, EventID, Message | Out-String -Width 300 | Set-Content (Join-Path $logDir 'EventLog.txt') -Encoding UTF8 } catch { }
    & reg.exe query 'HKLM\SOFTWARE\WinAutoRepair' /s | Out-File (Join-Path $logDir 'state-registry.txt') -Encoding utf8
    $exe = 'C:\Program Files\WinAutoRepair\WinAutoRepair.exe'
    if (Test-Path -LiteralPath $exe) {
        try { & $exe policy --json | Out-File (Join-Path $logDir 'policy.json') -Encoding utf8 } catch { Write-Host "policy --json failed: $_" }
        try { & $exe status | Out-File (Join-Path $logDir 'status.txt') -Encoding utf8 } catch { Write-Host "status failed: $_" }
    }
    & sc.exe qc WinAutoRepair | Out-File (Join-Path $logDir 'service-qc.txt') -Encoding utf8
}

# ======================================================================================================
#  Main
# ======================================================================================================
Write-Step "Part: $Part | Repo: $RepoRoot | Out: $OutDir"
Set-ScreenResolution -W $Width -H $Height
Save-FullScreen 'desktop-initial'
Write-TopWindows 'initial'

Install-Admx
Set-Policy

if ($Part -in @('All', 'Ui')) {
    try { Invoke-GpeditCaptures } catch { Write-Host "gpedit captures failed: $_"; Save-FullScreen 'gpedit-fatal' }
}
Install-Engine
if ($Part -in @('All', 'Ui')) {
    try { Invoke-ServicesCapture } catch { Write-Host "services capture failed: $_" }
    try { Invoke-RegeditCapture } catch { Write-Host "regedit capture failed: $_" }
}
if ($Part -in @('All', 'Console')) {
    try { Invoke-ConsoleCaptures } catch { Write-Host "console captures failed: $_"; Save-FullScreen 'console-fatal' }
}
Copy-Logs
Get-ChildItem $OutDir -Recurse -File | Select-Object FullName, Length | Format-Table -AutoSize | Out-String -Width 250 | Write-Host
