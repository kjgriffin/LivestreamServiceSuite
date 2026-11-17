$lines = Get-Content D:\src\LivestreamServiceSuite\build-out.txt
$warn = @($lines | Where-Object { $_ -match ': warning ' })
Write-Host ("total warning lines: " + $warn.Count)
Write-Host "--- by top-level project dir ---"
$warn | ForEach-Object {
    if ($_.Trim() -match 'LivestreamServiceSuite\\([^\\]+)\\') { $Matches[1] } else { '(root)' }
} | Group-Object | Sort-Object Count -Descending | ForEach-Object { Write-Host ($_.Count.ToString() + "  " + $_.Name) }
Write-Host "--- warnings in files we touched / reimport-related ---"
$warn | Where-Object { $_ -match 'ReImport|MainWindow|XenonGenerator|SlideAssembly|TrustySave|LSBImportOptions|PilotReport|LSBImportWizardUI' } | ForEach-Object { Write-Host $_.Trim() }
Write-Host "--- summary ---"
$lines | Where-Object { $_ -match 'Warning\(s\)|Error\(s\)' } | ForEach-Object { Write-Host $_.Trim() }
