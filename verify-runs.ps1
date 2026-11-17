$lines = Get-Content D:\src\LivestreamServiceSuite\test-detail.txt
$passed = @($lines | Where-Object { $_ -match '^\s+Passed\s+\S' })
Write-Host ("Passed lines: " + $passed.Count)
$names = $passed | ForEach-Object { ($_ -split '\s+')[2] }
Write-Host ("distinct names: " + ($names | Select-Object -Unique).Count)
$dupes = $names | Group-Object | Where-Object { $_.Count -gt 1 } | Sort-Object Count -Descending
Write-Host ("names with >1 run (DataRow expansions): " + $dupes.Count)
$dupes | Select-Object -First 40 | ForEach-Object { Write-Host ('  ' + $_.Count + " x " + $_.Name) }
Write-Host "--- the 10 new tests (should each appear once) ---"
$newTests = 'PilotPresetError_Exempted_GatePasses','PilotInvalidDriveSpeed_NotExempt_StillBlocks','IsExemptPilotPresetError_ThreeCCUConfigErrors_ReturnTrue','IsExemptPilotPresetError_OtherPilotDiagnostics_ReturnFalse','IsExemptPilotPresetError_WrongGenerator_ReturnFalse','IsExemptPilotPresetError_NullSafe_ReturnFalse','GateBlocked_ConfirmOverrideAccepts_AppliedGateOverridden_WriteAndSnapshotRan','GateBlocked_ConfirmOverrideDeclined_AbortedCompileGate_NoWrite','GateBlocked_ConfirmOverrideThrows_TreatedAsDeclined_NoThrow','GatePasses_ConfirmOverrideNotConsulted_PlainApplied'
foreach ($n in $newTests) {
    $hits = @($names | Where-Object { $_ -eq $n }).Count
    Write-Host ('  ' + $hits + " x " + $n)
}
