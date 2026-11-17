$files = Get-ChildItem D:\src\LivestreamServiceSuite\LutheRunTests -Recurse -Filter *.cs
$grand = 0
$details = @()
foreach ($f in $files) {
    $lines = Get-Content $f.FullName
    $methods = 0          # [TestMethod] count
    $methodsWithDR = 0    # [TestMethod] that have >=1 [DataRow]
    $datarows = 0         # total [DataRow( count
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '\[TestMethod\]') {
            $methods++
            # look ahead for [DataRow before the next [TestMethod] or end
            $hasDR = $false
            for ($j = $i + 1; $j -lt $lines.Count; $j++) {
                if ($lines[$j] -match '\[TestMethod\]') { break }
                if ($lines[$j] -match '\[DataRow\(') { $hasDR = $true; $datarows++ ; break }
                # also count any extra DataRows in this method block
            }
            # count ALL datarows in this method's block (attribute region)
            if ($hasDR) { $methodsWithDR++ }
        }
    }
    # recount datarows accurately in method attribute blocks
    # simpler: total datarows in file
    $drTotal = @($lines | Where-Object { $_ -match '\[DataRow\(' }).Count
    $runs = ($methods - $methodsWithDR) * 1 + $drTotal
    $grand += $runs
    $details += [PSCustomObject]@{ Name=$f.Name; Methods=$methods; WithDR=$methodsWithDR; DR=$drTotal; Runs=$runs }
}
$details | Where-Object { $_.Runs -gt 0 } | Sort-Object Name | ForEach-Object {
    Write-Host ('{0,-40} methods={1,-3} withDR={2,-3} DR={3,-3} runs={4}' -f $_.Name, $_.Methods, $_.WithDR, $_.DR, $_.Runs)
}
Write-Host ('GRAND TOTAL runs: ' + $grand)
