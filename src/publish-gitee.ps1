[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$Tag)

# Use exactly the files verified by publish.ps1, never a rebuild or an arbitrary working copy.
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$root=Split-Path $PSScriptRoot -Parent
$cache=Join-Path $root '.publish'
$url='https://gitee.com/silencedragon/start-geek'
$env:GIT_TERMINAL_PROMPT='0'
$env:GCM_INTERACTIVE='Never'
function Invoke-MirrorGit {
    $result=& git -C $root @args
    if($LASTEXITCODE){throw "Gitee Git operation failed: $($args[0])"}
    $result
}
if((Invoke-MirrorGit remote get-url --push gitee) -cne "$url.git" -or
   (Invoke-MirrorGit remote get-url gitee) -cne "$url.git"){throw 'Unexpected Gitee remote'}
if(Test-Path (Join-Path $cache "verify-$Tag.pending")){throw 'GitHub verification still pending'}
$commit=Invoke-MirrorGit rev-parse "$Tag^{commit}"
$tree=Invoke-MirrorGit rev-parse "$Tag^{tree}"
$manifest=Join-Path $cache "download-$Tag-Qige-update.json"
$metadata=Get-Content -LiteralPath $manifest -Raw | ConvertFrom-Json
if($metadata.tag_name -cne $Tag -or $metadata.draft -or $metadata.prerelease){throw 'Unexpected manifest'}
$files=[ordered]@{}
foreach($asset in $metadata.assets){
    $name=$asset.name
    if($name -ceq 'Qige.exe'){$file=Join-Path $cache "download-$Tag.exe"}
    elseif($name -cmatch '^Qige-from-v\d+\.\d+\.\d+\.delta$'){$file=Join-Path $cache "download-$Tag-$name"}
    else{throw 'Unexpected update asset'}
    if($asset.digest -ne "sha256:$((Get-FileHash -LiteralPath $file).Hash)" -or
        $asset.size -ne (Get-Item -LiteralPath $file).Length){throw "Invalid $name"}
    $files.Add($name,$file)
}
$files['Qige-Upgrade.exe']=Join-Path $cache "download-$Tag-Qige-Upgrade.exe"
$files['Qige-update.json']=$manifest
foreach($name in 'Qige.exe','Qige-Upgrade.exe'){
    if((Get-FileHash -LiteralPath $files[$name]).Hash -ne (Get-FileHash -LiteralPath (Join-Path $cache "$tree/bin/$name")).Hash){
        throw "Unexpected build for $name"
    }
}
$remote=Invoke-MirrorGit ls-remote --refs origin "refs/tags/$Tag"
if($remote -cne "$commit`trefs/tags/$Tag"){throw 'GitHub tag mismatch'}
Invoke-MirrorGit push gitee "${commit}:refs/heads/main" "refs/tags/${Tag}:refs/tags/$Tag"

# Keep the public feed independent of the Release API and its attachment quotas.
# mktree and commit-tree leave the developer's working tree and index untouched.
$branch='refs/heads/qige-updates'
$parent=Invoke-MirrorGit ls-remote --refs gitee $branch
$parents=@()
if($parent){
    $parent=$parent.Split("`t")[0]
    Invoke-MirrorGit fetch --no-tags gitee $branch
    $old=(Invoke-MirrorGit show "${parent}:Qige-update.json") | ConvertFrom-Json
    if([version]$old.tag_name.Substring(1) -gt [version]$Tag.Substring(1)){throw 'Refusing to downgrade Gitee'}
    $parents=@('-p',$parent)
}
$entries=foreach($name in $files.Keys){
    $blob=Invoke-MirrorGit hash-object -w --no-filters -- $files[$name]
    "100644 blob $blob`t$name"
}
# Native PowerShell pipelines append CRLF, which would add CR to each filename.
$writer=New-Object System.Diagnostics.Process
$writer.StartInfo=New-Object System.Diagnostics.ProcessStartInfo('git','mktree')
$writer.StartInfo.WorkingDirectory=$root
$writer.StartInfo.UseShellExecute=$false
$writer.StartInfo.CreateNoWindow=$true
$writer.StartInfo.RedirectStandardInput=$true
$writer.StartInfo.RedirectStandardOutput=$true
try {
    [void]$writer.Start()
    $writer.StandardInput.Write(($entries -join "`n")+"`n")
    $writer.StandardInput.Close()
    $feedTree=$writer.StandardOutput.ReadToEnd().Trim()
    $writer.WaitForExit()
    if($writer.ExitCode -ne 0){throw 'Could not build Gitee file tree'}
} finally {$writer.Dispose()}
if(Compare-Object @($files.Keys) @(Invoke-MirrorGit ls-tree --name-only $feedTree) -CaseSensitive){throw 'Incorrect feed filenames'}
if(!$parent -or (Invoke-MirrorGit rev-parse "$parent^{tree}") -ne $feedTree){
    $feed=Invoke-MirrorGit commit-tree $feedTree @parents -m "Verified Qige update files for $Tag"
    Invoke-MirrorGit push gitee "${feed}:$branch"
} else { $feed=$parent }

