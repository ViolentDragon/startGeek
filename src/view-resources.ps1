# Compile the original WPF templates once. Keep each build isolated so a test
# assembly and the release can be built concurrently with different pack URIs.
param([Parameter(Mandatory)][string[]]$CompilerArgs,[ValidateSet('Qige','Test','AndroidPhoneTest')][string]$AssemblyName='Qige')
$ErrorActionPreference='Stop'
$framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
if(!(Test-Path -LiteralPath $framework)){ $framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
$work=Join-Path ([IO.Path]::GetTempPath()) ('Qige-Views-'+[Guid]::NewGuid().ToString('N'))
$bundle=Join-Path $work "$AssemblyName.g.resources"
[void][IO.Directory]::CreateDirectory($work)
try {
    Get-ChildItem -LiteralPath $PSScriptRoot -Filter '*.xaml' -File |
        Where-Object Name -ne 'UpgradeAssistant.xaml' | Copy-Item -Destination $work
    # A standalone prompt needs only this dictionary, never a full settings window.
    $settings=[xml][IO.File]::ReadAllText("$work\Settings.xaml")
    $styles=$settings.SelectSingleNode("/*/*[local-name()='Window.Resources']/*[local-name()='ResourceDictionary']")
    if(!$styles){ throw 'Missing settings styles' }
    [IO.File]::WriteAllText("$work\SettingsStyles.xaml",$styles.OuterXml)
    # Both direct entry points share the source template. Build the inactive
    # page bodies as deferred BAML, with the original pane and tab names.
    foreach($entry in 'Library','Dock'){
        $settings=[xml][IO.File]::ReadAllText("$work\Settings.xaml")
        $styles=$settings.SelectSingleNode("/*/*[local-name()='Window.Resources']/*[local-name()='ResourceDictionary']")
        $ns=$settings.DocumentElement.NamespaceURI
        $x=$settings.DocumentElement.GetNamespaceOfPrefix('x')
        foreach($name in 'Library','Dock','Options','Island','Cursor','Appearance','About'){
            # The Dock editor also owns the animation controls on Appearance.
            if($name -eq $entry -or ($entry -eq 'Dock' -and $name -eq 'Appearance')){continue}
            $pane=$settings.SelectSingleNode("//*[@*[local-name()='Name' and .='$($name)Pane']]")
            if(!$pane){throw "Missing settings page $name"}
            $template=$settings.CreateElement('DataTemplate',$ns)
            $key=$settings.CreateAttribute('x','Key',$x)
            $key.Value=$name+'Body'
            [void]$template.Attributes.Append($key)
            $body=$template
            if($pane.LocalName -ne 'ScrollViewer'){
                $body=$settings.CreateElement($pane.LocalName,$ns)
                [void]$template.AppendChild($body)
            }
            while($pane.HasChildNodes){ [void]$body.AppendChild($pane.FirstChild) }
            [void]$styles.AppendChild($template)
        }
        [IO.File]::WriteAllText("$work\${entry}SettingsView.xaml",$settings.OuterXml)
    }
    $panel=[xml][IO.File]::ReadAllText("$work\Main.xaml")
    $shared=$panel.SelectSingleNode("/*/*[local-name()='Window.Resources']")
    if(!$shared){throw 'Missing panel styles'}
    $dictionary=$panel.CreateElement("ResourceDictionary",$panel.DocumentElement.NamespaceURI)
    foreach($a in $panel.DocumentElement.Attributes) {
        if($a.Prefix -eq 'xmlns'){[void]$dictionary.Attributes.Append($a.CloneNode($true))}
    }
    foreach($style in $shared.ChildNodes){
        if($style.LocalName -ne 'ContextMenu'){ [void]$dictionary.AppendChild($style.CloneNode($true)) }
    }
    [IO.File]::WriteAllText("$work\PanelStyles.xaml",$dictionary.OuterXml)
    $pages=Get-ChildItem -LiteralPath $work -Filter '*.xaml' -File | Sort-Object Name
    $project=@'
<Project ToolsVersion="4.0" DefaultTargets="Compile" xmlns="http://schemas.microsoft.com/developer/msbuild/2003">
  <UsingTask TaskName="Microsoft.Build.Tasks.Windows.MarkupCompilePass1" AssemblyFile="$(MSBuildBinPath)\WPF\PresentationBuildTasks.dll" />
  <ItemGroup>
    <Views Include="*.xaml"/>
    <Refs Include="$(MSBuildBinPath)\mscorlib.dll;$(MSBuildBinPath)\System.dll;$(MSBuildBinPath)\System.Core.dll;$(MSBuildBinPath)\System.Xaml.dll;$(MSBuildBinPath)\WPF\WindowsBase.dll;$(MSBuildBinPath)\WPF\PresentationCore.dll;$(MSBuildBinPath)\WPF\PresentationFramework.dll"/>
  </ItemGroup>
  <Target Name="Compile">
    <MarkupCompilePass1 Language="C#" LanguageSourceExtension=".cs" PageMarkup="@(Views)"
      AssemblyName="$(ViewAssembly)" OutputType="winexe" References="@(Refs)" RootNamespace="Qige" OutputPath="gen\"/>
  </Target>
</Project>
'@
    [IO.File]::WriteAllText("$work\Views.proj",$project)
    & "$framework\MSBuild.exe" "$work\Views.proj" /nologo /verbosity:minimal /nodeReuse:false "/p:ViewAssembly=$AssemblyName" | Out-Host
    if($LASTEXITCODE){throw 'View compilation failed'}
    $writer=[Resources.ResourceWriter]::new($bundle)
    try {
        foreach($page in $pages){
            $name=$page.BaseName+'.baml'
            $writer.AddResource($name.ToLowerInvariant(),[IO.File]::OpenRead("$work\gen\$name"),$true)
        }
    } finally { $writer.Dispose() }
    & "$framework\csc.exe" @CompilerArgs "/resource:$bundle,$AssemblyName.g.resources"
    if($LASTEXITCODE){throw "Compilation failed ($LASTEXITCODE)"}
} finally {
    if([IO.Path]::GetDirectoryName($work) -eq [IO.Path]::GetTempPath().TrimEnd('\') -and
       [IO.Path]::GetFileName($work) -match '^Qige-Views-[0-9a-f]{32}$' -and !(Get-Item -LiteralPath $work).LinkType){
        Remove-Item -LiteralPath $work -Recurse -Force
    }
}
