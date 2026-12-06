[CmdletBinding()]
param()
$ErrorActionPreference='Stop'
$version='1.0.4370.26'
$hash='1C0DACAC84B70109B3FD42F90C53A0BA942ABC3A87590D7A4E0CCD86E4A06CF4'
$members=@('lib/net462/Microsoft.Web.WebView2.Core.dll','lib/net462/Microsoft.Web.WebView2.WinForms.dll',
    'runtimes/win-x64/native/WebView2Loader.dll','LICENSE.txt','NOTICE.txt')
if (@($members | Where-Object { -not (Test-Path -LiteralPath (Join-Path $PSScriptRoot ([IO.Path]::GetFileName($_)))) }).Count) {
    Add-Type -AssemblyName System.Net.Http
    Add-Type -AssemblyName System.IO.Compression.FileSystem
    $client=[Net.Http.HttpClient]::new()
    try {
        $url="https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg"
        $bytes=$client.GetByteArrayAsync($url).GetAwaiter().GetResult()
    } finally { $client.Dispose() }
    $sha=[Security.Cryptography.SHA256]::Create()
    try { $actual=[BitConverter]::ToString($sha.ComputeHash($bytes)).Replace('-','') } finally { $sha.Dispose() }
    if ($actual -ne $hash) { throw 'Unexpected Microsoft.Web.WebView2 package hash.' }
    $stream=[IO.MemoryStream]::new($bytes)
    $zip=[IO.Compression.ZipArchive]::new($stream,[IO.Compression.ZipArchiveMode]::Read)
    try {
        foreach($name in $members) {
            $entry=$zip.GetEntry($name)
            [IO.Compression.ZipFileExtensions]::ExtractToFile($entry,(Join-Path $PSScriptRoot $entry.Name),$true)
        }
    } finally { $zip.Dispose();$stream.Dispose() }
}
$framework=Join-Path $env:SystemRoot 'Microsoft.NET\Framework64\v4.0.30319'
$extract=Join-Path (Split-Path $PSScriptRoot -Parent) 'extension\extract.js'
$passwordLogin=Join-Path $PSScriptRoot 'password-login.js'
$icon=Join-Path (Split-Path $PSScriptRoot -Parent) 'web\icon.ico'
$argsRef=@('System.Drawing.dll','System.Windows.Forms.dll','System.Net.Http.dll','System.Web.Extensions.dll','System.Security.dll') |
    ForEach-Object { '/r:'+(Join-Path $framework $_) }
$argsWeb=@('Microsoft.Web.WebView2.Core.dll','Microsoft.Web.WebView2.WinForms.dll') |
    ForEach-Object { '/r:'+(Join-Path $PSScriptRoot $_) }
$sources=@(Get-ChildItem -File -LiteralPath $PSScriptRoot -Filter '*.cs' | ForEach-Object FullName)
& (Join-Path $framework 'csc.exe') /nologo /optimize+ /target:winexe /platform:x64 $argsRef $argsWeb "/win32icon:$icon" "/resource:$extract,extract.js" "/resource:$passwordLogin,password-login.js" ("/out:"+(Join-Path $PSScriptRoot 'StudyInbox.exe')) $sources
if($LASTEXITCODE -ne 0) { throw 'StudyInbox build failed.' }
