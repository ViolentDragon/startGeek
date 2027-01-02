# Exercise the publisher with real builds and Git pushes to a temporary local bare repository.
$ErrorActionPreference = 'Stop'
$project = Split-Path $PSScriptRoot -Parent
& (Join-Path $PSScriptRoot 'test-publish-cleanup.ps1')
& (Join-Path $PSScriptRoot 'test-publish-mirror.ps1')
. (Join-Path $project 'publish.ps1')
$DeltaWaitSeconds=60 # Allow the small fixture patches to finish on slow runners.
$tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath())
$fixture = Join-Path $tempRoot ('qige-release-' + [guid]::NewGuid().ToString('N'))
$root = Join-Path $fixture 'main'
$remoteUrl = Join-Path $fixture 'remote.git'
$cache = Join-Path $root '.publish'
[void][IO.Directory]::CreateDirectory($cache)
$state = @{ Releases = @{}; Files = @{}; FailDownload = $false; Latest = '' }

function Assert-That($condition, [string]$label) {
    if (!$condition) { throw $label }
    Write-Host "PASS $label"
}
function Get-ApiHeaders { return @{} }
function Sync-GiteeRelease([string]$tag) {
    if ($state.FailMirror) { throw 'Simulated mirror interruption' }
    Assert-That ($state.Latest -ceq $tag -and (Test-Path (Join-Path $cache "download-$tag.exe"))) "mirror receives verified $tag"
    $state.Mirrored = $tag
}
$gitNetwork = ${function:Invoke-GitNetwork}
function Invoke-GitNetwork {
    if ($state.FailPush -and $args[0] -eq 'push') { throw 'Simulated interrupted push' }
    & $gitNetwork @args
}
function Find-Release($tag, $headers) { return $state.Releases[$tag] }
function Send-ReleaseJson($method, $uri, $values, $headers) {
    if ($method -eq 'Post') {
        $tag = $values.tag_name
        $release = [pscustomobject]@{ id=$tag; draft=$true; assets=@(); body=$values.body; html_url="fixture:$tag" }
        $state.Releases.Add($tag, $release)
    } else {
        $tag = $uri.Split('/')[-1]
        $release = $state.Releases[$tag]
        if ($values.ContainsKey('draft')) { $release.draft = $values.draft }
        $release.body = $values.body
        if ($values.make_latest -eq 'true') { $state.Latest = $tag }
    }
    return $release
}
function Invoke-RestMethod($method, $uri, $headers, $inFile, $contentType, $timeoutSec) {
    if ($uri -eq $api) { return @{ permissions=@{push=$true}; private=$false } }
    if ($method -ne 'Post' -or $uri -notmatch '/releases/(v[0-9]+\.[0-9]+\.[0-9]+)/assets\?name=(Qige\.exe)$') { throw "Unexpected HTTP call: $uri" }
    $tag = $Matches[1]
    $name = $Matches[2]
    $id = "$tag-$name"
    if ($state.Files.ContainsKey($id)) { throw "Duplicate upload: $id" }
    $asset = [pscustomobject]@{ id=$id; name=$name; state='uploaded'; size=(Get-Item -LiteralPath $inFile).Length; digest="sha256:$(Get-Sha256 $inFile)"; browser_download_url="fixture/$id" }
    $state.Files[$id] = $inFile
    $state.Releases[$tag].assets += $asset
    return $asset
}
function Invoke-WebRequest([switch]$UseBasicParsing, $uri, $headers, $outFile, $timeoutSec) {
    if ($state.FailDownload) { throw 'Simulated interrupted download' }
    if ($uri -cmatch '^https://raw\.githubusercontent\.com/ViolentDragon/startGeek/([a-f0-9]{40})/([^/]+)$') {
        $feed=$Matches[1]; $name=$Matches[2]
        if($feed -cne (Invoke-Git --git-dir $remoteUrl rev-parse refs/heads/qige-updates)){throw 'Feed not pinned'}
        if($state.FailFeed){throw 'Simulated update branch interruption'}
        $zip=Join-Path $cache 'feed.zip'
        Invoke-Git --git-dir $remoteUrl archive --format=zip "--output=$zip" $feed -- $name
        $archive=[IO.Compression.ZipFile]::OpenRead($zip)
        try { [IO.Compression.ZipFileExtensions]::ExtractToFile($archive.GetEntry($name),$outFile,$true) }
        finally { $archive.Dispose() }
        return
    }
    [IO.File]::Copy($state.Files[$uri.Split('/')[-1]], $outFile, $true)
}

