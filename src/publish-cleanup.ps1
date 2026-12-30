# Run the update client from the release snapshot without starting or installing the launcher.
function Confirm-UpdateDownloads([string]$build,[string]$previous,[string]$tag,[string]$hash) {
    $framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319'
    if(!(Test-Path $framework)){ $framework=Join-Path $env:WINDIR 'Microsoft.NET\Framework\v4.0.30319' }
    $probe=Join-Path $build 'VerifyRelease.exe'
    $source=Join-Path $build 'source\src'
    $core=@(& (Join-Path $source 'rust-resources.ps1') -CoreOnly)
    $refs=foreach($ref in 'WPF\WindowsBase.dll','WPF\PresentationCore.dll','WPF\PresentationFramework.dll','System.Xaml.dll','System.Runtime.Serialization.dll','System.Net.Http.dll'){
        '/reference:'+(Join-Path $framework $ref)
    }
    & (Join-Path $framework 'csc.exe') /nologo /target:exe /codepage:65001 "/out:$probe" @refs `
        @core "$source\NativeCore.cs" "$source\UpdateEngine.cs" "$source\AppUpdate.cs" "$source\UpdateDelta.cs" "$source\ReleaseVersion.cs" "$build\source\tests\VerifyRelease.cs"
    if($LASTEXITCODE){throw 'Update verification could not be compiled.'}
    foreach($site in 'GitHub','Gitee'){
        # Allow time for public metadata caches to catch up, never switch to another host.
        for($attempt=1;$attempt -le 4;$attempt++){
            & $probe $site $previous $tag $hash
            if($LASTEXITCODE -eq 0){break}
            if($attempt -eq 4){throw "Public update verification failed on $site. Previous attachments preserved."}
            Start-Sleep -Seconds (10*$attempt)
        }
    }
}

function Complete-GiteeCleanup([string]$tag,[long]$releaseId,[string]$build,[string]$hash) {
    # Get-NextReleaseTag only increments the patch. Never search back past a missing release.
    $version=[version]$tag.Substring(1)
    if($version.Build -le 0){return}
    $previous='v'+[version]::new($version.Major,$version.Minor,($version.Build-1))
    Confirm-UpdateDownloads $build $previous $tag $hash

    $old=Send-GiteeRequest GET "/tags/$previous"
    if($null -eq $old){Write-Host "No Gitee release for $previous";return}
    if($old.tag_name -cne $previous -or $old.prerelease -or $old.draft -or
       $old.id -cnotmatch '^[1-9][0-9]*$' -or $old.id -eq $releaseId){throw 'Unexpected previous Gitee release'}
    $path="/$($old.id)/attach_files"
    $removed=@{}
    # Read the first page repeatedly. A retry after a partial deletion sees only remaining files.
    while($true){
        $batch=@(Send-GiteeRequest GET $path | ForEach-Object { $_ })
        if(!$batch.Count){break}
        $latest=Send-GiteeRequest GET '/latest'
        if($latest.id -ne $releaseId -or $latest.tag_name -cne $tag -or $latest.prerelease -or
           'Qige.exe' -cnotin $latest.assets.name){throw 'Latest Gitee release changed. Cleanup stopped.'}
        foreach($file in $batch){
            if($file.id -cnotmatch '^[1-9][0-9]*$' -or $removed.ContainsKey($file.id)){throw 'Unexpected Gitee attachment ID'}
            $removed.Add($file.id,$true)
        }
        foreach($file in $batch){
            Send-GiteeRequest DELETE "$path/$($file.id)"
            Write-Host "Removed Gitee $previous attachment $($file.name)"
        }
    }
    Write-Host "Verified no uploaded attachments remain on Gitee $previous"
}
