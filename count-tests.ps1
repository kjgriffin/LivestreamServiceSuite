$files = Get-ChildItem D:\src\LivestreamServiceSuite\LutheRunTests\ReImport\*.cs
$total = 0
foreach ($f in $files) {
    $tm = @(Select-String -Path $f.FullName -Pattern '\[TestMethod\]').Count
    $dr = @(Select-String -Path $f.FullName -Pattern '\[DataRow\(').Count
    $runs = $tm + $dr
    $total += $runs
    Write-Host ('{0,-40} TestMethod={1,-3} DataRow={2,-3} runs={3}' -f $f.Name, $tm, $dr, $runs)
}
Write-Host ('ReImport total: ' + $total)
# other test dirs
$others = Get-ChildItem D:\src\LivestreamServiceSuite\LutheRunTests -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '\\ReImport\\' }
$ot = 0
foreach ($f in $others) {
    $tm = @(Select-String -Path $f.FullName -Pattern '\[TestMethod\]').Count
    $dr = @(Select-String -Path $f.FullName -Pattern '\[DataRow\(').Count
    if ($tm -gt 0 -or $dr -gt 0) { $ot += ($tm + $dr); Write-Host ('OTHER {0,-40} runs={1}' -f $f.Name, ($tm + $dr)) }
}
Write-Host ('Others total: ' + $ot)
Write-Host ('GRAND TOTAL: ' + ($total + $ot))
