# Use two bare Git databases and local ref transactions. No Git transport,
# network, credentials, release API or personal Git configuration.
$ErrorActionPreference='Stop'
$project=Split-Path $PSScriptRoot -Parent
. (Join-Path $project 'src/publish-feed.ps1')
$base=[IO.Path]::GetFullPath((Join-Path $PSScriptRoot 'verify'))
$fixture=[IO.Path]::GetFullPath((Join-Path $base ('mirror-'+[guid]::NewGuid().ToString('N'))))
$work=Join-Path $fixture 'work'
$mirror=Join-Path $fixture 'gitee.git'
$origin=Join-Path $fixture 'origin.git'
$isolated=@{
    GIT_ALLOW_PROTOCOL='none'
    GIT_CONFIG_GLOBAL=(Join-Path $fixture 'empty.gitconfig')
    GIT_CONFIG_NOSYSTEM='1'
    GIT_CONFIG_COUNT='0'
    GIT_CONFIG_PARAMETERS=$null
}
$saved=@{}
$state=@{ Fail=$false; Verified=0; Pushes=0; SupportsAtomic=$true }

function Invoke-FixtureGit {
    $output=& git @args
    if($LASTEXITCODE){throw "Fixture Git failed: $($args[0])"}
    $output
}
function Assert-Fixture($condition,[string]$label){
    if(!$condition){throw $label}
    Write-Host "PASS $label"
}
function Invoke-UpdateTransport([string]$repository,[string]$remote){
    if($repository -cne $work -or $remote -cnotin 'gitee','origin'){throw 'Unexpected repository'}
    $bare=Join-Path $fixture "$remote.git"
    switch($args[0]){
        'ls-remote' {
            if($args[1] -cne '--refs' -or $args[2] -cne $remote){throw 'Unexpected list command'}
            $refs=$args[3..($args.Length-1)]
            return Invoke-FixtureGit --git-dir $bare for-each-ref '--format=%(objectname)%09%(refname)' @refs
        }
        'fetch' {
            # The bare fixtures read the same objects as the test work tree.
            if($args[3] -cne $remote -or $args[4] -cne 'refs/heads/qige-updates'){throw 'Unexpected fetch'}
            return
        }
        'push' {
            $state.Pushes++
            if($remote -ceq 'gitee'){
                if($args.Length -ne 6 -or $args[1] -cne '--atomic' -or $args[2] -cne $remote){throw 'Expected one atomic transaction'}
                if(!$state.SupportsAtomic){throw 'Atomic operation failed'}
                $specs=$args[3..5]
            } else {
                if($args.Length -ne 3 -or $args[1] -cne $remote){throw 'Unexpected GitHub push'}
                $specs=@($args[2])
            }
            $commands=foreach($spec in $specs){
                if($spec -cnotmatch '^([0-9a-f]{40}):(refs/(?:heads/(?:main|qige-updates)|tags/v\d+\.\d+\.\d+))$'){
                    throw "Refusing force or unexpected ref: $spec"
                }
                $id=$Matches[1]
                $ref=$Matches[2]
                if($ref.StartsWith('refs/tags/')){"create $ref $id"}else{"update $ref $id"}
            }
            $txn=[Diagnostics.Process]::new()
            $txn.StartInfo=[Diagnostics.ProcessStartInfo]::new('git','update-ref --stdin')
            $txn.StartInfo.WorkingDirectory=$bare
            $txn.StartInfo.UseShellExecute=$false
            $txn.StartInfo.CreateNoWindow=$true
            $txn.StartInfo.RedirectStandardInput=$true
            $txn.StartInfo.RedirectStandardError=$true
            try {
                [void]$txn.Start()
                $txn.StandardInput.Write(($commands -join "`n")+"`n")
                $txn.StandardInput.Close()
                $failure=$txn.StandardError.ReadToEnd()
                $txn.WaitForExit()
                if($txn.ExitCode){throw "Ref transaction operation failed: $failure"}
            } finally {$txn.Dispose()}
        }
        default {throw 'Unexpected transport operation'}
    }
}
function Receive-UpdateFile([string]$uri,[string]$original,[string]$destination){
    if($state.Fail){throw 'Simulated interrupted verification'}
    if($uri -cnotmatch '^fixture/(gitee|origin)/([a-f0-9]{40})/([^/]+)$'){throw 'Unpinned download'}
    $bare=Join-Path $fixture ($Matches[1]+'.git')
    $feed=$Matches[2]
    $name=$Matches[3]
    if((Invoke-FixtureGit --git-dir $bare rev-parse refs/heads/qige-updates) -cne $feed -or
       (Invoke-FixtureGit --git-dir $bare rev-parse "${feed}:$name") -cne (Invoke-FixtureGit hash-object --no-filters -- $original)){
        throw "Unexpected feed file $name"
    }
    $state.Verified++
}
function New-FixtureVersion([string]$version){
    [IO.File]::WriteAllText($files['Qige-update.json'],('{"tag_name":"'+$version+'"}'))
    Invoke-FixtureGit -C $work commit --quiet --allow-empty -m $version
    Invoke-FixtureGit -C $work tag --no-sign $version
    Invoke-FixtureGit -C $work rev-parse HEAD
}
function Invoke-FixtureMirror([string]$version,[string]$id,[string]$expectedFailure){
    try {
        $published=Publish-UpdateFeed $work gitee $version $files 'fixture/gitee' 'unused' -MirrorCommit $id
    } catch {
        if($expectedFailure -and $_.Exception.Message.Contains($expectedFailure)){return}
        throw
    }
    if($expectedFailure){throw "Missing failure: $expectedFailure"}
    return $published
}
function Get-FixtureRefs {
    (Invoke-FixtureGit --git-dir $mirror show-ref) -join "`n"
}

