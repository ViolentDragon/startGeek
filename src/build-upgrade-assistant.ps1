param(
    [string]$OutDir = (Join-Path (Split-Path $PSScriptRoot -Parent) '.publish\upgrade-assistant'),
    [switch]$Test
)
$ErrorActionPreference='Stop'
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path -LiteralPath $framework)) { $framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$files=@('UpgradeAssistant.cs','AppUpdate.cs','UpdateDelta.cs','UpdateEngine.cs','NativeCore.cs','ReleaseVersion.cs') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
$name='Qige-Upgrade.exe'
$mode=@('/target:winexe','/main:Qige.UpgradeAssistant')
if ($Test) {
    $name='UpgradeAssistantTests.exe'
    $mode=@('/target:exe','/main:UpgradeAssistantTests')
    $files+=Join-Path (Split-Path $PSScriptRoot -Parent) 'tests\UpgradeAssistantTests.cs'
}
[void][IO.Directory]::CreateDirectory($OutDir)
$exe=Join-Path $OutDir $name
$options=@('/nologo','/optimize+','/platform:anycpu','/codepage:65001','/define:QIGE_UPGRADE_ASSISTANT',
    "/out:$exe","/win32icon:$PSScriptRoot\Qige.ico","/win32manifest:$PSScriptRoot\app.manifest",
    "/resource:$PSScriptRoot\QigeLogo.xaml,QigeLogo.xaml",
    "/resource:$PSScriptRoot\UpgradeAssistant.xaml,UpgradeAssistant.xaml") + $mode
foreach($ref in @('WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','System.Xaml.dll',
    'System.Runtime.Serialization.dll','System.Net.Http.dll')) { $options+='/reference:'+(Join-Path $framework $ref) }
$options+=$files
$options+=& (Join-Path $PSScriptRoot 'rust-resources.ps1') -CoreOnly
& (Join-Path $framework 'csc.exe') @options | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Upgrade assistant compilation failed.' }
return $exe
