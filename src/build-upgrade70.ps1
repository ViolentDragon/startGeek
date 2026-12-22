param(
    [string]$OutDir = (Join-Path (Split-Path $PSScriptRoot -Parent) '.publish\upgrade70'),
    [switch]$Test
)
$ErrorActionPreference='Stop'
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if (!(Test-Path -LiteralPath $framework)) { $framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$files=@('Upgrade70.cs','AppUpdate.cs','UpdateDelta.cs','Upgrade70.xaml','Qige.ico','app.manifest','build-upgrade70.ps1') |
    ForEach-Object { Join-Path $PSScriptRoot $_ }
$name='Qige-Upgrade-3.2.70.exe'
$mode=@('/target:winexe','/main:Qige.Upgrade70')
if ($Test) {
    $name='Upgrade70Tests.exe'
    $mode=@('/target:exe','/main:Upgrade70Tests')
    $files+=Join-Path (Split-Path $PSScriptRoot -Parent) 'tests\Upgrade70Tests.cs'
}
[void][IO.Directory]::CreateDirectory($OutDir)
$exe=Join-Path $OutDir $name
$receipt="$exe.sha256"
# Keep the exact tested build for publication. Framework csc timestamps new builds.
$inputs=(Get-FileHash -LiteralPath $files -Algorithm SHA256).Hash -join ','
if ((Test-Path -LiteralPath $exe) -and (Test-Path -LiteralPath $receipt) -and
    [IO.File]::ReadAllText($receipt) -ceq "$inputs,$((Get-FileHash -LiteralPath $exe).Hash)") { return $exe }
$options=@('/nologo','/optimize+','/platform:anycpu','/codepage:65001','/define:QIGE_UPGRADE70',
    "/out:$exe","/win32icon:$PSScriptRoot\Qige.ico","/win32manifest:$PSScriptRoot\app.manifest",
    "/resource:$PSScriptRoot\Upgrade70.xaml,Upgrade70.xaml") + $mode
foreach($ref in @('WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','System.Xaml.dll',
    'System.Runtime.Serialization.dll','System.Net.Http.dll')) { $options+='/reference:'+(Join-Path $framework $ref) }
$options+=@($files | Where-Object { $_.EndsWith('.cs') })
& (Join-Path $framework 'csc.exe') @options | Out-Host
if ($LASTEXITCODE -ne 0) { throw 'Upgrade assistant compilation failed.' }
[IO.File]::WriteAllText($receipt,"$inputs,$((Get-FileHash -LiteralPath $exe).Hash)")
return $exe
