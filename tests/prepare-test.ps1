param([string]$Testing = (Join-Path $PSScriptRoot 'verify'))
$ErrorActionPreference='Stop'

$fixture = Join-Path $testing 'fixture'
$sub = Join-Path $fixture '工具'
$extra = Join-Path $testing 'extra'
foreach ($folder in @($testing,$fixture,$sub,$extra)) { [void][IO.Directory]::CreateDirectory($folder) }
$framework = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
$csc = Join-Path $framework 'csc.exe'
& $csc /nologo /target:winexe /codepage:65001 "/out:$fixture\QigeMarker.exe" "$PSScriptRoot\Fixture.cs"
if ($LASTEXITCODE -ne 0) {throw 'fixture compile failed'}
Copy-Item -LiteralPath "$fixture\QigeMarker.exe" -Destination "$extra\QigeUncollected.exe" -Force
Copy-Item -LiteralPath "$fixture\QigeMarker.exe" -Destination "$extra\QigeUncollectedUpdater.exe" -Force
Copy-Item -LiteralPath "$fixture\QigeMarker.exe" -Destination "$fixture\QigeUpdater.exe" -Force
& $csc /nologo /target:exe /codepage:65001 "/out:$fixture\QigeCLI.exe" "$PSScriptRoot\Fixture.cs"
if ($LASTEXITCODE -ne 0) {throw 'console fixture compile failed'}
$dependencies = Join-Path $sub 'node_modules'
[void][IO.Directory]::CreateDirectory($dependencies)
Copy-Item -LiteralPath "$fixture\QigeMarker.exe" -Destination "$dependencies\Dependency.exe" -Force
[IO.File]::WriteAllText((Join-Path $sub '中文安装包.msi'),'fixture')
Copy-Item -LiteralPath "$fixture\QigeMarker.exe" -Destination (Join-Path $sub 'QigeStudio.exe') -Force
$shell = New-Object -ComObject WScript.Shell
$markerLink = $shell.CreateShortcut((Join-Path $fixture 'QigeMarker.lnk'))
$markerLink.TargetPath = Join-Path $fixture 'QigeMarker.exe'
$markerLink.Save()
Copy-Item -LiteralPath "$fixture\QigeMarker.exe" -Destination "$fixture\PortableStudio.exe" -Force
$plugins = Join-Path $sub 'plugins'
[void][IO.Directory]::CreateDirectory($plugins)
Copy-Item -LiteralPath "$fixture\QigeMarker.exe" -Destination "$plugins\Embedded.exe" -Force
$shortcut = $shell.CreateShortcut((Join-Path $sub '软件快捷方式.lnk'))
$shortcut.TargetPath = Join-Path $sub 'QigeStudio.exe'
$shortcut.Save()
$profileShortcut = $shell.CreateShortcut((Join-Path $sub '独立工作区.lnk'))
$profileShortcut.TargetPath = Join-Path $sub 'QigeStudio.exe'
$profileShortcut.Arguments = '--workspace test'
$profileShortcut.Save()
$copies = Join-Path $testing 'copies'
foreach ($edition in @('old','current','other-publisher')) {
  $productDir = Join-Path (Join-Path $copies $edition) 'TwinApp'
  [void][IO.Directory]::CreateDirectory($productDir)
  $company = if ($edition -eq 'other-publisher') { 'Independent Studio' } else { 'Fixture Studio' }
  $version = if ($edition -eq 'current') { '0.10.1.0' } else { '0.9.9.0' }
  $metadata = Join-Path $productDir 'Version.cs'
  [IO.File]::WriteAllText($metadata, ('using System.Reflection; [assembly:AssemblyProduct("TwinApp")][assembly:AssemblyTitle("TwinApp")][assembly:AssemblyCompany("'+$company+'")][assembly:AssemblyFileVersion("'+$version+'")]'))
  & $csc /nologo /target:winexe "/out:$productDir\TwinApp.exe" "$PSScriptRoot\Fixture.cs" $metadata
  if ($LASTEXITCODE -ne 0) { throw 'copy fixture compile failed' }
}
[IO.File]::WriteAllText((Join-Path $sub '损坏的快捷方式.lnk'),'fixture')
[IO.File]::WriteAllText((Join-Path $fixture 'notes.txt'),'fixture')
$source=Join-Path (Split-Path $PSScriptRoot -Parent) 'src'
$refs = @('WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','System.Xaml.dll','System.Runtime.Serialization.dll','System.Windows.Forms.dll','System.Drawing.dll','Microsoft.CSharp.dll')
$arguments=@('/nologo','/target:exe','/main:Test','/codepage:65001',"/out:$testing\Test.exe","/resource:$source\Main.xaml,Main.xaml","/resource:$source\Settings.xaml,Settings.xaml","/win32icon:$source\Qige.ico","/win32manifest:$source\app.manifest")
foreach($ref in $refs){$arguments += '/r:'+(Join-Path $framework $ref)}
$arguments += (Get-ChildItem -LiteralPath $source -Filter '*.cs').FullName
foreach ($photo in Get-ChildItem -Path "$source\Wallpaper*" -Include '*.jpg','*.png' -File) {
    $arguments += "/resource:$($photo.FullName),$($photo.Name)"
}
$arguments += (Join-Path $PSScriptRoot 'Test.cs')
$arguments += "/resource:$source\StarTide.jpg,StarTide.jpg"
$arguments += '/r:'+(Join-Path $framework 'System.Runtime.WindowsRuntime.dll')
$arguments += '/r:'+(Join-Path $framework 'System.Numerics.dll')
$arguments += '/r:'+(Join-Path $framework 'System.Net.Http.dll')
$arguments += "/resource:$source\Popups.xaml,Popups.xaml"
$arguments += "/resource:$source\Island.xaml,Island.xaml"
$arguments += "/resource:$source\DockQuickSettings.xaml,DockQuickSettings.xaml"
$arguments += "/resource:$source\DockInputList.xaml,DockInputList.xaml"
$arguments += "/resource:$source\TopBar.xaml,TopBar.xaml"
$arguments += "/resource:$source\TopBarFlyout.xaml,TopBarFlyout.xaml"
$arguments += "/resource:$source\TopBarWifi.xaml,TopBarWifi.xaml"
$arguments += "/resource:$source\QuickGlass.xaml,QuickGlass.xaml"
$arguments += "/resource:$source\UpgradeAssistant.xaml,UpgradeAssistant.xaml"
$arguments += "/resource:$source\AndroidPhone.xaml,AndroidPhone.xaml"
$arguments += "/resource:$source\QigeLogo.xaml,QigeLogo.xaml"
$arguments += "/resource:$source\CursorThemes.zip,CursorThemes.zip"
$arguments += & (Join-Path $source 'hao-resources.ps1')
$arguments += & (Join-Path $source 'phone-resources.ps1')
$arguments += & (Join-Path $source 'rust-resources.ps1') -GuardTest $testing
$arguments += '/r:'+(Join-Path $framework 'System.IO.Compression.dll')
$arguments += '/r:'+(Join-Path $framework 'WPF\UIAutomationProvider.dll')
$arguments += '/r:'+(Join-Path $framework 'WPF\UIAutomationClient.dll')
$arguments += '/r:'+(Join-Path $framework 'WPF\UIAutomationTypes.dll')
& (Join-Path $source 'view-resources.ps1') -CompilerArgs $arguments -AssemblyName Test
$updateFixtureArgs=@('/nologo','/target:winexe','/main:UpdateFixture','/codepage:65001',(Join-Path $source 'AppUpdate.cs'),(Join-Path $source 'UpdateDelta.cs'),(Join-Path $source 'BackgroundUpdate.cs'),(Join-Path $PSScriptRoot 'UpdateFixture.cs'))
$updateFixtureArgs+=@("/resource:$source\UpgradeAssistant.xaml,UpgradeAssistant.xaml",(Join-Path $source 'UpgradeAssistant.cs'))
$updateFixtureArgs+=@((Join-Path $source 'NativeCore.cs'),(Join-Path $source 'UpdateEngine.cs'))
$updateFixtureArgs+=& (Join-Path $source 'rust-resources.ps1') -CoreOnly
$updateFixtureArgs+="/resource:$source\QigeLogo.xaml,QigeLogo.xaml"
foreach($ref in @('WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','System.Xaml.dll','System.Runtime.Serialization.dll','System.Net.Http.dll')) {
  $updateFixtureArgs += '/r:'+(Join-Path $framework $ref)
}
# Match the product and assembly name checked by the installer, even after a rename.
$updateDir=Join-Path $testing 'update-fixture'
[void][IO.Directory]::CreateDirectory($updateDir)
& $csc "/out:$updateDir\Qige.exe" @updateFixtureArgs (Join-Path $source 'ReleaseVersion.cs')
if ($LASTEXITCODE -ne 0) {throw 'update base compile failed'}
Copy-Item -LiteralPath "$updateDir\Qige.exe" -Destination "$testing\UpdateBase.exe" -Force
$current=[Reflection.AssemblyName]::GetAssemblyName("$testing\UpdateBase.exe").Version
$next=[version]::new($current.Major,$current.Minor,($current.Build+3),0)
[IO.File]::WriteAllText("$testing\NextVersion.cs",'[assembly: System.Reflection.AssemblyVersion("'+$next+'")]')
& $csc "/out:$updateDir\Qige.exe" @updateFixtureArgs "$testing\NextVersion.cs"
if ($LASTEXITCODE -ne 0) {throw 'update fixture compile failed'}
Copy-Item -LiteralPath "$updateDir\Qige.exe" -Destination "$testing\UpdateCandidate.exe" -Force
$assistantTest = & (Join-Path $source 'build-upgrade-assistant.ps1') -Test -OutDir $testing
& $assistantTest $testing
if ($LASTEXITCODE -ne 0) {throw 'upgrade assistant tests failed'}
$ini=@('[Everything]','run_as_admin=0','run_in_background=1','show_tray_icon=0','auto_include_fixed_volumes=0','auto_include_removable_volumes=0','auto_include_fixed_refs_volumes=0','auto_include_removable_refs_volumes=0','show_ntfs_service_dialog=0','show_indexing_progress=0','check_for_updates_on_startup=0','app_data=0',('folders="'+$extra+'"'))
$ini[-1] = 'folders="' + $extra.Replace('\','\\') + '"'
[IO.File]::WriteAllLines((Join-Path $testing 'test.ini'),$ini,[Text.UTF8Encoding]::new($false))

