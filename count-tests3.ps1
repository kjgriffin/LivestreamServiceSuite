$files = Get-ChildItem D:\src\LivestreamServiceSuite\LutheRunTests -Recurse -Filter *.cs
$grand = 0
$details = @()
foreach ($f in $files) {
    $lines = @()
    $methodIdx = @()
    for ($i = 0; $i -lt $f.ReadLines().Count; $i++) { $lines += 1 }  # placeholder to get count
}
# do it properly with ReadLines materialized
$files | ForEach-Object {
    $lines = @($_.ReadLines())
    $methodStarts = @()
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '\[TestMethod\]') { $methodStarts += $i }
    }
    $methods = $methodStarts.Count
    $withDR = 0
    $drTotal = 0
    for ($k = 0; $k -lt $methods; $k++) {
        $start = $methodStarts[$k]
        $end = if ($k + 1 -lt $methods) { $methodStarts[$k + 1] } else { $lines.Count }
        $blockDR = 0
        for ($i = $start; $i -lt $end; $i++) {
            if ($lines[$i] -match '\[DataRow\(') { $blockDR++ }
        }
        # a method with DataRows: only the attribute lines count; stop scanning at the method signature to avoid counting DataRows of the NEXT method (already handled by end bound)
        if ($blockDR -gt 0) { $withDR++; $drTotal += $blockDR }
    }
    $runs = ($methods - $withDR) + $drTotal
    if ($runs -gt 0) {
        Write-Host ('{0,-42} methods={1,-3} withDR={2,-3} DR={3,-3} runs={4}' -f $_.Name, $methods, $withDR, $drTotal, $runs)
        $script:grand += $runs
    }
}
Write-Host ('GRAND TOTAL runs: ' + $script:grand)
