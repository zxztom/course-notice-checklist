$ErrorActionPreference = 'Stop'
$frameworkRoot = "$env:windir\Microsoft.NET\Framework64\v4.0.30319"
$metadataRoot = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\UnionMetadata'
$metadata = Get-ChildItem -LiteralPath $metadataRoot -Directory |
    Where-Object Name -Match '^\d+\.\d+\.\d+\.\d+$' |
    Sort-Object { [Version]$_.Name } -Descending |
    ForEach-Object { Join-Path $_.FullName 'Windows.winmd' } |
    Where-Object { Test-Path -LiteralPath $_ } | Select-Object -First 1
if (!$metadata) { throw 'Windows 10/11 SDK Windows.winmd is required to rebuild.' }
$arguments = @('/nologo', '/target:exe', '/optimize+', '/codepage:65001',
    "/out:$(Join-Path $PSScriptRoot 'ToastSource.exe')", "/reference:$metadata",
    "/reference:$frameworkRoot\System.Runtime.WindowsRuntime.dll",
    '/reference:System.Windows.Forms.dll', '/reference:System.Drawing.dll', '/reference:System.Web.Extensions.dll')
foreach ($assembly in @('System.Runtime', 'System.Runtime.InteropServices.WindowsRuntime')) {
    $dll = Get-ChildItem -LiteralPath "$env:windir\Microsoft.NET\assembly\GAC_MSIL\$assembly" -Recurse -Filter "$assembly.dll" |
        Select-Object -First 1 -ExpandProperty FullName
    $arguments += "/reference:$dll"
}
& "$frameworkRoot\csc.exe" @arguments (Join-Path $PSScriptRoot 'ToastSource.cs') (Join-Path $PSScriptRoot '..\capture\GroupTitles.cs')
if ($LASTEXITCODE -ne 0) { throw "C# compiler exited $LASTEXITCODE" }
