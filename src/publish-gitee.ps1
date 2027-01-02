[CmdletBinding()]
param([Parameter(Mandatory)][ValidatePattern('^v\d+\.\d+\.\d+$')][string]$Tag, [switch]$ArchiveOnly, [switch]$CleanPrevious)

# Use exactly the files verified by publish.ps1, never a rebuild or an arbitrary working copy.
$ErrorActionPreference='Stop'
$ProgressPreference='SilentlyContinue'
$root=Split-Path $PSScriptRoot -Parent
. (Join-Path $PSScriptRoot 'publish-feed.ps1')
. (Join-Path $PSScriptRoot 'publish-native.ps1')
. (Join-Path $PSScriptRoot 'publish-cleanup.ps1')
$cache=Join-Path $root '.publish'
$url='https://gitee.com/silencedragon/start-geek'
$env:GIT_TERMINAL_PROMPT='0'
$env:GCM_INTERACTIVE='Never'
function Invoke-MirrorGit {
    if($args[0] -in 'fetch','ls-remote'){
        $remote=if($args -ccontains 'origin'){'origin'}else{'gitee'}
        return Invoke-UpdateTransport $root $remote @args
    }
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
$metadata=Get-Content -LiteralPath $manifest -Encoding UTF8 -Raw | ConvertFrom-Json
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
if(!$ArchiveOnly -and (Test-GiteeLegacyFeed $Tag) -and (Test-NativeFeed $root $tree)){
    Add-NativeFeed $files (Join-Path $cache "$tree/bin") (Join-Path $cache "download-$Tag-")
}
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
}

# Existing historical archives keep their original attachments. New feeds are stored separately.
$releaseNames=if($ArchiveOnly -and !$metadata.update_branch){$files.Keys}else{'Qige.exe'}
function Confirm-GiteeFiles([string]$base){
    foreach($name in $releaseNames){
        $copy=Join-Path $cache "gitee-$Tag-$name"
        Receive-UpdateFile "$base/$name" $files[$name] $copy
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
        } elseif($method -in 'POST','PATCH') {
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
            if($method -ne 'DELETE'){
                $response.Content.ReadAsStringAsync().GetAwaiter().GetResult() | ConvertFrom-Json
            }
        } finally {$response.Dispose()}
    } finally {$request.Dispose()}
}
try {
    $release=Send-GiteeRequest GET "/tags/$Tag"
    if(!$ArchiveOnly){
        # Gitee clients consume JSON plus the official release attachment.
        # A retry after an attachment failure reuses the published Git refs.
        $feed=Publish-UpdateFeed $root gitee $Tag $files "$url/raw" (Join-Path $cache "gitee-$Tag-") -MirrorCommit $commit
    }
    $notes="[下载 Qige.exe]($url/releases/download/$Tag/Qige.exe) · [查看源码]($url/tree/$Tag)`n`nSHA-256 $((Get-FileHash $files['Qige.exe']).Hash)"
    $summary = $metadata.changes | Where-Object tag_name -ceq $Tag | Select-Object -First 1
    if ($summary) { $notes = "$($summary.summary)`n`n$notes" }
    if (!$ArchiveOnly -and [version]$Tag.Substring(1) -ge [version]'3.2.221') {
        $notes += "`n`n如 3.2.220 及更早版本仅使用 Gitee 且无法检查更新，请改用自动或 GitHub，或下载本页 Qige.exe 覆盖一次。"
    }
    $details=@{tag_name=$Tag;name="Qige $Tag";body=$notes}
    if(!$release.id){
        $release=Send-GiteeRequest POST '' ($details+@{target_commitish=$commit;prerelease='true'})
    }
    if(!$release.id -or $release.tag_name -cne $Tag){throw 'Gitee release mismatch'}
    $id=$release.id
    foreach($name in $releaseNames){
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
    $attachments=@(Send-GiteeRequest GET "/$id/attach_files" | ForEach-Object { $_ })
    if($attachments.Count -ne 1 -or $attachments[0].name -cne 'Qige.exe'){throw 'Unexpected Gitee attachments. Existing files were preserved.'}
    Write-Host "Gitee Release: $url/releases/tag/$Tag"

    $refs=Invoke-MirrorGit ls-remote --refs gitee refs/heads/qige-updates refs/heads/main "refs/tags/$Tag"
    if($refs -cnotcontains "$feed`trefs/heads/qige-updates" -or $refs -cnotcontains "$commit`trefs/heads/main" -or
       $refs -cnotcontains "$commit`trefs/tags/$Tag"){throw 'Gitee branch or tag verification failed'}
    Write-Host "Gitee feed: $url/tree/qige-updates"
    if($CleanPrevious){
        Complete-GiteeCleanup $Tag $id (Join-Path $cache $tree) (Get-FileHash -LiteralPath $files['Qige.exe']).Hash
    }
} finally {$client.Dispose()}
