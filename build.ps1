param([string]$OutputPath = (Join-Path $PSScriptRoot 'MusicMiniPlayer.exe'))

$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET/Framework64/v4.0.30319'
$wpf = Join-Path $framework 'WPF'
$metadata = Join-Path $env:WINDIR 'System32/WinMetadata'
$source = Join-Path $PSScriptRoot 'src'
$output = [IO.Path]::GetFullPath($OutputPath)
$references = @(
    (Join-Path $wpf 'WindowsBase.dll')
    (Join-Path $wpf 'PresentationCore.dll')
    (Join-Path $wpf 'PresentationFramework.dll')
    (Join-Path $wpf 'UIAutomationClient.dll')
    (Join-Path $wpf 'UIAutomationTypes.dll')
    (Join-Path $framework 'Accessibility.dll')
    (Join-Path $framework 'System.Xaml.dll')
    (Join-Path $framework 'System.Runtime.dll')
    (Join-Path $framework 'System.ObjectModel.dll')
    (Join-Path $framework 'System.Runtime.WindowsRuntime.dll')
    (Join-Path $framework 'System.Runtime.InteropServices.WindowsRuntime.dll')
    (Join-Path $framework 'System.Drawing.dll')
    (Join-Path $framework 'System.Web.Extensions.dll')
    (Join-Path $framework 'System.Windows.Forms.dll')
    (Join-Path $metadata 'Windows.Foundation.winmd')
    (Join-Path $metadata 'Windows.Media.winmd')
    (Join-Path $metadata 'Windows.Storage.winmd')
)
$arguments = @(
    '/nologo', '/utf8output', '/target:winexe', '/optimize+', '/platform:x64', '/codepage:65001'
    "/out:$output"
    "/win32icon:$source/MusicMiniPlayer.ico"
    "/win32manifest:$source/app.manifest"
    "/resource:$source/Player.xaml,Player.xaml"
)
$arguments += $references | ForEach-Object { "/reference:$_" }
$arguments += Get-ChildItem -LiteralPath $source -Filter '*.cs' | ForEach-Object FullName
[Console]::OutputEncoding = [System.Text.Encoding]::UTF8
# WPF pack URIs resolve fonts and icons from the assembly's .g.resources.
$assetBundle = [IO.Path]::GetTempFileName()
try {
    $writer = [System.Resources.ResourceWriter]::new($assetBundle)
    try {
        foreach ($folder in 'Fonts', 'Island') {
            $files = Get-ChildItem -LiteralPath (Join-Path $source "Assets/$folder") -File
            foreach ($file in $files) {
                $name = "assets/$folder/$($file.Name)".ToLowerInvariant()
                $writer.AddResource($name, [IO.File]::OpenRead($file.FullName), $true)
            }
        }
    } finally { $writer.Dispose() }

    $assemblyName = [IO.Path]::GetFileNameWithoutExtension($output)
    $arguments += "/resource:$assetBundle,$assemblyName.g.resources"
    & (Join-Path $framework 'csc.exe') @arguments
    if ($LASTEXITCODE -ne 0) { throw 'Could not compile MusicMiniPlayer.' }
} finally { Remove-Item -LiteralPath $assetBundle }
Write-Output $output
