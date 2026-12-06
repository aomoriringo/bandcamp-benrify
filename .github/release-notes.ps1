# リリースページの「変更点」を作る: 前のタグからこのタグまでのコミットの見出しを古い順に並べる (バージョンを上げただけのコミットは除く)。
# release.yml から呼ぶ。手元で確かめるとき: pwsh -File .github/release-notes.ps1 -Tag v0.6.1
param([Parameter(Mandatory)][string]$Tag)

[Console]::OutputEncoding = [Text.Encoding]::UTF8 # git の出力 (UTF-8) の日本語が化けないように

$prev = git describe --tags --abbrev=0 "$Tag^" 2>$null
$range = if ($prev) { "$prev..$Tag" } else { $Tag }
$subjects = @(git log $range --no-merges --reverse --format=%s | Where-Object { $_ -notmatch '^v\d+\.\d+\.\d+$' })

"## 変更点"
""
if ($subjects.Count -gt 0) {
    $subjects | ForEach-Object { "- $_" }
} else {
    "- 細かな修正"
}
