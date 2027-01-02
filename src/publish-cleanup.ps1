# Run the update client from the release snapshot without starting or installing the launcher.
function Confirm-UpdateDownloads([string]$build,[string]$previous,[string]$tag,[string]$hash) {
    $probe=Join-Path $build 'bin\Qige-Upgrade.exe'
    $binary=Join-Path $build 'bin\Qige.exe'
    if($tag -ceq 'v3.2.220'){
        # The published v220 probe only understands the retired text
        # manifest. Keep the immutable build intact and test both public
        # downloads with the replacement protocol in a separate directory.
        $checkDir=Join-Path $build 'release-check'
        & (Join-Path $PSScriptRoot 'build-upgrade-assistant.ps1') -OutDir $checkDir | Out-Host
        $probe=Join-Path $checkDir 'Qige-Upgrade.exe'
    }
    if ((Get-FileHash -LiteralPath $binary).Hash -ine $hash -or
        ('v'+(Get-Item -LiteralPath $binary).VersionInfo.ProductVersion) -cne $tag -or
        (Get-Item -LiteralPath $probe).VersionInfo.OriginalFilename -cne 'Qige-Upgrade.exe') {
        throw 'Invalid native update verification snapshot.'
    }
    for($attempt=1;$attempt -le 4;$attempt++){
        $manifest=Join-Path (Split-Path $build -Parent) "download-$tag-Qige-update.json"
        foreach($endpoint in 'https://raw.githubusercontent.com/ViolentDragon/startGeek/qige-updates','https://raw.giteeusercontent.com/silencedragon/start-geek/raw/qige-updates'){
            $check=Join-Path $build 'branch-manifest.json'
            Receive-UpdateFile "$endpoint/Qige-update.json?verify=$tag" $manifest $check
        }
        $process=Start-Process -FilePath $probe -ArgumentList @('--verify-published',('"'+$binary+'"')) -WindowStyle Hidden -PassThru -Wait
        if($process.ExitCode -eq 0){
            Write-Host "Verified public GitHub and Gitee native update downloads for $tag"
            return
        }
        if($attempt -eq 4){throw "Public update verification failed. Previous attachments preserved."}
        Start-Sleep -Seconds (10*$attempt)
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
