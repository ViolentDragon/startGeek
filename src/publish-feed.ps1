# Keep the update branch independent of main, the index and the release page.
function Receive-UpdateFile([string]$uri,[string]$original,[string]$destination) {
    $hash=(Get-FileHash -LiteralPath $original).Hash
    for($attempt=1;$attempt -le 3;$attempt++) {
        try {
            Invoke-WebRequest -UseBasicParsing -Uri $uri -OutFile $destination -TimeoutSec 360
            if((Get-FileHash -LiteralPath $destination).Hash -cne $hash){throw "Download mismatch: $uri"}
            return
        } catch {
            if($attempt -eq 3){throw}
            Start-Sleep -Seconds (2*$attempt)
        }
    }
}

function Invoke-UpdateTransport([string]$repository,[string]$remote){
    # Keep binary deltas together for the mirror. These options apply to a
    # single push and never change the user's local or global Git settings.
    $pack=@()
    if($remote -ceq 'gitee' -and $args[0] -ceq 'push'){
        $pack=@('-c','pack.threads=1','-c','pack.window=64','-c','pack.compression=9')
    }
    $result=& git -C $repository @pack @args
    if($LASTEXITCODE){throw "Update branch operation failed: $remote $($args[0])"}
    $result
}

function Publish-UpdateFeed([string]$root,[ValidateSet('origin','gitee')][string]$remote,
    [string]$tag,$files,[string]$raw,[string]$prefix,[string]$MirrorCommit) {
    function Invoke-FeedGit {
        if($args[0] -in 'ls-remote','fetch','push'){
            return Invoke-UpdateTransport $root $remote @args
        }
        $result=& git -C $root @args
        if($LASTEXITCODE){throw "Update branch operation failed: $remote $($args[0])"}
        $result
    }
    $branch='refs/heads/qige-updates'
    if($MirrorCommit) {
        if($remote -cne 'gitee' -or $MirrorCommit -cnotmatch '^[0-9a-f]{40}$' -or
           $tag -cnotmatch '^v\d+\.\d+\.\d+$' -or (Invoke-FeedGit rev-parse --verify "refs/tags/$tag") -cne $MirrorCommit){
            throw 'Unexpected Gitee source commit or tag'
        }
    }
    $parent=Invoke-FeedGit ls-remote --refs $remote $branch
    $parents=@()
    if($parent) {
        $parent=$parent.Split("`t")[0]
        Invoke-FeedGit fetch --no-write-fetch-head --no-tags $remote $branch | Out-Host
        $old=(Invoke-FeedGit show "${parent}:Qige-update.json") | ConvertFrom-Json
        if([version]$old.tag_name.Substring(1) -gt [version]$tag.Substring(1)){throw "Refusing to downgrade $remote"}
        $parents=@('-p',$parent)
    }
    $names=@($files.Keys | Where-Object { $_ -cne 'Qige.exe' })
    if($names -cnotcontains 'Qige-update.json' -or $names -cnotcontains 'Qige-Upgrade.exe'){throw 'Incomplete update files'}
    $entries=foreach($name in $names){
        if($name -cnotmatch '^Qige(-from-v\d+\.\d+\.\d+\.delta|-Upgrade\.exe|-update\.json|-Native(?:\.txt|-[0-9]{2}\.bin))$'){throw "Unexpected update file: $name"}
        $blob=Invoke-FeedGit hash-object -w --no-filters -- $files[$name]
        "100644 blob $blob`t$name"
    }
    # PowerShell pipelines on Windows append CR to filenames passed to mktree.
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
        $tree=$writer.StandardOutput.ReadToEnd().Trim()
        $writer.WaitForExit()
        if($writer.ExitCode -ne 0){throw 'Could not build update file tree'}
    } finally { $writer.Dispose() }
    if(Compare-Object $names @(Invoke-FeedGit ls-tree --name-only $tree) -CaseSensitive){throw 'Incorrect feed filenames'}
    $feed=$parent
    if(!$parent -or (Invoke-FeedGit rev-parse "$parent^{tree}") -ne $tree){
        if($parent -and $old.tag_name -ceq $tag){throw "Existing $remote feed for $tag has different contents"}
        $feed=Invoke-FeedGit commit-tree $tree @parents -m "Verified Qige update files for $tag"
    }
    if($MirrorCommit) {
        # Publish the mirror in a single transaction. A rejected tag or a
        # non-fast-forward branch must leave the other two refs untouched.
        $main='refs/heads/main'
        $tagRef="refs/tags/$tag"
        $expected=@("$MirrorCommit`t$main","$MirrorCommit`t$tagRef","$feed`t$branch")
        $refs=@(Invoke-FeedGit ls-remote --refs $remote $main $tagRef $branch)
        if(Compare-Object $expected $refs -CaseSensitive){
            Invoke-FeedGit push --atomic $remote "${MirrorCommit}:$main" "${MirrorCommit}:$tagRef" "${feed}:$branch" | Out-Host
            $refs=@(Invoke-FeedGit ls-remote --refs $remote $main $tagRef $branch)
            if(Compare-Object $expected $refs -CaseSensitive){throw 'Unexpected Gitee branch or tag after push'}
        }
    } elseif($feed -cne $parent) {
        Invoke-FeedGit push $remote "${feed}:$branch" | Out-Host
    }
    if(!$MirrorCommit -and (Invoke-FeedGit ls-remote --refs $remote $branch) -cne "$feed`t$branch"){throw "Unexpected $remote update branch"}
    foreach($name in $names){
        Receive-UpdateFile "$raw/$feed/$name" $files[$name] "$prefix$name"
        Write-Host "Verified $name on $remote update branch"
    }
    return $feed
}
