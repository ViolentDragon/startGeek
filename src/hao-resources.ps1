# Use the system Edge runtime for the official website. No browser runtime or wallpaper assets are distributed.
$ErrorActionPreference='Stop'
$version='1.0.2903.40'
$hash='EF128016DD1E51C59178C827ED5B8AA3322C57AFA8675D930F8109505542AD74'
$cache=$env:QIGE_WEBVIEW_CACHE
if(!$cache){$cache=Join-Path $env:LOCALAPPDATA 'QigeBuildCache\webview'}
$cache=Join-Path $cache $version
[void][IO.Directory]::CreateDirectory($cache)
$file=Join-Path $cache 'webview.nupkg'
if(!(Test-Path -LiteralPath $file) -or (Get-FileHash -LiteralPath $file).Hash -ne $hash){
    $temp="$file.$([guid]::NewGuid()).tmp"
    try{
        $url="https://api.nuget.org/v3-flatcontainer/microsoft.web.webview2/$version/microsoft.web.webview2.$version.nupkg"
        Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $temp -TimeoutSec 120
        if((Get-FileHash -LiteralPath $temp).Hash -ne $hash){throw 'Incorrect WebView2 SDK package.'}
        Move-Item -LiteralPath $temp -Destination $file -Force
    }finally{if(Test-Path -LiteralPath $temp){[IO.File]::Delete($temp)}}
}
Add-Type -AssemblyName System.IO.Compression.FileSystem
$zip=[IO.Compression.ZipFile]::OpenRead($file)
try{
    $items=@{'lib/net462/Microsoft.Web.WebView2.Core.dll'='Microsoft.Web.WebView2.Core.dll';'LICENSE.txt'='WebView2.LICENSE.txt'}
    foreach($arch in 'x86','x64','arm64'){$items["runtimes/win-$arch/native/WebView2Loader.dll"]="WebView2Loader.$arch.dll"}
    foreach($key in ($items.Keys|Sort-Object)){
        $name=$items[$key]
        $path=Join-Path $cache $name
        $inputStream=$zip.GetEntry($key).Open()
        $output=New-Object IO.MemoryStream
        try{
            $inputStream.CopyTo($output)
            $content=$output.ToArray()
            if(!(Test-Path -LiteralPath $path) -or ![Linq.Enumerable]::SequenceEqual([byte[]][IO.File]::ReadAllBytes($path),[byte[]]$content)){
                [IO.File]::WriteAllBytes($path,$content)
            }
        }finally{$inputStream.Dispose();$output.Dispose()}
        if($name -eq 'Microsoft.Web.WebView2.Core.dll'){"/reference:$path"}
        "/resource:$path,$name"
    }
}finally{$zip.Dispose()}
