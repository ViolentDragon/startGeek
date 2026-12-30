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

function Publish-UpdateFeed([string]$root,[ValidateSet('origin','gitee')][string]$remote,
    [string]$tag,$files,[string]$raw,[string]$prefix) {
    function Invoke-FeedGit {
        $result=& git -C $root @args
        if($LASTEXITCODE){throw "Update branch operation failed: $remote $($args[0])"}
        $result
    }
    $branch='refs/heads/qige-updates'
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
        Invoke-FeedGit push $remote "${feed}:$branch" | Out-Host
    }
    if((Invoke-FeedGit ls-remote --refs $remote $branch) -cne "$feed`t$branch"){throw "Unexpected $remote update branch"}
    foreach($name in $names){
        Receive-UpdateFile "$raw/$feed/$name" $files[$name] "$prefix$name"
        Write-Host "Verified $name on $remote update branch"
    }
    return $feed
}
