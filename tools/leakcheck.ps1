param([switch]$History)
# 泄漏自检：确认版本库里没有本机绝对路径、令牌、机器名这类不该公开的东西。
# 推送 GitHub 之前必须跑一遍：pwsh -File tools\leakcheck.ps1
# 连历史一起查：pwsh -File tools\leakcheck.ps1 -History
$ErrorActionPreference = 'Stop'

$git = (Get-Command git.exe -ErrorAction SilentlyContinue).Source
if (-not $git) { $git = Join-Path $env:ProgramFiles 'Git\cmd\git.exe' }
if (-not (Test-Path $git)) { throw 'git not found' }

Push-Location (Split-Path -Parent $PSScriptRoot)
try {
    # 关键词：本机特有的目录名与令牌前缀
    $keys = @(('doub' + 'ao00'), ('AI' + ' ' + 'collections'), ('WIN-' + '2025' + '0305TVG'), 'ghp_', 'github_pat_', 'PRIVATE KEY', 'AKIA')  # leakcheck:ignore 关键词表
    # 正则：盘符加用户目录、项目目录这类绝对路径（注意正则里 \\ 表示一个字面反斜杠）
    $rx = @('[A-Za-z]:\\Users\\', '[A-Za-z]:\\Projects', ('[A-Za-z]:\\' + 'doub' + 'ao'), ('[A-Za-z]:\\AI' + ' '))  # leakcheck:ignore 模式表
    $skip = '\.(png|jpg|jpeg|gif|ico|exe|dll|zip|7z)$'
    # 文档里的通用占位写法，不是本机路径
    $allow = @('Users\用户名', 'Users\<', 'Users\ADMINI~', 'Users\USERNA~')

    $hits = New-Object System.Collections.ArrayList

    function Check($label, $text) {
        if ($label -match '(^|/)tools/leakcheck\.ps1$') { return }
        $lines = $text -split "`n"
        for ($i = 0; $i -lt $lines.Length; $i++) {
            $ln = $lines[$i]
            if ($ln.IndexOf('leakcheck:ignore', [StringComparison]::Ordinal) -ge 0) { continue }
            for ($k = 0; $k -lt $keys.Count; $k++) {
                if ($ln.IndexOf($keys[$k], [StringComparison]::OrdinalIgnoreCase) -ge 0) {
                    $hits.Add($label + ':' + ($i + 1) + '  key=' + $keys[$k]) | Out-Null
                }
            }
            for ($r = 0; $r -lt $rx.Count; $r++) {
                if ($ln -match $rx[$r]) {
                    $ok = $false
                    for ($a = 0; $a -lt $allow.Count; $a++) {
                        if ($ln.IndexOf($allow[$a], [StringComparison]::OrdinalIgnoreCase) -ge 0) { $ok = $true; break }
                    }
                    if (-not $ok) {
                        $hits.Add($label + ':' + ($i + 1) + '  regex=' + $rx[$r]) | Out-Null
                    }
                }
            }
        }
    }

    if ($History) {
        $seen = @{}
        foreach ($line in (& $git rev-list --objects --all)) {
            if ($line -notmatch '^([0-9a-f]{40})\s*(.*)$') { continue }
            $sha = $matches[1]
            $path = $matches[2]
            if ($path -match $skip) { continue }
            if ($seen.ContainsKey($sha)) { continue }
            $seen[$sha] = 1
            Check ('HIST/' + $path) ((& $git cat-file -p $sha) -join "`n")
        }
        Write-Output ('scanned blobs: ' + $seen.Count)
    }
    else {
        $n = 0
        foreach ($f in (& $git ls-tree -r --name-only HEAD)) {
            if ($f -match $skip) { continue }
            $n++
            Check $f ((& $git show ('HEAD:' + $f)) -join "`n")
        }
        Write-Output ('scanned files: ' + $n)
    }

    if ($hits.Count -eq 0) {
        Write-Output 'CLEAN'
        exit 0
    }
    $hits | Sort-Object -Unique | ForEach-Object { Write-Output ('  ' + $_) }
    Write-Output ('FOUND ' + $hits.Count + ' hits')
    exit 1
}
finally { Pop-Location }