[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$Tag, [switch]$ArchiveOnly)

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
if($ArchiveOnly){
    # Only backfill tags reachable from the published main branch. Never move the feed backwards.
    Invoke-MirrorGit fetch --no-write-fetch-head --no-tags gitee refs/heads/main:refs/remotes/gitee/main
    Invoke-MirrorGit merge-base --is-ancestor $commit refs/remotes/gitee/main
    Invoke-MirrorGit push gitee "refs/tags/${Tag}:refs/tags/$Tag"
} else {
    Invoke-MirrorGit push gitee "${commit}:refs/heads/main" "refs/tags/${Tag}:refs/tags/$Tag"
}

function Confirm-GiteeFiles([string]$base,[switch]$Raw){
    foreach($name in $files.Keys){
        # Large raw files may require login. Verify all binaries on Releases and the pinned manifest here.
        if($Raw -and $name -ne 'Qige-update.json'){continue}
        $copy=Join-Path $cache "gitee-$Tag-$name"
        Invoke-WebRequest -UseBasicParsing -Uri "$base/$name" -OutFile $copy -TimeoutSec 360
        if((Get-FileHash -LiteralPath $copy).Hash -ne (Get-FileHash -LiteralPath $files[$name]).Hash){throw "Gitee download mismatch: $name"}
        Write-Host "Verified $name on Gitee"
    }
}
$credential=$env:GITEE_TOKEN
if(!$credential){$credential=[Environment]::GetEnvironmentVariable('GITEE_TOKEN','User')}
if(!$credential){
    throw 'Gitee Release attachments require GITEE_TOKEN with projects permission.'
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
        } elseif($method -ne 'GET') {
            $params=New-Object 'System.Collections.Generic.Dictionary[string,string]'
            foreach($key in $fields.Keys){$params.Add($key,[string]$fields[$key])}
            $request.Content=[Net.Http.FormUrlEncodedContent]::new($params)
        }
        $response=$client.SendAsync($request).GetAwaiter().GetResult()
        try {
            if($method -eq 'GET' -and $path.StartsWith('/tags/') -and [int]$response.StatusCode -eq 404){return $null}
            if(!$response.IsSuccessStatusCode){
                $hint=if($name -and [int]$response.StatusCode -eq 400){
                    " Check the Gitee attachment quota and file limits for $Tag/$name before retrying."
                }
                throw "Gitee $method $path returned HTTP $([int]$response.StatusCode).$hint"
            }
            $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
        } finally {$response.Dispose()}
    } finally {$request.Dispose()}
}
try {
    $release=Send-GiteeRequest GET "/tags/$Tag"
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
    if($ArchiveOnly){Write-Host "Verified Gitee archive: $Tag";return}
    $latest=Send-GiteeRequest GET '/latest'
    if($latest.tag_name -cne $Tag -or $latest.prerelease){throw 'Gitee latest version not confirmed'}
    Write-Host "Gitee Release: $url/releases/tag/$Tag"
} finally {$client.Dispose()}

# Publish the update feed only after all Release downloads have been verified.
# mktree and commit-tree leave the developer's working tree and index untouched.
$branch='refs/heads/qige-updates'
$parent=Invoke-MirrorGit ls-remote --refs gitee $branch
$parents=@()
if($parent){
    $parent=$parent.Split("`t")[0]
    Invoke-MirrorGit fetch --no-write-fetch-head --no-tags gitee $branch
    $old=(Invoke-MirrorGit show "${parent}:Qige-update.json") | ConvertFrom-Json
    if([version]$old.tag_name.Substring(1) -gt [version]$Tag.Substring(1)){throw 'Refusing to downgrade Gitee'}
    $parents=@('-p',$parent)
}
# Keep the installer on Releases. Anonymous raw downloads cannot serve it, and
# duplicating a full executable in every feed commit consumes the Git quota.
$feedNames=@($files.Keys | Where-Object { $_ -cne 'Qige.exe' })
$entries=foreach($name in $feedNames){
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
if(Compare-Object $feedNames @(Invoke-MirrorGit ls-tree --name-only $feedTree) -CaseSensitive){throw 'Incorrect feed filenames'}
if(!$parent -or (Invoke-MirrorGit rev-parse "$parent^{tree}") -ne $feedTree){
    $feed=Invoke-MirrorGit commit-tree $feedTree @parents -m "Verified Qige update files for $Tag"
    Invoke-MirrorGit push gitee "${feed}:$branch"
} else { $feed=$parent }

$refs=Invoke-MirrorGit ls-remote --refs gitee $branch refs/heads/main "refs/tags/$Tag"
if($refs -cnotcontains "$feed`t$branch" -or $refs -cnotcontains "$commit`trefs/heads/main" -or
   $refs -cnotcontains "$commit`trefs/tags/$Tag"){throw 'Gitee branch or tag verification failed'}
Confirm-GiteeFiles "$url/raw/$feed" -Raw
Write-Host "Gitee feed: $url/tree/qige-updates"
