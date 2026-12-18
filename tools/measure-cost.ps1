# Measure Tired's AI Monitor's own CPU, GPU and memory over a window, from outside the app (Windows counters).
# usage: powershell -File measure-cost.ps1 [-Seconds 30] [-Label idle]
param([int]$Seconds = 30, [string]$Label = "")
$p = Get-Process TiredsAIMonitor -ErrorAction Stop | Select-Object -First 1
$cores = [Environment]::ProcessorCount
$cpu0 = $p.TotalProcessorTime.TotalMilliseconds
$t0 = Get-Date
$gpuSamples = @(); $memSamples = @()
for ($i = 0; $i -lt $Seconds; $i += 2) {
    $inst = (Get-Counter -ListSet "GPU Engine").PathsWithInstances | Where-Object { $_ -like "*pid_$($p.Id)_*engtype_3D)\Utilization Percentage" }
    $g = 0
    if ($inst) { $g = ((Get-Counter -Counter $inst -SampleInterval 1 -MaxSamples 1).CounterSamples | Measure-Object CookedValue -Sum).Sum }
    $gpuSamples += $g
    $p.Refresh(); $memSamples += $p.WorkingSet64 / 1MB
    Start-Sleep -Milliseconds 900
}
$p.Refresh()
$wall = ((Get-Date) - $t0).TotalMilliseconds
$cpu = ($p.TotalProcessorTime.TotalMilliseconds - $cpu0) / $wall / $cores * 100
"{0,-10} CPU {1:0.00}% of the PC (avg over {2:0} s)   GPU 3D {3:0.00}% avg, {4:0.00}% max   memory {5:0} MB avg, {6:0} MB max" -f `
    $Label, $cpu, ($wall / 1000), ($gpuSamples | Measure-Object -Average).Average, ($gpuSamples | Measure-Object -Maximum).Maximum,
    ($memSamples | Measure-Object -Average).Average, ($memSamples | Measure-Object -Maximum).Maximum
