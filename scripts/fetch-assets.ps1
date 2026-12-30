# fetch-assets.ps1 -- 从 config.json 的 sourceUrl 镜像拉取素材到 scenery 目录
# 用法: powershell -ExecutionPolicy Bypass -File scripts\fetch-assets.ps1 -Names demo.mp4,background.jpg
# config.json 里 sourceUrl 留空时脚本直接退出（默认不联网）
param([Parameter(Mandatory=$true)][string[]]$Names)

$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$cfgPath = Join-Path $root 'config.json'
if (-not (Test-Path $cfgPath)) { Write-Output 'config.json not found - copy config.sample.json first'; exit 1 }

$cfg = Get-Content $cfgPath -Raw -Encoding UTF8 | ConvertFrom-Json
if (-not $cfg.sourceUrl) { Write-Output 'sourceUrl is empty - nothing to do'; exit 0 }

$dst = Join-Path $root 'scenery'
New-Item -ItemType Directory -Force -Path $dst | Out-Null
foreach ($n in $Names) {
  $url = $cfg.sourceUrl.TrimEnd('/') + '/' + $n
  $out = Join-Path $dst $n
  Invoke-WebRequest -Uri $url -OutFile $out -UseBasicParsing
  Write-Output ("OK " + $n)
}
