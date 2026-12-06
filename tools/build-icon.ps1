$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$scratch = Join-Path $root 'work'
New-Item -ItemType Directory -Path $scratch -Force | Out-Null
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$generator = Join-Path $scratch 'DrawIcon.exe'
& $compiler '/nologo' '/target:exe' '/reference:System.Drawing.dll' "/out:$generator" (Join-Path $PSScriptRoot 'DrawIcon.cs')
if ($LASTEXITCODE -ne 0) { throw 'Icon generator failed to compile.' }
& $generator (Join-Path $root 'src\web\icon.ico') (Join-Path $root 'src\web\icon.png')
if ($LASTEXITCODE -ne 0) { throw 'Icon generator failed.' }
