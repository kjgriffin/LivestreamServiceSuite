$lines = Get-Content D:\src\LivestreamServiceSuite\build-out.txt
$warn = $lines | Where-Object { $_ -match ': warning' }
Write-Host ("total warning lines: " + $warn.Count)
$warn | ForEach-Object { ($_ -split '\(')[0] } | Group-Object | Sort-Object Count -Descending | ForEach-Object { Write-Host ($_.Count.ToString() + "  " + $_.Name) }
Write-Host "--- MainWindow warnings ---"
$warn | Where-Object { $_ -match 'MainWindow' } | ForEach-Object { Write-Host $_.Trim() }
Write-Host "--- ReImport files ---"
$warn | Where-Object { $_ -match 'ReImport' } | ForEach-Object { Write-Host $_.Trim() }
Write-Host "--- summary ---"
$lines | Where-Object { $_ -match 'Warning\(s\)|Error\(s\)' } | ForEach-Object { Write-Host $_.Trim() }
