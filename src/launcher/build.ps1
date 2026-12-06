$ErrorActionPreference = 'Stop'
$compiler = Join-Path $env:windir 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
$app = Split-Path -Parent $PSScriptRoot
$output = Join-Path $app '课讯清单.exe'
$icon = Join-Path $app 'web\icon.ico'
& $compiler '/nologo' '/target:winexe' '/optimize+' '/codepage:65001' "/win32icon:$icon" "/out:$output" '/reference:System.Windows.Forms.dll' '/reference:System.Drawing.dll' '/reference:System.Web.Extensions.dll' (Join-Path $PSScriptRoot 'Launcher.cs') (Join-Path $PSScriptRoot 'ReminderPopup.cs')
if ($LASTEXITCODE -ne 0) { throw "C# compiler exited $LASTEXITCODE" }