function Confirm-GiteeFiles([string]$base,[switch]$Raw){
    foreach($name in $files.Keys){
        # Gitee requires a login for large raw blobs. The public installer belongs on Releases.
        if($Raw -and $name -eq 'Qige.exe'){continue}
        $copy=Join-Path $cache "gitee-$Tag-$name"
        Invoke-WebRequest -UseBasicParsing -Uri "$base/$name" -OutFile $copy -TimeoutSec 360
        if((Get-FileHash -LiteralPath $copy).Hash -ne (Get-FileHash -LiteralPath $files[$name]).Hash){throw "Gitee download mismatch: $name"}
        Write-Host "Verified $name on Gitee"
    }
}
if((Invoke-MirrorGit ls-remote --refs gitee $branch) -cne "$feed`t$branch"){throw 'Gitee branch verification failed'}
Confirm-GiteeFiles "$url/raw/$feed" -Raw
Write-Host "Gitee feed: $url/tree/qige-updates"
$credential=$env:GITEE_TOKEN
if(!$credential){$credential=[Environment]::GetEnvironmentVariable('GITEE_TOKEN','User')}
if(!$credential){
    Write-Warning 'Gitee Release attachments require GITEE_TOKEN with projects permission. Re-run src/publish-gitee.ps1 -Tag with the same tag to resume.'
    return
}

Add-Type -AssemblyName System.Net.Http
$endpoint='https://gitee.com/api/v5/repos/silencedragon/start-geek/releases'
$handler=New-Object System.Net.Http.HttpClientHandler
$handler.AllowAutoRedirect=$false
$client=New-Object System.Net.Http.HttpClient($handler)
$client.Timeout=[TimeSpan]::FromMinutes(10)
$client.DefaultRequestHeaders.Authorization=[Net.Http.Headers.AuthenticationHeaderValue]::new('Bearer',$credential.Trim())
function Send-GiteeRequest([string]$method,[string]$path,[hashtable]$fields,[string]$name){
    $request=[Net.Http.HttpRequestMessage]::new([Net.Http.HttpMethod]::new($method),"$endpoint$path")
    try {
        if($name){
            $form=New-Object System.Net.Http.MultipartFormDataContent
            $request.Content=$form
            $part=[Net.Http.StreamContent]::new([IO.File]::OpenRead($files[$name]))
            $part.Headers.ContentType=[Net.Http.Headers.MediaTypeHeaderValue]::new('application/octet-stream')
            $form.Add($part,'"file"',('"'+$name+'"'))
        } else {
            $params=New-Object 'System.Collections.Generic.Dictionary[string,string]'
            foreach($key in $fields.Keys){$params.Add($key,[string]$fields[$key])}
            $request.Content=[Net.Http.FormUrlEncodedContent]::new($params)
        }
        $response=$client.SendAsync($request).GetAwaiter().GetResult()
        try {
            if(!$response.IsSuccessStatusCode){throw "Gitee $method $path returned HTTP $([int]$response.StatusCode)"}
            $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
        } finally {$response.Dispose()}
    } finally {$request.Dispose()}
}
try {
    $release=$null
    try {$release=Invoke-RestMethod "$endpoint/tags/$Tag" -TimeoutSec 30}
    catch {if([int]$_.Exception.Response.StatusCode -ne 404){throw}}
    $details=@{tag_name=$Tag;name="Qige $Tag";body="Windows - Qige.exe`n`nSHA-256: $((Get-FileHash $files['Qige.exe']).Hash)"}
    if(!$release.id){
        $release=Send-GiteeRequest POST '' ($details+@{target_commitish=$commit;prerelease='true'})
    }
    if(!$release.id -or $release.tag_name -cne $Tag){throw 'Gitee release mismatch'}
    $id=$release.id
    foreach($name in $files.Keys){
        if($name -notin $release.assets.name){
            [void](Send-GiteeRequest POST "/$id/attach_files" @{} $name)
            Write-Host "Uploaded $name"
        }
    }
    Confirm-GiteeFiles "$url/releases/download/$Tag"
    if($release.prerelease){[void](Send-GiteeRequest PATCH "/$id" ($details+@{prerelease='false'}))}
    $latest=Invoke-RestMethod "$endpoint/latest" -TimeoutSec 30
    if($latest.tag_name -cne $Tag -or $latest.prerelease){throw 'Gitee latest version not confirmed'}
    Write-Host "Gitee Release: $url/releases/tag/$Tag"
} finally {$client.Dispose()}
