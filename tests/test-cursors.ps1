param([string]$Testing = (Join-Path $PSScriptRoot 'verify\cursors'))
$ErrorActionPreference='Stop'
$source=Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
[void][IO.Directory]::CreateDirectory($Testing)
$arguments=@('/nologo','/target:exe','/codepage:65001',"/out:$Testing\CursorTest.exe",
    "/resource:$source\CursorThemes.zip,CursorThemes.zip","/resource:$source\Settings.xaml,Settings.xaml",
    "/resource:$source\QigeLogo.xaml,QigeLogo.xaml","/resource:$source\Main.xaml,Main.xaml",
    "/win32manifest:$source\app.manifest","$source\CursorThemes.cs","$source\CursorSettings.cs","$PSScriptRoot\CursorTest.cs")
foreach($ref in 'WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','System.Xaml.dll','System.IO.Compression.dll'){
    $arguments+='/r:'+(Join-Path $framework $ref)
}
& "$framework\csc.exe" @arguments
if($LASTEXITCODE){throw "Cursor tests failed to compile"}
& "$Testing\CursorTest.exe"
if($LASTEXITCODE){throw "Cursor tests failed ($LASTEXITCODE)"}
