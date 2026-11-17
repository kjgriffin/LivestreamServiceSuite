# Count test methods per class in the test project (methods with [TestMethod] or [DataRow] above),
# and reconcile against the 358 runs in test-detail.txt.
$files = Get-ChildItem D:\src\LivestreamServiceSuite\LutheRunTests -Recurse -Filter *.cs | Where-Object { $_.FullName -notmatch '\\(bin|obj)\\' }
$total = 0
foreach ($f in $files) {
    $lines = Get-Content $f.FullName
    $n = 0
    for ($i = 0; $i -lt $lines.Count; $i++) {
        if ($lines[$i] -match '^\s*public (async )?(void|Task) \w+\(') {
            # look back up to 6 lines for a [TestMethod] or [DataRow] (excluding [ClassInitialize]/[ClassCleanup]/[TestInitialize] etc.)
            $attr = $false
            $lo = [Math]::Max(0, $i - 6)
            for ($j = $i - 1; $j -ge $lo; $j--) {
                if ($lines[$j] -match '^\s*$') { continue }
                if ($lines[$j] -match 'TestMethod') { $attr = $true }
                elseif ($lines[$j] -match 'DataRow') { $attr = $true }
                else { break }
            }
            if ($attr) { $n++ }
        }
    }
    if ($n -gt 0) { $total += $n; Write-Host ($f.Name + " : " + $n) }
}
Write-Host ("TOTAL test methods: " + $total)
