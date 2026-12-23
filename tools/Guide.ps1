#requires -Version 7.0
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$html = (ConvertFrom-Markdown -Path (Join-Path $root 'README.md')).Html
$html = $html -replace '<h1 .*?</h1>', ''
$links = foreach ($heading in [regex]::Matches($html, '<h2 id="([^"]+)">([^<]+)</h2>')) {
    $id = $heading.Groups[1].Value
    $title = $heading.Groups[2].Value
    $slug = [Uri]::EscapeDataString(($title.ToLowerInvariant() -replace '[^\p{L}\d -]', '' -replace ' ', '-'))
    $html = $html.Replace('href="#' + $slug + '"', 'href="#' + $id + '"')
    '<a href="#' + $id + '">' + $title + '</a>'
}
$html = $html -replace '<table>', '<div class="table"><table>' -replace '</table>', '</table></div>'
$html = $html -replace '<a href="https://', '<a rel="noopener noreferrer" target="_blank" href="https://'
$html = $html -replace '<p><strong>Как проверить ответ.</strong>', '<details><summary>Как проверить ответ</summary><p>' -replace 'в неё не попадают.</p>', 'в неё не попадают.</p></details>'
$ico = [IO.File]::ReadAllBytes((Join-Path $root 'src/Focus.ico'))
$entry = 6+16*([BitConverter]::ToUInt16($ico,4)-1)
$logo = [Convert]::ToBase64String($ico,[BitConverter]::ToInt32($ico,$entry+12),[BitConverter]::ToInt32($ico,$entry+8))
$page = @"
<!doctype html>
<html lang="ru"><head>
<meta charset="utf-8"><meta name="viewport" content="width=device-width, initial-scale=1">
<meta name="referrer" content="no-referrer">
<meta http-equiv="Content-Security-Policy" content="default-src 'none'; img-src data:; style-src 'unsafe-inline'; base-uri 'none'; form-action 'none'">
<title>Фокус · Инструкция</title>
<link rel="icon" href="data:image/png;base64,$logo">
<style>
*{box-sizing:border-box}html{scroll-padding-top:22px;color-scheme:dark}
body{margin:0;background:#111720;color:#d4dfeb;font:16px/1.65 'Segoe UI',sans-serif}
.layout{display:grid;grid-template-columns:244px minmax(0,1fr);gap:clamp(28px,5vw,76px);max-width:1170px;padding:38px 28px 80px;margin:auto}
aside{position:sticky;top:24px;align-self:start;max-height:calc(100vh - 48px);overflow:auto}
.brand{display:flex;align-items:center;gap:12px;font-size:24px;font-weight:650;color:white;text-decoration:none}
img{width:42px;height:42px}nav{margin:26px 0;display:grid;gap:3px}
nav a{font-size:15px;line-height:1.35;color:#bfd0de;text-decoration:none;padding:9px 10px;border-radius:8px}
nav a:hover,nav a:focus-visible{background:#1d3539;color:#80f0d7}
h1,h2,h3{line-height:1.25;color:#f5f8fe;letter-spacing:-.02em}h1{font-size:clamp(32px,5vw,44px);margin:0 0 22px}
h2{font-size:26px;border-top:1px solid #354354;margin:40px 0 18px;padding-top:30px}
h2:target,h3:target{color:#7aebd2}h3{font-size:20px;margin-top:30px}a{color:#76e5cc;text-underline-offset:3px}a:hover{color:white}
li{padding-left:6px;margin:.6em 0}li::marker{font-weight:bold;color:#6debcc}ul,ol{padding-left:24px}strong{color:#f3f6fb}
code{font: .9em Consolas,monospace;color:#abefdc;background:#21323e;border-radius:5px;padding:2px 5px}
details{border:1px solid #375957;background:#192d33;padding:12px 18px;border-radius:12px}
summary{cursor:pointer;color:#81ebd4;font-weight:600}details p{margin-bottom:4px}
main{overflow-wrap:anywhere;min-width:0}.table{overflow-x:auto;border:1px solid #354354;border-radius:12px}
table{width:100%;border-collapse:collapse;font-size:15px}th,td{text-align:left;padding:13px 15px;vertical-align:top}
th{background:#22313e;color:#eff8ff}td{border-top:1px solid #354354}tr:nth-child(even){background:#17202b}td:first-child{min-width:122px}
@media(max-width:850px){.layout{display:block;padding:18px}aside{position:static;max-height:none}nav{display:flex;overflow:auto;white-space:nowrap;margin:14px 0 20px}nav a{background:#1d2b37}table{min-width:520px}}
@media print{aside{display:none}.layout{display:block;padding:0}*{color:black!important;background:white!important}h2,h3{break-after:avoid}tr{break-inside:avoid}}
</style></head>
<body id="top"><div class="layout">
<aside><a class="brand" href="#top"><img alt="" src="data:image/png;base64,$logo">Фокус</a>
<nav aria-label="Разделы инструкции">$($links -join [Environment]::NewLine)</nav></aside>
<main><h1>Инструкция</h1>
$html
<a href="#top">↑ К началу</a>
</main></div></body></html>
"@
foreach ($link in [regex]::Matches($page,'href="#([^"]+)"')) {
    if (!$page.Contains('id="' + $link.Groups[1].Value + '"')) { throw "Missing destination $link" }
}
[IO.File]::WriteAllText((Join-Path $root 'Guide.html'), $page, [Text.UTF8Encoding]::new($false))