Push-Location -LiteralPath $root
try {
    $wrapperDir = Join-Path $fixture 'one click'
    [void][IO.Directory]::CreateDirectory($wrapperDir)
    Copy-Item -LiteralPath (Join-Path $project 'publish.cmd') -Destination $wrapperDir
    [IO.File]::WriteAllText((Join-Path $wrapperDir 'publish.ps1'), 'param([string]$Message); if ($Message -ceq "two words") { exit 0 } else { exit 7 }')
    & (Join-Path $wrapperDir 'publish.cmd') -Message 'two words'
    Assert-That ($LASTEXITCODE -eq 0) 'one-click wrapper finds the publisher and forwards quoted arguments'
    & (Join-Path $wrapperDir 'publish.cmd') -Message 'error'
    Assert-That ($LASTEXITCODE -eq 7) 'wrapper preserves failure status'
    Assert-That ((Get-NextReleaseTag 'v3.2.9') -eq 'v3.2.10') 'patch numbers advance across digit boundaries'
    Assert-That ((Get-NextReleaseTag '') -eq 'v3.2.4') 'an empty tag list continues from the v3.2.3 baseline'
    Invoke-Git init --bare --initial-branch=main $remoteUrl
    Invoke-Git init --initial-branch=main
    Invoke-Git config user.name 'Release test'
    Invoke-Git config user.email 'release@example.invalid'
    Invoke-Git config commit.gpgSign false
    Invoke-Git remote add origin $remoteUrl
    foreach ($path in $paths) {
        if ($path -eq 'tests') {
            [void][IO.Directory]::CreateDirectory((Join-Path $root 'tests'))
            Copy-Item -LiteralPath $PSCommandPath -Destination (Join-Path $root 'tests/test-publish.ps1')
        } else {
            Copy-Item -LiteralPath (Join-Path $project $path) -Destination $root -Recurse
        }
    }
    $config=Join-Path $root 'publish.config.json'
    [IO.File]::WriteAllText($config,'{"deltaVersions":3}')
    # Exercise resource versions, native toolchain, packaging and retry logic
    # without rebuilding the UI for each synthetic historical version.
    foreach ($entry in 'main.rs','assistant.rs') {
        [IO.File]::WriteAllText((Join-Path $root "src\native\$entry"),'#[no_mangle] pub extern "C" fn main() -> i32 { 0 }')
    }
    # The synthetic launcher above has no embedded archives. Produce an
    # empty alignment object in this fixture only. The real launcher and
    # NativeTest always validate both archives during the link step.
    [IO.File]::WriteAllText((Join-Path $root 'src\native\asset_layout.rs'), @'
use std::path::Path;
pub fn prepare(dir: &Path, _: &Path, verify: bool) {
    if !verify {
        std::fs::write(dir.join("align.s"), ".text\n").unwrap();
    }
}
'@)
    [IO.File]::WriteAllLines((Join-Path $root 'src\native\notes.rs'),[string[]]@('const NOTES: &[(&str, &str)] = &[','];'))
    Invoke-Git add -A
    Invoke-Git commit -m 'Fixture with historical tags'
    Invoke-Git tag v3.2.3
    Invoke-Git tag v1.5.0
    $state.Releases['v3.2.3'] = @{draft=$false; assets=@(@{name='Qige.exe'; state='uploaded'})}
    Invoke-Git push --set-upstream --tags origin main

    $state.FailMirror = $true
    $ReleaseNotes='优化软件搜索'
    try { Publish-Changes; throw 'Expected a failed mirror' }
    catch { if ($_.Exception.Message -ne 'Simulated mirror interruption') { throw } }
    $mirrorHead = Invoke-Git rev-parse HEAD
    $ReleaseNotes=''
    $state.FailMirror = $false
    Publish-Changes
    Assert-That ($state.Mirrored -ceq 'v3.2.4' -and (Invoke-Git rev-parse HEAD) -ceq $mirrorHead) 'retry synchronizes the same release without an extra commit'
    Assert-That ($state.Latest -eq 'v3.2.4') 'continues the published v3.2.3 release as v3.2.4'
    $stamp = Get-SourceStamp
    Publish-Changes -OnlyIfChanged
    Assert-That ($state.Releases.Count -eq 2 -and (Get-SourceStamp) -ceq $stamp) 'idle watch does not allocate a version'
    $StagedOnly=$true
    Add-Content -LiteralPath README.md -Value 'Unrelated working change'
    try { Publish-Changes } finally { $StagedOnly=$false }
    Assert-That ((Invoke-Git diff --name-only) -ceq 'README.md' -and !(Invoke-Git diff --cached --name-only)) 'staged-only publication preserves unrelated edits'
    Assert-That ($state.Latest -eq 'v3.2.5') 'the next manual publish is v3.2.5'
    Add-Content -LiteralPath README.md -Value 'Fixture edit'
    $state.FailDownload = $true
    try { Publish-Changes; throw 'Expected a failed verification' }
    catch { if ($_.Exception.Message -ne 'Simulated interrupted download') { throw } }
    $failedCommit = Invoke-Git rev-parse HEAD
    $state.FailDownload = $false
    Publish-Changes
    Assert-That ($state.Latest -eq 'v3.2.6' -and (Invoke-Git rev-parse HEAD) -ceq $failedCommit) 'retry finishes the same release and verifies its download'
    $state.FailPush = $true
    try { Publish-Changes; throw 'Expected a failed push' }
    catch { if ($_.Exception.Message -ne 'Simulated interrupted push') { throw } }
    $unpublished = Invoke-Git rev-parse HEAD
    Add-Content -LiteralPath README.md -Value 'Later change'
    Invoke-Git add -- README.md
    Invoke-Git commit -m 'An edit made between release attempts'
    $state.FailPush = $false
    Publish-Changes
    Assert-That ((Invoke-Git rev-list -n 1 v3.2.7) -ceq $unpublished -and $state.Latest -ceq 'v3.2.8') 'failed push resumes its snapshot and publishes later edits as the following version'
    # A missing or damaged base must not suppress a valid patch for a newer one.
    $receipt=Join-Path $cache 'download-v3.2.7-Qige-update.json'
    $saved=[IO.File]::ReadAllBytes($receipt)
    [IO.File]::WriteAllText($receipt,'{}')
    [IO.File]::Delete((Join-Path $cache 'download-v3.2.6-Qige-update.json'))
    foreach ($tag in 'v3.2.9','v3.2.10') {
        Publish-Changes
        Assert-That ($state.Latest -ceq $tag) "next published release is $tag"
        if ($tag -eq 'v3.2.9') {
            $partial=Get-Content -Raw -LiteralPath (Join-Path $cache "download-$tag-Qige-update.json") | ConvertFrom-Json
            Assert-That (($partial.assets.name -join ',') -ceq 'Qige.exe,Qige-from-v3.2.8.delta') 'keep the valid patch when two bases are unavailable'
            [IO.File]::WriteAllBytes($receipt,$saved)
        }
    }
    $localHead = Invoke-Git rev-parse HEAD
    $remoteTag = Invoke-Git --git-dir $remoteUrl rev-parse refs/tags/v3.2.10
    Assert-That ($remoteTag -ceq $localHead -and (Invoke-Git --git-dir $remoteUrl rev-parse main) -ceq $localHead) 'remote tag and branch match the published source'
    Assert-PackageVersion (Join-Path $cache 'download-v3.2.10.exe') 'v3.2.10'
    $names = $state.Releases['v3.2.10'].assets | ForEach-Object { $_.name }
    Assert-That (($names -join ',') -ceq 'Qige.exe') 'the only release attachment is Qige.exe'
    $feedNames=Invoke-Git --git-dir $remoteUrl ls-tree --name-only refs/heads/qige-updates
    Assert-That (($feedNames -join ',') -ceq 'Qige-Upgrade.exe,Qige-from-v3.2.7.delta,Qige-from-v3.2.8.delta,Qige-from-v3.2.9.delta,Qige-update.json') 'assistant and three patches are separate from the launcher'
    $manifest=Get-Content -Raw -LiteralPath (Join-Path $cache 'download-v3.2.10-Qige-update.json') | ConvertFrom-Json
    Assert-That ($manifest.tag_name -ceq 'v3.2.10' -and $manifest.assets.Count -eq 4 -and
        $manifest.assets[0].digest -eq "sha256:$(Get-Sha256 (Join-Path $cache 'download-v3.2.10.exe'))" -and
        $manifest.assets[1].browser_download_url -ceq "$rawGitHub/qige-updates/Qige-from-v3.2.9.delta") 'fallback manifest lists only the matching full package and three deltas'
    foreach ($previous in 'v3.2.7','v3.2.8','v3.2.9') {
        $patch = Join-Path $cache "download-v3.2.10-Qige-from-$previous.delta"
        Assert-Delta (Join-Path $cache "download-$previous.exe") $patch (Get-Sha256 (Join-Path $cache 'download-v3.2.10.exe'))
        Assert-That ((Get-Item -LiteralPath $patch).Length -lt (Get-Item -LiteralPath (Join-Path $cache 'download-v3.2.10.exe')).Length) "downloaded delta from $previous restores the new version and is smaller than the full program"
    }
    Assert-That ((Invoke-Git tag --list v3.2.3) -and (Invoke-Git tag --list v1.5.0)) 'historical tags remain in place'

    $tool=Join-Path $cache 'download-v3.2.10-Qige-Upgrade.exe'
    Assert-PackageVersion $tool 'v3.2.10'
    Assert-That ((Get-Item -LiteralPath $tool).VersionInfo.OriginalFilename -ceq 'Qige-Upgrade.exe' -and
        $state.Releases['v3.2.10'].body.Contains('立即更新') -and
        $state.Releases['v3.2.10'].body.Contains('/archive/refs/tags/v3.2.10.zip') -and
        !$state.Releases['v3.2.10'].body.Contains('Qige-Upgrade.exe')) 'release notes only link the launcher and source'
    Assert-That ((Get-Sha256 $tool) -eq (Get-Sha256 (Join-Path $cache "$(Invoke-Git rev-parse 'HEAD^{tree}')/bin/Qige-Upgrade.exe"))) 'downloaded assistant matches the build'

    # Simulate an expensive native call only in the isolated publisher copy.
    $slowFixture=Join-Path $fixture 'slow-worker.ps1'
    $startWorker = ${function:Start-DeltaBuild}
    [IO.File]::WriteAllText($slowFixture,@'
param($target,$cache,$tag)
[IO.File]::WriteAllText((Join-Path $cache "$tag-$PID.delta.part"),'incomplete')
Start-Sleep -Seconds 60
'@)
    function Start-DeltaBuild($tag,$exe,$bases) {
        $info = [Diagnostics.ProcessStartInfo]::new((Get-Process -Id $PID).Path)
        $info.UseShellExecute=$false
        $info.CreateNoWindow=$true
        $info.Arguments='-NoProfile -NonInteractive -File "'+$slowFixture+'" "'+$exe+'" "'+$cache+'" '+$tag
        [Diagnostics.Process]::Start($info)
    }
    $stopWorker = ${function:Stop-DeltaBuild}
    function Stop-DeltaBuild($worker,$seconds,$tag) {
        if ($worker) {
            $timer=[Diagnostics.Stopwatch]::StartNew()
            & $stopWorker $worker $seconds $tag
            $state.WaitSeconds=$timer.Elapsed.TotalSeconds
        }
    }
    $DeltaWaitSeconds=1
    $StagedOnly=$true
    $state.FailFeed=$true
    try { Publish-Changes; throw 'Expected update branch failure' }
    catch { if ($_.Exception.Message -ne 'Simulated update branch interruption') { throw } }
    finally { $StagedOnly=$false }
    $feedCommit=Invoke-Git --git-dir $remoteUrl rev-parse refs/heads/qige-updates
    Assert-That ($null -ne $state.WaitSeconds -and $state.WaitSeconds -lt 5 -and
        !(Get-ChildItem -LiteralPath $cache -Filter '*.delta.part')) 'one shared timeout stops the worker and cleans up partial output'
    $full=Get-Content -Raw -LiteralPath (Join-Path $cache 'v3.2.11-Qige-update.json') | ConvertFrom-Json
    Assert-That ($full.assets.Count -eq 1 -and $full.assets[0].name -ceq 'Qige.exe') 'slow patches fall back to the verified full package'
    Set-Item -Path Function:Start-DeltaBuild -Value $startWorker
    $DeltaWaitSeconds=60
    $state.FailFeed=$false
    Publish-Changes
    Assert-That ($state.Mirrored -ceq 'v3.2.11' -and $feedCommit -ceq (Invoke-Git --git-dir $remoteUrl rev-parse refs/heads/qige-updates)) 'feed retry verifies the original commit and version'
    Assert-That (@(Get-DeltaBases 'v3.2.12' 1).Count -eq 1 -and @(Get-DeltaBases 'v3.2.12' 4).Count -eq 4) 'configurable history can exceed three bases'
    [IO.File]::WriteAllText($config,'{"deltaVersions":0,"releaseNotes":{"v3.2.3":"修复窗口预览。新增更新日志。","v3.2.5":"优化更新日志的阅读体验。日志默认收起。","v3.2.6":"调整发布脚本","v3.2.99":"未发布"}}')
    $state.Scanned=$false
    function Get-DeltaBases { $state.Scanned=$true }
    $Message='内部构建调整和日志修改'
    $ReleaseNotes='优化顶栏图标'
    Publish-Changes
    $full=Get-Content -Raw -LiteralPath (Join-Path $cache 'download-v3.2.12-Qige-update.json') | ConvertFrom-Json
    Assert-That (!$state.Scanned -and $full.assets.Count -eq 1 -and $full.assets[0].name -ceq 'Qige.exe' -and
        !(Invoke-Git --git-dir $remoteUrl ls-tree -r --name-only qige-updates | Where-Object { $_ -like '*.delta' })) 'zero skips base scans and publishes only a full package'
    Assert-That ($full.change_format -ceq 'product' -and ($full.changes.tag_name -join ',') -ceq 'v3.2.12,v3.2.4,v3.2.3') 'keep historical product releases across retries and skip internal-only versions'
    Assert-That (($full.changes.summary -join ',') -ceq '优化顶栏图标,优化软件搜索,修复窗口预览。') 'skip changelog and pipeline notes, preserving unrelated fixes'
    Assert-That ($state.Releases['v3.2.12'].body.Contains($ReleaseNotes) -and !$state.Releases['v3.2.12'].body.Contains($Message)) 'release page uses the public note, not the commit subject'
    $ReleaseNotes='优化更新日志，升级后仍可查看历次新增功能、体验优化和问题修复。'
    Publish-Changes
    $logOnly=Get-Content -Raw -LiteralPath (Join-Path $cache 'download-v3.2.13-Qige-update.json') | ConvertFrom-Json
    Assert-That ($logOnly.tag_name -ceq 'v3.2.13' -and ($logOnly.changes.tag_name -join ',') -ceq 'v3.2.12,v3.2.4,v3.2.3' -and
        !$state.Releases['v3.2.13'].body.Contains($ReleaseNotes)) 'a changelog-only release adds no placeholder or release entry'
    $localNotes=Get-Content -LiteralPath (Join-Path $root 'src\native\notes.rs') -Raw
    Assert-That ($localNotes.Contains('优化顶栏图标') -and !$localNotes.Contains('v3.2.13')) 'the offline history also skips changelog-only notes'
} finally {
    Pop-Location
    $resolved = (Resolve-Path -LiteralPath $fixture).Path
    if ([IO.Path]::GetDirectoryName($resolved) -ceq $tempRoot.TrimEnd('\') -and [IO.Path]::GetFileName($resolved) -cmatch '^qige-release-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $resolved -Recurse -Force
    }
}
