[CmdletBinding()]
param()
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$metadata = Get-ChildItem -Directory -LiteralPath "${env:ProgramFiles(x86)}\Windows Kits\10\UnionMetadata" |
    Where-Object { $_.Name -match '^10\.' } | Sort-Object { [version]$_.Name } -Descending |
    ForEach-Object { Join-Path $_.FullName 'Windows.winmd' } |
    Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (-not $metadata) { throw 'The Windows 10/11 SDK UnionMetadata Windows.winmd is required to rebuild.' }
$refs = @('System.Runtime.dll', 'System.Runtime.InteropServices.WindowsRuntime.dll',
    'System.Runtime.WindowsRuntime.dll', 'System.Drawing.dll', 'System.Web.Extensions.dll')
$refArgs = @($refs | ForEach-Object { '/r:' + (Join-Path $framework $_) })
$sources = @(Get-ChildItem -File -LiteralPath $PSScriptRoot -Filter '*.cs' | ForEach-Object FullName)
& (Join-Path $framework 'csc.exe') /nologo /optimize+ /target:exe /platform:x64 /utf8output $refArgs "/r:$metadata" ("/out:" + (Join-Path $PSScriptRoot 'WeChatCapture.exe')) $sources
if ($LASTEXITCODE -ne 0) { throw 'Capture build failed.' }
