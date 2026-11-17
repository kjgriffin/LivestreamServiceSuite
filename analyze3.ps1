$lines = Get-Content D:\src\LivestreamServiceSuite\build-out.txt
$warn = @($lines | Where-Object { $_ -match ': warning ' })
# unique by (file, line, code)
$uniq = $warn | ForEach-Object {
    if ($_ -match '([A-Z][A-Za-z0-9_.]+\\[^\\:]+\.cs)\((\d+),(\d+)\): warning (\w+)') {
        [PSCustomObject]@{ File=$Matches[1]; Line=$Matches[3]; Code=$Matches[4] }
    }
} | Group-Object File,Line,Code | ForEach-Object { $_.Name }
Write-Host ("UNIQUE file warnings: " + $uniq.Count)
Write-Host "--- LutheRun ---"
$uniq | Where-Object { $_ -match 'LutheRun' }
Write-Host "--- SlideCreater (file-level) ---"
$uniq | Where-Object { $_ -match 'SlideCreater\\' }
Write-Host "--- Xenon ---"
$uniq | Where-Object { $_ -match 'Xenon\\' }
Write-Host "--- any ReImport dir files ---"
$uniq | Where-Object { $_ -match 'ReImport' }
