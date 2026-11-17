$lines = Get-Content D:\src\LivestreamServiceSuite\build-out.txt
$warn = @($lines | Where-Object { $_ -match ': warning ' })
$uniq = $warn | ForEach-Object {
    $t = $_.Trim()
    if ($t -match '^(.*?\.cs)\((\d+),(\d+)\): warning (\w+)') { $Matches[1] + '|' + $Matches[2] + '|' + $Matches[4] }
    elseif ($t -match '^(.*?\.csproj)\s*: warning (\w+)') { $Matches[1] + '|proj|' + $Matches[2] }
    elseif ($t -match '^CSC : warning (\w+)') { 'CSC|' + $Matches[1] }
    else { 'OTHER|' + $t.Substring(0, [Math]::Min(60, $t.Length)) }
} | Sort-Object -Unique
Write-Host ("UNIQUE warnings: " + $uniq.Count)
Write-Host "--- Xenon project ---"
$uniq | Where-Object { $_ -match '\\Xenon\\' }
Write-Host "--- LutheRun project ---"
$uniq | Where-Object { $_ -match '\\LutheRun\\' }
Write-Host "--- project-level (csproj/CSC) ---"
$uniq | Where-Object { $_ -match 'proj\||CSC\||OTHER' }
