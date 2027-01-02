# Scorecard of the look verdicts: how well the app predicted planets it had not been judged on before.
# Reads LookVerdicts.log and LookNotes.log, writes tools\LookHarness\out\scorecard.md (not committed: personal exploration data).
# A batch is one local calendar day. Each planet counts once, at its first verdict; later verdicts on it are left out.
param([string]$Data = "$PSScriptRoot\..\src\EliteBioRadar\bin\Release\net10.0-windows\BioRadar-App", [int]$Batches = 10)
$ErrorActionPreference = "Stop"
function Get-Day($stamp) { [DateTimeOffset]::Parse($stamp, [Globalization.CultureInfo]::InvariantCulture).ToLocalTime().ToString("yyyy-MM-dd") }

$seen = @{}
$rows = foreach ($line in [IO.File]::ReadAllLines("$Data\LookVerdicts.log")) {
    $f = $line -split "`t"
    if ($f.Count -lt 4 -or $seen.ContainsKey($f[1])) { continue }
    $seen[$f[1]] = $true
    [pscustomobject]@{ Day = Get-Day $f[0]; Body = $f[1]; Type = $f[2]; Verdict = $f[3] }
}

# Tags are logged cumulatively, so the last line for a planet on a day holds them all.
$tags = @{}
foreach ($line in [IO.File]::ReadAllLines("$Data\LookNotes.log")) {
    $f = $line -split "`t"
    if ($f.Count -ge 4 -and $f[2] -eq "TAGS") { $tags["$(Get-Day $f[0])|$($f[1])"] = $f[3] -split ",\s*" }
}

function Get-Counts($set) {
    $n = @($set).Count
    $r = @($set | Where-Object Verdict -eq "RIGHT").Count
    $c = @($set | Where-Object Verdict -eq "CLOSE").Count
    $pct = if ($n) { "$([Math]::Round(100.0 * ($r + $c) / $n))%" } else { "-" }
    "$n | $r | $c | $($n - $r - $c) | $pct"
}

$days = @($rows | Group-Object Day | Sort-Object Name)
$last = $days[-1]
$before = @($days | Select-Object -SkipLast 1 | Select-Object -Last 5 | ForEach-Object Group)

$out = @("# Planet look scorecard", "", "New planets only. A batch is one day. Last batch: $($last.Name).", "")
$out += "## By batch", "", "| Batch | Planets | Right | Close | Wrong | Right or close |", "|---|---|---|---|---|---|"
foreach ($d in ($days | Select-Object -Last $Batches)) { $out += "| $($d.Name) | $(Get-Counts $d.Group) |" }
$out += "| All time | $(Get-Counts $rows) |"

$out += "", "## By planet type", "", "Last batch and the five batches before it, worst of the earlier ones first.", ""
$out += "| Type | Last: planets | Right | Close | Wrong | Right or close | Before: planets | Right or close |", "|---|---|---|---|---|---|---|---|"
$types = @(@($last.Group) + $before | ForEach-Object Type | Sort-Object -Unique)
$table = foreach ($t in $types) {
    $now = @($last.Group | Where-Object Type -eq $t)
    $old = @($before | Where-Object Type -eq $t)
    $oldGood = @($old | Where-Object Verdict -ne "WRONG").Count
    $oldPct = if ($old.Count) { [Math]::Round(100.0 * $oldGood / $old.Count) } else { $null }
    [pscustomobject]@{ Sort = if ($null -eq $oldPct) { 101 } else { $oldPct }
        Row = "| $t | $(Get-Counts $now) | $($old.Count) | $(if ($null -eq $oldPct) { '-' } else { "$oldPct%" }) |" }
}
$out += @($table | Sort-Object Sort | ForEach-Object Row)

$out += "", "## What was off", "", "Share of planets carrying each tag.", "", "| Tag | Last batch | Five before |", "|---|---|---|"
function Get-TagShare($set) {
    $h = @{}
    foreach ($row in $set) { foreach ($t in @($tags["$($row.Day)|$($row.Body)"] | Where-Object { $_ } | Sort-Object -Unique)) { $h[$t] = 1 + $h[$t] } }
    $h
}
$a = Get-TagShare $last.Group
$b = Get-TagShare $before
$na = @($last.Group).Count
$nb = [Math]::Max(1, $before.Count)
foreach ($t in (@($a.Keys) + @($b.Keys) | Sort-Object -Unique | Sort-Object { -([double]$a[$_] / $na + [double]$b[$_] / $nb) })) {
    $out += "| $t | $([Math]::Round(100.0 * $a[$t] / $na))% | $([Math]::Round(100.0 * $b[$t] / $nb))% |"
}

$dir = "$PSScriptRoot\LookHarness\out"
New-Item -ItemType Directory -Force $dir | Out-Null
$out | Set-Content "$dir\scorecard.md" -Encoding utf8
$out
