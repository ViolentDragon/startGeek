param([string]$OutDir = (Split-Path $PSScriptRoot -Parent))
$ErrorActionPreference = 'Stop'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path -LiteralPath $framework)) { $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
[void][IO.Directory]::CreateDirectory($OutDir)
$target = Join-Path $OutDir 'Qige.exe'
$refs = @('WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','System.Xaml.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll','Microsoft.CSharp.dll')
$arguments = @('/nologo','/target:winexe','/optimize+','/platform:anycpu','/codepage:65001',"/out:$target","/resource:$PSScriptRoot\StarTide.jpg,StarTide.jpg","/win32icon:$PSScriptRoot\Qige.ico","/win32manifest:$PSScriptRoot\app.manifest")
foreach ($ref in $refs) { $arguments += '/reference:' + (Join-Path $framework $ref) }
$arguments += (Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.cs').FullName
foreach ($photo in Get-ChildItem -Path "$PSScriptRoot\Wallpaper*" -Include '*.jpg','*.png' -File) {
    $arguments += "/resource:$($photo.FullName),$($photo.Name)"
}
$arguments += '/reference:' + (Join-Path $framework 'System.Runtime.WindowsRuntime.dll')
$arguments += '/reference:' + (Join-Path $framework 'System.Numerics.dll')
$arguments += '/reference:' + (Join-Path $framework 'WPF\UIAutomationClient.dll')
$arguments += '/reference:' + (Join-Path $framework 'WPF\UIAutomationTypes.dll')
$arguments += '/reference:' + (Join-Path $framework 'System.Net.Http.dll')
$arguments += "/resource:$PSScriptRoot\UpgradeAssistant.xaml,UpgradeAssistant.xaml"
$arguments += "/resource:$PSScriptRoot\QigeLogo.xaml,QigeLogo.xaml"
$arguments += "/resource:$PSScriptRoot\CursorThemes.zip,CursorThemes.zip"
$arguments += & (Join-Path $PSScriptRoot 'hao-resources.ps1')
$arguments += & (Join-Path $PSScriptRoot 'phone-resources.ps1')
$arguments += & (Join-Path $PSScriptRoot 'genie-resources.ps1')
$arguments += & (Join-Path $PSScriptRoot 'rust-resources.ps1')
$arguments += '/reference:' + (Join-Path $framework 'System.IO.Compression.dll')
& (Join-Path $PSScriptRoot 'view-resources.ps1') -CompilerArgs $arguments

