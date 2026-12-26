# Clicks through the real installer and uninstaller. Leaves Icebound uninstalled and its settings deleted,
# so back up %LOCALAPPDATA%\Icebound\settings.json first. Saves pictures of the windows to build\setup.
param([switch]$SilentOnly) # -SilentOnly skips the parts that click through the windows
$ErrorActionPreference = 'Stop'
Set-Location (Split-Path $PSScriptRoot)
Add-Type -AssemblyName UIAutomationClient, UIAutomationTypes, System.Drawing
Add-Type -Namespace W -Name U -MemberDefinition '[DllImport("user32.dll")] public static extern bool PrintWindow(IntPtr h, IntPtr dc, uint f); [DllImport("user32.dll")] public static extern bool SetProcessDpiAwarenessContext(IntPtr v); [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, uint m, IntPtr w, IntPtr l); [DllImport("user32.dll")] public static extern IntPtr SendMessage(IntPtr h, uint m, IntPtr w, IntPtr l);'
function click($p) { [void][W.U]::PostMessage([IntPtr]$p.Current.NativeWindowHandle, 0xF5, [IntPtr]::Zero, [IntPtr]::Zero) } # BM_CLICK
[void][W.U]::SetProcessDpiAwarenessContext([IntPtr](-4))
New-Item -ItemType Directory -Force build\setup | Out-Null
$A = [Windows.Automation.AutomationElement]; $T = [Windows.Automation.TreeScope]
$setup = (Resolve-Path dist\IceboundSetup.exe).Path
$target = "$env:LOCALAPPDATA\Programs\Icebound"; $data = "$env:LOCALAPPDATA\Icebound"
$start = Join-Path ([Environment]::GetFolderPath('Programs')) 'Icebound.lnk'
$desk = Join-Path ([Environment]::GetFolderPath('DesktopDirectory')) 'Icebound.lnk'
$un = 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\Icebound'
$script:bad = 0
function check($name, $ok) { if (-not $ok) { $script:bad++ }; Write-Host $(if ($ok) { 'ok  ' } else { 'FAIL' }) $name }
function until($seconds, $what) { $end = (Get-Date).AddSeconds($seconds); while ((Get-Date) -lt $end) { $r = & $what; if ($r) { return $r }; Start-Sleep -Milliseconds 150 } }
function window($title) { until 12 { $A::RootElement.FindFirst($T::Children, (New-Object Windows.Automation.PropertyCondition $A::NameProperty, $title)) } }
function part($w, $name) { $w.FindFirst($T::Descendants, (New-Object Windows.Automation.PropertyCondition $A::NameProperty, $name)) }
function press($w, $name) { $p = until 15 { $x = part $w $name; if ($x -and $x.Current.IsEnabled) { $x } }; if (-not $p) { throw "No button: $name" }; click $p }
function tick($w, $name, $want) { $t = part $w $name; $on = { [W.U]::SendMessage([IntPtr]$t.Current.NativeWindowHandle, 0xF0, [IntPtr]::Zero, [IntPtr]::Zero) -eq [IntPtr]1 }; if ((& $on) -ne $want) { click $t; Start-Sleep -Milliseconds 300 }; if ((& $on) -ne $want) { throw "Could not set: $name" } }
function shot($w, $file) {
  Start-Sleep -Milliseconds 350; $r = $w.Current.BoundingRectangle; $b = New-Object Drawing.Bitmap ([int]$r.Width), ([int]$r.Height)
  $g = [Drawing.Graphics]::FromImage($b); $dc = $g.GetHdc(); [void][W.U]::PrintWindow([IntPtr]$w.Current.NativeWindowHandle, $dc, 2); $g.ReleaseHdc($dc); $g.Dispose(); $b.Save("$PWD\build\setup\$file.png"); $b.Dispose()
}
function startup { (Get-ItemProperty 'HKCU:\Software\Microsoft\Windows\CurrentVersion\Run').Icebound }
function appRunning { @(Get-Process Icebound -ErrorAction SilentlyContinue).Count -eq 1 }

if (-not $SilentOnly) {
# 1. Update over the installed, running app
$before = Get-FileHash "$data\settings.json"
Start-Process $setup; $w = window 'Icebound Setup'
check 'offers an update when already installed' (part $w 'Update Icebound')
tick $w 'Put a shortcut on the desktop' $true; tick $w 'Start Icebound when Windows starts' $true; shot $w '1-update'
press $w 'Update'; check 'update finishes' (until 25 { part $w 'Icebound is installed' }); shot $w '2-done'
check 'app and uninstaller are in place' ((Test-Path "$target\Icebound.exe") -and (Test-Path "$target\Uninstall.exe") -and (Test-Path "$target\web\engine.js"))
check 'both shortcuts exist' ((Test-Path $start) -and (Test-Path $desk))
check 'starts with Windows' ((startup) -eq "`"$target\Icebound.exe`" --quiet")
check 'listed in Windows Installed apps' ((Get-ItemProperty $un).DisplayName -eq 'Icebound')
check 'settings kept' ((Get-FileHash "$data\settings.json").Hash -eq $before.Hash)
press $w 'Open Icebound'; check 'opens the app' (until 10 { appRunning }); Start-Sleep 3

# 2. Uninstall the way Windows Settings does it, while the app runs
$cmd = (Get-ItemProperty $un).UninstallString; $exe, $arg = $cmd -split '" ', 2
Start-Process $exe.Trim('"') $arg; $w = window 'Uninstall Icebound'; shot $w '3-uninstall'
press $w 'Uninstall'; check 'uninstall finishes' (until 25 { part $w 'Icebound is removed' }); shot $w '4-removed'; press $w 'Close'
check 'app, shortcuts, startup and list entry are gone' (-not ((Test-Path $target) -or (Test-Path $start) -or (Test-Path $desk) -or (startup) -or (Test-Path $un) -or (appRunning)))
check 'settings kept unless asked' (Test-Path "$data\settings.json")

# 3. Fresh install in the window
Start-Process $setup; $w = window 'Icebound Setup'
check 'offers a fresh install' (part $w 'Install Icebound'); shot $w '5-install'
tick $w 'Put a shortcut on the desktop' $false
press $w 'Install'; check 'install finishes' (until 25 { part $w 'Icebound is installed' }); press $w 'Close'
check 'respects unticked options' ((Test-Path "$target\Icebound.exe") -and -not (Test-Path $desk) -and -not (startup))

}
# 4. Silent install and full removal
# Not -Wait: that would also wait for the wallpaper itself.
$p = [Diagnostics.Process]::Start($setup, '/quiet /run'); $closed = $p.WaitForExit(25000)
check 'silent install' ($closed -and $p.ExitCode -eq 0 -and (until 10 { appRunning })); Start-Sleep 2
Start-Process "$target\Uninstall.exe" '--uninstall /quiet /deletesettings'
check 'silent removal deletes everything' (until 20 { -not ((Test-Path $target) -or (Test-Path $data) -or (Test-Path $un) -or (Test-Path $start)) })
check 'no temporary files left' (until 10 { -not (Get-ChildItem $env:TEMP -Filter 'IceboundUninstall-*') })
Write-Host $(if ($script:bad) { "$script:bad failed" } else { 'all passed' }); exit $script:bad
