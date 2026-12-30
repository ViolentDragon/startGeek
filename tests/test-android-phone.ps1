param([string]$Archive, [switch]$Online, [string]$Testing = (Join-Path $PSScriptRoot 'verify\phone'))
$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path $framework)) { $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
[void][IO.Directory]::CreateDirectory($Testing)
$output = Join-Path $Testing 'AndroidPhoneTest.exe'
$arguments = @('/nologo','/target:exe','/codepage:65001',"/out:$output","/resource:$source\AndroidPhone.xaml,AndroidPhone.xaml")
# Older invocations can supply an existing official archive as a build cache location.
if ($Archive -and !$env:QIGE_SCRCPY_CACHE) {
    $arguments += & (Join-Path $source 'phone-resources.ps1') -CacheDir (Split-Path (Resolve-Path -LiteralPath $Archive).Path -Parent)
} else { $arguments += & (Join-Path $source 'phone-resources.ps1') }
foreach ($ref in @('WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework','System.Xaml','System.IO.Compression')) {
    $arguments += '/r:' + (Join-Path $framework ($ref + '.dll'))
}
$arguments += (Get-ChildItem -LiteralPath $source -Filter 'AndroidPhone*.cs').FullName
$arguments += Join-Path $source 'DesktopShell.cs'
$arguments += Join-Path $source 'WindowEvents.cs'
$arguments += Join-Path $source 'NativeCore.cs'
$arguments += Join-Path $source 'UpdateEngine.cs'
$arguments += Join-Path $source 'Views.cs'
$arguments += & (Join-Path $source 'rust-resources.ps1') -CoreOnly
$arguments += Join-Path $source 'PopupUi.cs'
$arguments += Join-Path $source 'GlassSurface.cs'
$arguments += @("/resource:$source\Settings.xaml,Settings.xaml", "/resource:$source\Popups.xaml,Popups.xaml")
foreach ($ref in @('System.Windows.Forms','System.Drawing')) {
    $arguments += '/r:' + (Join-Path $framework ($ref + '.dll'))
}
$arguments += '/r:' + (Join-Path $framework 'Microsoft.CSharp.dll')
$arguments += Join-Path $PSScriptRoot 'AndroidPhoneTest.cs'
& (Join-Path $framework 'csc.exe') /nologo /target:exe /codepage:65001 "/out:$Testing\AndroidPhoneFixture.exe" (Join-Path $PSScriptRoot 'AndroidPhoneFixture.cs')
if ($LASTEXITCODE -ne 0) { throw 'Phone fixture compilation failed' }
& (Join-Path $source 'view-resources.ps1') -CompilerArgs $arguments -AssemblyName AndroidPhoneTest
if ($LASTEXITCODE -ne 0) { throw 'Phone test compilation failed' }
& $output $Testing
if ($LASTEXITCODE -ne 0) { throw 'Phone tests failed' }
