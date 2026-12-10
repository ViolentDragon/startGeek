param([string]$Archive, [switch]$Online, [string]$Testing = (Join-Path $PSScriptRoot 'verify\phone'))
$ErrorActionPreference = 'Stop'
$source = Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path $framework)) { $framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
[void][IO.Directory]::CreateDirectory($Testing)
$output = Join-Path $Testing 'AndroidPhoneTest.exe'
$arguments = @('/nologo','/target:exe','/codepage:65001',"/out:$output","/resource:$source\AndroidPhone.xaml,AndroidPhone.xaml")
foreach ($ref in @('WPF\WindowsBase','WPF\PresentationCore','WPF\PresentationFramework','System.Xaml','System.Net.Http','System.IO.Compression.FileSystem')) {
    $arguments += '/r:' + (Join-Path $framework ($ref + '.dll'))
}
$arguments += (Get-ChildItem -LiteralPath $source -Filter 'AndroidPhone*.cs').FullName
$arguments += Join-Path $PSScriptRoot 'AndroidPhoneTest.cs'
& (Join-Path $framework 'csc.exe') @arguments
if ($LASTEXITCODE -ne 0) { throw 'Phone test compilation failed' }
$testArgs = @($Testing)
if ($Online) { $testArgs += '--online' }
elseif ($Archive) { $testArgs += $Archive }
& $output @testArgs
if ($LASTEXITCODE -ne 0) { throw 'Phone tests failed' }