try {
    if($env:GIT_DIR -or $env:GIT_WORK_TREE -or $env:GIT_COMMON_DIR){throw 'Refusing an external Git work tree'}
    [void][IO.Directory]::CreateDirectory($fixture)
    [IO.File]::WriteAllText($isolated.GIT_CONFIG_GLOBAL,'')
    foreach($key in $isolated.Keys){
        $saved[$key]=[Environment]::GetEnvironmentVariable($key)
        [Environment]::SetEnvironmentVariable($key,$isolated[$key])
    }
    foreach($repo in $mirror,$origin){Invoke-FixtureGit init --quiet --bare --initial-branch=main $repo}
    Invoke-FixtureGit init --quiet --initial-branch=main $work
    Invoke-FixtureGit -C $work config user.name 'Mirror test'
    Invoke-FixtureGit -C $work config user.email 'mirror@example.invalid'
    Invoke-FixtureGit -C $work config commit.gpgSign false
    foreach($bare in $mirror,$origin){
        [IO.File]::WriteAllText((Join-Path $bare 'objects/info/alternates'),"../../work/.git/objects`n")
    }
    $files=[ordered]@{}
    foreach($name in 'Qige.exe','Qige-Upgrade.exe','Qige-update.json','Qige-Native.txt','Qige-Native-00.bin'){
        $files[$name]=Join-Path $fixture $name
        [IO.File]::WriteAllText($files[$name],$name)
    }
    $first=New-FixtureVersion 'v3.2.1'
    $state.Fail=$true
    Invoke-FixtureMirror 'v3.2.1' $first 'Simulated interrupted verification'
    $before=Get-FixtureRefs
    Assert-Fixture ($state.Pushes -eq 1 -and
        (Invoke-FixtureGit --git-dir $mirror rev-parse main) -ceq $first -and
        (Invoke-FixtureGit --git-dir $mirror rev-parse v3.2.1) -ceq $first) 'one push creates main, tag and feed'
    $state.Fail=$false
    $feed=Invoke-FixtureMirror 'v3.2.1' $first
    Assert-Fixture ($state.Pushes -eq 1 -and (Get-FixtureRefs) -ceq $before -and
        $state.Verified -eq 4 -and (Invoke-FixtureGit --git-dir $mirror ls-tree --name-only $feed) -cnotcontains 'Qige.exe') 'retry only rechecks the original feed and excludes Qige.exe'
    [IO.File]::AppendAllText($files['Qige-Native.txt'],'changed')
    Invoke-FixtureMirror 'v3.2.1' $first 'different contents'
    $next=New-FixtureVersion 'v3.2.2'
    Invoke-FixtureMirror 'v3.2.2' $first 'Unexpected Gitee source'
    Assert-Fixture ($state.Pushes -eq 1) 'content and tag mismatches are rejected before pushing'
    $state.SupportsAtomic=$false
    Invoke-FixtureMirror 'v3.2.2' $next 'operation failed'
    Assert-Fixture ((Get-FixtureRefs) -ceq $before) 'a server without atomic push leaves all refs untouched'
    $state.SupportsAtomic=$true
    $second=Invoke-FixtureMirror 'v3.2.2' $next
    Assert-Fixture ((Invoke-FixtureGit --git-dir $mirror rev-parse "$second^") -ceq $feed -and
        (Invoke-FixtureGit --git-dir $mirror rev-parse main) -ceq $next -and
        (Invoke-FixtureGit --git-dir $mirror rev-parse v3.2.2) -ceq $next) 'all refs advance and the previous feed remains the parent'
    Invoke-FixtureMirror 'v3.2.1' $first 'Refusing to downgrade'
    $conflict=New-FixtureVersion 'v3.2.3'
    Invoke-FixtureGit --git-dir $mirror update-ref refs/tags/v3.2.3 $first
    $before=Get-FixtureRefs
    Invoke-FixtureMirror 'v3.2.3' $conflict 'operation failed'
    Assert-Fixture ((Get-FixtureRefs) -ceq $before) 'a rejected tag also blocks both branches'
    $github=Publish-UpdateFeed $work origin 'v3.2.3' $files 'fixture/origin' 'unused'
    Assert-Fixture ((Invoke-FixtureGit --git-dir $origin show-ref) -ceq "$github refs/heads/qige-updates") 'the GitHub feed remains independent'
    $bridge=New-FixtureVersion 'v3.2.221'
    $legacy=Invoke-FixtureMirror 'v3.2.221' $bridge
    Assert-Fixture ((Invoke-FixtureGit --git-dir $mirror ls-tree --name-only $legacy) -ccontains 'Qige-Native-00.bin') 'last Gitee upgrade for text clients'
    $next=New-FixtureVersion 'v3.2.222'
    $files['Qige-from-v3.2.221.delta']=$files['Qige.exe']
    Invoke-FixtureMirror 'v3.2.222' $next 'single Qige.exe asset'
    $files.Remove('Qige-from-v3.2.221.delta')
    $json=Invoke-FixtureMirror 'v3.2.222' $next
    $names=@(Invoke-FixtureGit --git-dir $mirror ls-tree --name-only $json)
    Assert-Fixture ($names.Count -eq 2 -and $names -ccontains 'Qige-update.json' -and $names -ccontains 'Qige-Upgrade.exe' -and
        (Invoke-FixtureGit --git-dir $mirror rev-parse "$json^") -ceq $legacy) 'new Gitee feed omits duplicate binaries and preserves its parent'
    $gh=Publish-UpdateFeed $work origin 'v3.2.222' $files 'fixture/origin' 'unused'
    Assert-Fixture ((Invoke-FixtureGit --git-dir $origin ls-tree --name-only $gh) -ccontains 'Qige-Native-00.bin') 'GitHub clients retain the full chunk feed'
} finally {
    foreach($key in $saved.Keys){[Environment]::SetEnvironmentVariable($key,$saved[$key])}
    if((Split-Path -Parent $fixture) -ceq $base -and (Split-Path -Leaf $fixture) -cmatch '^mirror-[a-f0-9]{32}$' -and
        (Test-Path -LiteralPath $fixture) -and (Get-Item -LiteralPath $fixture).FullName -ceq $fixture){
        Remove-Item -LiteralPath $fixture -Recurse -Force
    }
}
