param([string]$Root = "")
if (-not $Root) { $Root = (Join-Path (Split-Path -Parent $PSScriptRoot) 'src') }

$langText = [System.IO.File]::ReadAllText((Join-Path $Root "Lang.cs"))
$en = @{}
foreach ($m in [regex]::Matches($langText, '\{\s*"((?:[^"\\]|\\.)*)"\s*,\s*"((?:[^"\\]|\\.)*)"\s*\},')) {
  $en[$m.Groups[1].Value] = $m.Groups[2].Value
}
$tablesText = [System.IO.File]::ReadAllText((Join-Path $Root "LangTables.cs"))
$have = @{}
foreach ($m in [regex]::Matches($tablesText, 'Add\(d, "((?:[^"\\]|\\.)*)"')) {
  $have[$m.Groups[1].Value] = 1
}
# AddStartup 里的键数组不算 Add(d, ...) 字面量，单独收进来
$sm = [regex]::Match($tablesText, 'string\[\] k = new string\[\]\s*\{(?<body>[\s\S]*?)\};')
if ($sm.Success) {
  foreach ($m in [regex]::Matches($sm.Groups['body'].Value, '"((?:[^"\\]|\\.)*)"')) {
    $have[$m.Groups[1].Value] = 1
  }
}
"En keys = " + $en.Count
"translated keys = " + $have.Count
$missing = @()
foreach ($k in $en.Keys) { if (-not $have.ContainsKey($k)) { $missing += $k } }
"missing = " + $missing.Count
$sb = New-Object System.Text.StringBuilder
foreach ($k in ($missing | Sort-Object)) {
  [void]$sb.AppendLine(($k -replace "`r?`n", "\\n") + " >>> " + ($en[$k] -replace "`r?`n", "\\n"))
}
[System.IO.File]::WriteAllText((Join-Path (Split-Path -Parent $PSScriptRoot) 'shots\missing_keys.txt'), $sb.ToString(), (New-Object System.Text.UTF8Encoding($false)))
