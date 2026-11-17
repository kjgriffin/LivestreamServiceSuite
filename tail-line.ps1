param([int]$LineNo)
$lines = Get-Content D:\src\LivestreamServiceSuite\handoff.md
$l = $lines[$LineNo - 1]
Write-Host ("len=" + $l.Length)
Write-Host $l.Substring([Math]::Max(0, $l.Length - 900))
