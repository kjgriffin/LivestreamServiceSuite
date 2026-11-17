param([string]$Bin = "D:\src\LivestreamServiceSuite\LutheRunTests")
$out = & dotnet test $Bin\LutheRunTests.csproj --no-build --nologo --logger "console;verbosity=detailed" 2>&1
$out | Out-File D:\src\LivestreamServiceSuite\test-detail.txt -Encoding utf8
# count per class: lines like "  Passed ClassName.MethodName (...)"
$lines = $out | Where-Object { $_ -match '^\s+(Passed|Failed|Skipped)\s+(\S+)\.' }
$lines | ForEach-Object {
    if ($_ -match '^\s+(Passed|Failed|Skipped)\s+((?:\w+\.)+?)\.\w+') { $Matches[2] }
} | Group-Object | Sort-Object Count -Descending | ForEach-Object { Write-Host ($_.Count.ToString() + "  " + $_.Name) }
Write-Host "--- status summary ---"
$summary = $out | Where-Object { $_ -match 'Passed!|Failed!|Passed:|Failed:|Total:' }
$summary | ForEach-Object { Write-Host $_.Trim() }
