[CmdletBinding()]
param()

$ErrorActionPreference='Stop'
$repo=Split-Path -Parent $PSScriptRoot
$study=Join-Path $repo 'src/study'
$mechanics=Join-Path $repo 'src/mechanics'
$framework=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$web=@('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll')
if(@($web | Where-Object {-not (Test-Path -LiteralPath (Join-Path $study $_))}).Count){
    & (Join-Path $study 'build.ps1')
    if($LASTEXITCODE -ne 0){exit $LASTEXITCODE}
}
$refs=@('System.Drawing.dll','System.Windows.Forms.dll','System.Web.Extensions.dll') | ForEach-Object {'/r:'+(Join-Path $framework $_)}
$webRefs=$web | ForEach-Object {'/r:'+(Join-Path $study $_)}
$icon=Join-Path $repo 'src/web/icon.ico'
$exe=Join-Path $mechanics '课讯清单-力学联动.exe'
& (Join-Path $framework 'csc.exe') /nologo /optimize+ /target:winexe /platform:x64 /codepage:65001 $refs $webRefs "/win32icon:$icon" "/out:$exe" (Join-Path $mechanics 'MechanicsWindow.cs') (Join-Path $mechanics 'ChatEcnuDialogs.cs')
if($LASTEXITCODE -ne 0){throw 'Mechanics bridge build failed.'}
