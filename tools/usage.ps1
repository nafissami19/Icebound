# Shows how much RAM, processor and graphics Icebound uses right now. Read-only. Usage: usage.ps1 [-Seconds 20]
param([int]$Seconds = 20)
$main = Get-Process Icebound -ErrorAction SilentlyContinue | Select-Object -First 1
if (-not $main) { 'Icebound is not running.'; exit 1 }
$all = Get-CimInstance Win32_Process
# The settings window runs in a browser view. Its parts can outlive a restart of the app, so find them by their command line, then add their children.
$ids = @([int]$main.Id) + @($all | Where-Object { $_.Name -eq 'msedgewebview2.exe' -and $_.CommandLine -match 'webview-exe-name=Icebound\.exe|\\Icebound\\browser' } | ForEach-Object { [int]$_.ProcessId })
do { $n = $ids.Count; $ids = @($ids + @($all | Where-Object { $ids -contains $_.ParentProcessId } | ForEach-Object { [int]$_.ProcessId }) | Select-Object -Unique) } while ($ids.Count -gt $n)
$kind = @{}
foreach ($p in $all | Where-Object { $ids -contains $_.ProcessId }) {
  $kind[[int]$p.ProcessId] = if ($p.ProcessId -eq $main.Id) { 'Icebound.exe' } elseif ($p.CommandLine -match '--type=([\w-]+)') { $matches[1] } else { 'browser' }
}
function cpu { $h = @{}; Get-Process -Id $ids -ErrorAction SilentlyContinue | ForEach-Object { $h[$_.Id] = $_.TotalProcessorTime.TotalSeconds }; $h }
function ram { $h = @{}; Get-CimInstance Win32_PerfRawData_PerfProc_Process | Where-Object { $ids -contains $_.IDProcess } | ForEach-Object { $h[[int]$_.IDProcess] = $_.WorkingSetPrivate / 1MB }; $h }
$ramStart = ram; $cpuStart = cpu; $clock = [Diagnostics.Stopwatch]::StartNew()
$gpu = @{}; $rounds = 0; $total = 0
while ($clock.Elapsed.TotalSeconds -lt $Seconds) {
  $s = (Get-Counter '\GPU Engine(*engtype_3D)\Utilization Percentage' -ErrorAction SilentlyContinue).CounterSamples
  $rounds++
  foreach ($x in $s) { $total += $x.CookedValue; if ($x.InstanceName -match '^pid_(\d+)_' -and $ids -contains [int]$matches[1]) { $gpu[[int]$matches[1]] += $x.CookedValue } }
}
$cpuEnd = cpu; $secs = $clock.Elapsed.TotalSeconds; $ramEnd = ram; $cores = [Environment]::ProcessorCount
$vram = @{}; foreach ($x in (Get-Counter '\GPU Process Memory(*)\Dedicated Usage' -ErrorAction SilentlyContinue).CounterSamples) { if ($x.InstanceName -match '^pid_(\d+)_' -and $ids -contains [int]$matches[1]) { $vram[[int]$matches[1]] += $x.CookedValue / 1MB } }
$rows = foreach ($i in $ids | Where-Object { $cpuEnd.ContainsKey($_) }) {
  [pscustomobject]@{ Part = $kind[$i]; RamMB = [math]::Round($ramEnd[$i], 1); RamChange = [math]::Round($ramEnd[$i] - $ramStart[$i], 1)
    CpuPercent = [math]::Round(($cpuEnd[$i] - $cpuStart[$i]) / $secs / $cores * 100, 2); GpuPercent = [math]::Round($gpu[$i] / [math]::Max($rounds, 1), 1); VideoRamMB = [math]::Round($vram[$i]); ReservedMB = [math]::Round((Get-Process -Id $i).PrivateMemorySize64 / 1MB) }
}
$rows | Sort-Object RamMB -Descending | Format-Table -AutoSize | Out-String
$sum = { param($n) [math]::Round(($rows | Measure-Object $n -Sum).Sum, 1) }
$os = Get-CimInstance Win32_OperatingSystem
"TOTAL  RAM $(& $sum RamMB) MB (change $(& $sum RamChange))  CPU $(& $sum CpuPercent)% of whole PC  GPU $(& $sum GpuPercent)%  video RAM $(& $sum VideoRamMB) MB  reserved $(& $sum ReservedMB) MB"
"PC     RAM used $([math]::Round(($os.TotalVisibleMemorySize - $os.FreePhysicalMemory) / 1MB, 1)) of $([math]::Round($os.TotalVisibleMemorySize / 1MB, 1)) GB, all apps GPU $([math]::Round($total / [math]::Max($rounds, 1), 1))%, $cores threads"
"Running for $([math]::Round(((Get-Date) - $main.StartTime).TotalMinutes)) min, settings window open: $($main.MainWindowTitle -eq 'Icebound'), measured $([math]::Round($secs)) s"
