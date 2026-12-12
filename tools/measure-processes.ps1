param(
    [ValidateRange(1, 60)] [int] $Samples = 5,
    [ValidateRange(1, 60)] [int] $IntervalSeconds = 2,
    [int] $TrayId = 0
)
# Diagnostic snapshot of a WebDesk-owned tree. Never read command lines or session data.
$ErrorActionPreference = 'Stop'
$roots = @(Get-Process -Name DshWebDesk -ErrorAction SilentlyContinue |
    Where-Object { !$TrayId -or $_.Id -eq $TrayId })
if ($roots.Count -ne 1) { throw 'Select one running DshWebDesk.exe with -TrayId.' }
$root = $roots[0]
$measurements = @()
for ($i = 0; $i -lt $Samples; $i++) {
    if ($i) { Start-Sleep -Seconds $IntervalSeconds }
    if ($root.HasExited) { throw 'WebDesk exited during sampling.' }
    $all = @(Get-CimInstance Win32_Process -Property Name,ProcessId,ParentProcessId,CreationDate,PrivatePageCount)
    $children = @{}
    foreach ($entry in $all) { $children[[int]$entry.ParentProcessId] += @($entry) }
    $totals = [ordered]@{ Shell = 0L; Backend = 0L; WindowsMCP = 0L; McpRelay = 0L; Select = 0L; WebView2 = 0L; Other = 0L; Total = 0L }
    $seen = [System.Collections.Generic.HashSet[int]]::new()
    function Measure-Branch($entry, [string] $group) {
        if (!$seen.Add($entry.ProcessId)) { return }
        if ($entry.ParentProcessId -eq $root.Id -and $entry.Name -eq 'node.exe') { $group = 'Backend' }
        elseif ($entry.Name -eq 'DshMcpRelay.exe') { $group = 'McpRelay' }
        elseif ($entry.Name -eq 'windows-mcp.exe') { $group = 'WindowsMCP' }
        elseif ($entry.Name -eq 'DshSelect.exe') { $group = 'Select' }
        elseif ($entry.Name -eq 'msedgewebview2.exe') { $group = 'WebView2' }
        elseif ($group -in 'Shell','Backend') { $group = 'Other' }
        $bytes = [long]$entry.PrivatePageCount
        $totals[$group] += $bytes
        $totals.Total += $bytes
        foreach ($child in $children[[int]$entry.ProcessId]) {
            if ($child.CreationDate -ge $entry.CreationDate) { Measure-Branch $child $group }
        }
    }
    $tray = $all | Where-Object { $_.ProcessId -eq $root.Id }
    if (!$tray) { throw 'Tray PID unavailable.' }
    $totals.Shell = $totals.Total = [long]$tray.PrivatePageCount
    [void]$seen.Add($root.Id)
    foreach ($child in $children[$root.Id]) {
        if ($child.CreationDate -ge $tray.CreationDate) { Measure-Branch $child 'Shell' }
    }
    if (!$totals.Backend) { throw 'No managed backend. An attached terminal service has a separate tree.' }
    $measurements += [pscustomobject]$totals
}
foreach ($group in $totals.Keys) {
    $values = @($measurements | ForEach-Object { $_.$group } | Sort-Object)
    $mid = [int][Math]::Floor($Samples / 2)
    $median = ($values[$mid] + $values[$Samples - 1 - $mid]) / 2
    [pscustomobject]@{
        Component = $group
        MinMiB = [Math]::Round($values[0] / 1MB, 1)
        MedianMiB = [Math]::Round($median / 1MB, 1)
        MaxMiB = [Math]::Round($values[-1] / 1MB, 1)
    }
}
