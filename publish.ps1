[CmdletBinding()]
param(
    [string]$Message = 'Update Qige launcher',
    [string]$ReleaseNotes,
    [switch]$Watch,
    [switch]$StagedOnly,
    [ValidateRange(0,3600)][int]$DeltaWaitSeconds = 5,
    [ValidateRange(2,3600)][int]$QuietSeconds = 30
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = $PSScriptRoot
. (Join-Path $root 'src\publish-feed.ps1')
. (Join-Path $root 'src\publish-native.ps1')
$rawGitHub = 'https://raw.githubusercontent.com/ViolentDragon/startGeek'
$repo = 'ViolentDragon/startGeek'
$remoteUrl = 'https://github.com/ViolentDragon/startGeek.git'
$api = "https://api.github.com/repos/$repo"
$cache = Join-Path $root '.publish'
$paths = @('.gitignore','.gitattributes','README.md','publish.ps1','publish.config.json','publish.cmd','界面预览.png','src','tests')
$versionPath = 'src/native/version.rs'
$tagPattern = '^v(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)$'

function Invoke-Git {
    $output = & git -c core.quotepath=false @args
    if ($LASTEXITCODE -ne 0) { throw "Git failed: $($args[0]) (exit $LASTEXITCODE)." }
    return $output
}

function Invoke-GitNetwork {
    for ($attempt = 1; $attempt -le 3; $attempt++) {
        try { Invoke-Git @args; return }
        catch {
            if ($attempt -eq 3) { throw }
            Write-Warning "GitHub connection failed. Retrying $($args[0])..."
            Start-Sleep -Seconds (2 * $attempt)
        }
    }
}

function Get-ApiHeaders {
    $token = $env:GH_TOKEN
    if (!$token) { $token = $env:GITHUB_TOKEN }
    if (!$token) {
        # Ask the configured Git helper for this HTTPS destination. Keep credentials in memory.
        $answer = @("protocol=https","host=github.com","path=$repo.git","") | & git credential fill
        if ($LASTEXITCODE -ne 0) { throw 'Sign in to github.com with Git Credential Manager, then retry.' }
        $line = $answer | Where-Object { $_.StartsWith('password=') } | Select-Object -First 1
        if (!$line) { throw 'No GitHub credential available.' }
        $token = $line.Substring(9)
    }
    return @{Authorization="Bearer $token";Accept='application/vnd.github+json';'User-Agent'='startGeek-publisher'}
}

function Find-Release([string]$tag, $headers) {
    try {
        return Invoke-RestMethod -Uri "$api/releases/tags/$tag" -Headers $headers -TimeoutSec 45
    } catch {
        if (!$_.Exception.Response -or [int]$_.Exception.Response.StatusCode -ne 404) { throw }
    }
    # GitHub can omit a draft from the lookup by tag. The authenticated list includes drafts.
    for ($n = 1; ; $n++) {
        $pageUri = "$api/releases"
        if ($n -gt 1) { $pageUri += "?page=$n" }
        for ($attempt = 1; ; $attempt++) {
            try {
                $items = @(Invoke-RestMethod -Uri $pageUri -Headers $headers -TimeoutSec 45 | ForEach-Object { $_ })
                break
            } catch {
                if ($attempt -ge 3) { throw }
                Start-Sleep -Seconds (2 * $attempt)
            }
        }
        $match = $items | Where-Object { $_.tag_name -ceq $tag } | Select-Object -First 1
        if ($match) { return $match }
        if ($items.Count -lt 30) { return $null }
    }
}

function Send-ReleaseJson($method, $uri, $values, $headers) {
    $body = [Text.Encoding]::UTF8.GetBytes(($values | ConvertTo-Json -Compress))
    return Invoke-RestMethod -Method $method -Uri $uri -Headers $headers -ContentType 'application/json; charset=utf-8' -Body $body -TimeoutSec 60
}

function Get-Sha256([string]$path) {
    $algorithm = [Security.Cryptography.SHA256]::Create()
    $stream = [IO.File]::OpenRead($path)
    try { return [BitConverter]::ToString($algorithm.ComputeHash($stream)).Replace('-','').ToLowerInvariant() }
    finally { $stream.Dispose(); $algorithm.Dispose() }
}

function Build-Snapshot([string]$tree) {
    $working = Join-Path $cache $tree
    $exe = Join-Path $working 'bin\Qige.exe'
    $assistant = Join-Path $working 'bin\Qige-Upgrade.exe'
    $buildAssistant = Join-Path $working 'source\src\build-upgrade-assistant.ps1'
    $receipt = Join-Path $working 'sha256.txt'
    $native = Test-NativeFeed $root $tree
    if ((Test-Path -LiteralPath $exe) -and (Test-Path -LiteralPath $receipt)) {
        $hashes=[IO.File]::ReadAllLines($receipt)
        if ((Get-Sha256 $exe) -eq $hashes[0] -and
            (!(Test-Path -LiteralPath $buildAssistant) -or
             ((Test-Path -LiteralPath $assistant) -and (Get-Sha256 $assistant) -eq $hashes[1]))) {
            if ($native) { New-NativeFeed (Split-Path $exe -Parent) }
            return $exe
        }
    }
    [void][IO.Directory]::CreateDirectory($working)
    $zip = Join-Path $working 'snapshot.zip'
    Invoke-Git archive --format=zip "--output=$zip" $tree
    $snapshot = Join-Path $working 'source'
    Expand-Archive -LiteralPath $zip -DestinationPath $snapshot -Force
    & (Join-Path $snapshot 'src\build.ps1') -OutDir (Split-Path $exe -Parent) | Out-Host
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Build did not produce Qige.exe.' }
    $hashes=@(Get-Sha256 $exe)
    if (Test-Path -LiteralPath $buildAssistant) {
        & $buildAssistant -OutDir (Split-Path $exe -Parent) | Out-Host
        $hashes+=Get-Sha256 $assistant
    }
    if ($native) { New-NativeFeed (Split-Path $exe -Parent) }
    [IO.File]::WriteAllLines($receipt,[string[]]$hashes)
    return $exe
}

function Get-NextReleaseTag([string]$previous) {
    if (!$previous) { $previous = 'v3.2.3' }
    if ($previous -cnotmatch $tagPattern) { throw "Invalid release tag: $previous" }
    $major = [int]$Matches[1]
    $minor = [int]$Matches[2]
    $patch = [int]$Matches[3] + 1
    if ([Math]::Max($major, [Math]::Max($minor, $patch)) -gt 65534) { throw 'Version exceeds the Windows assembly version range.' }
    return "v$major.$minor.$patch"
}

function Get-ProductSummary([string]$text) {
    $visible = @($text -split '(?<=[。！？])' | Where-Object {
        ![string]::IsNullOrWhiteSpace($_) -and
        $_ -notmatch '更新日志|版本日志|更新说明|变更日志|发布说明|日志默认|日志.*(展开|收起)|changelog|release notes|发布脚本|构建脚本|发行附件|增量包'
    })
    return ($visible -join '').Trim()
}

function Set-ReleaseVersion([string]$tag) {
    $number = $tag.Substring(1)
    [IO.File]::WriteAllText((Join-Path $root $versionPath), ('"'+$number+'"'+[char]10), [Text.UTF8Encoding]::new($false))
    $summary = Get-ProductSummary ($ReleaseNotes -replace '\s+', ' ')
    if ($summary) {
        $notesPath = Join-Path $root 'src/native/notes.rs'
        $lines = [IO.File]::ReadAllLines($notesPath)
        if ($lines[0] -cne 'const NOTES: &[(&str, &str)] = &[') { throw 'Invalid release history.' }
        $prefix = '    ("'+$tag+'",'
        $entry = $prefix+' "'+($summary.Replace('\','\\').Replace('"','\"'))+'"),'
        $body = @($lines | Select-Object -Skip 1 | Where-Object { !$_.StartsWith($prefix) })
        $content = (@($lines[0],$entry)+$body) -join "`n"
        [IO.File]::WriteAllText($notesPath, $content+"`n", [Text.UTF8Encoding]::new($false))
        Invoke-Git add -- src/native/notes.rs
    }
}

function Test-GitAncestor([string]$older, [string]$newer) {
    & git merge-base --is-ancestor $older $newer
    if ($LASTEXITCODE -gt 1) { throw "Could not compare commits $older and $newer." }
    return ($LASTEXITCODE -eq 0)
}

function Sync-GiteeRelease([string]$tag) {
    & (Join-Path $root 'src\publish-gitee.ps1') -Tag $tag -CleanPrevious
}

function Complete-Mirror([string]$tag, [string]$commit) {
    $marker = Join-Path $cache "mirror-$tag.pending"
    if ([IO.File]::ReadAllText($marker) -cne $commit) { throw "Gitee pending commit mismatch for $tag." }
    Sync-GiteeRelease $tag
    [IO.File]::Delete($marker)
}

function Publish-Changes([switch]$OnlyIfChanged) {
    if ($StagedOnly -and $Watch) { throw 'StagedOnly is for a single publish, not watch mode.' }
    if ((Invoke-Git symbolic-ref --short HEAD) -cne 'main') { throw 'Publish from the main branch.' }
    if ((Invoke-Git remote get-url --push origin) -cne $remoteUrl -or (Invoke-Git remote get-url origin) -cne $remoteUrl) {
        throw "Expected origin to be $remoteUrl."
    }
    $headers = Get-ApiHeaders
    $metadata = Invoke-RestMethod -Uri $api -Headers $headers -TimeoutSec 45
    if (!$metadata.permissions.push) { throw "GitHub account has no push access to $repo." }
    Invoke-GitNetwork fetch --tags origin
    if (!$StagedOnly) { Invoke-Git add -A -- @paths }
    # Never include an independently staged file outside this project's publication paths.
    $staged = @(Invoke-Git diff --cached --no-renames --name-only)
    foreach ($file in $staged) {
        if (($paths -cnotcontains $file) -and $file -cne 'src/CursorThemes.zip' -and
            $file -cnotin @('src/build-native.cmd','src/build-delta-tool.cmd') -and $file -cnotmatch '^src/native/[a-z][a-z0-9_]*\.(rs|rc)$' -and
            $file -cnotmatch '^(src|tests)/[^/]+\.(cs|ps1|xaml|manifest|ico|png|jpe?g|md)$' -and
            $file -cne 'tests/guard_fixture.rs' -and $file -cne 'tests/native_test.rs' -and $file -cnotmatch '^src/[a-z][a-z0-9_]*\.rs$') {
            throw "Unexpected staged path: $file"
        }
    }
    $head = Invoke-Git rev-parse HEAD
    $latest = Invoke-Git tag --sort=-version:refname --list 'v*.*' | Where-Object { $_ -cmatch $tagPattern } | Select-Object -First 1
    $next = Get-NextReleaseTag $latest
    $headRelease = Invoke-Git log -1 '--format=%(trailers:key=Qige-Release,valueonly)'
    $latestCommit = $null
    $resumed = $false
    if ($latest) {
        $latestCommit = Invoke-Git rev-list -n 1 $latest
        $release = Find-Release $latest $headers
        $ready = $release -and !$release.draft -and ($release.assets | Where-Object { $_.name -ceq 'Qige.exe' -and $_.state -eq 'uploaded' })
        if (!$ready -or (Test-Path -LiteralPath (Join-Path $cache "verify-$latest.pending"))) {
            Complete-Release $latest $latestCommit $headers $metadata
            $resumed = $true
        } elseif (Test-Path -LiteralPath (Join-Path $cache "mirror-$latest.pending")) {
            Complete-Mirror $latest $latestCommit
            $resumed = $true
        }
    }
    # Keep the original snapshot if more work was committed after a failed push.
    $pendingCommit = $null
    $pendingFile = Join-Path $cache "verify-$next.pending"
    if (Test-Path -LiteralPath $pendingFile) {
        $pendingCommit = [IO.File]::ReadAllText($pendingFile)
        if ($pendingCommit -cnotmatch '^[a-f0-9]{40}$' -or !(Test-GitAncestor $pendingCommit $head)) {
            throw "Pending release $next belongs to a different history. Check $pendingFile before publishing."
        }
    } elseif ($headRelease -ceq $next) { $pendingCommit = $head }
    if ($pendingCommit) {
        Complete-Release $next $pendingCommit $headers $metadata
        $latestCommit = $pendingCommit
        $next = Get-NextReleaseTag $next
        $resumed = $true
    }
    if (($OnlyIfChanged -or $resumed) -and !$staged.Count -and $head -ceq $latestCommit) { return }
    if (!(Test-GitAncestor 'origin/main' $head)) { throw 'Update your local main branch from origin/main before publishing.' }

    Set-ReleaseVersion $next
    Invoke-Git add -- $versionPath
    $tree = Invoke-Git write-tree
    [void](Get-DeltaVersionCount $tree)
    $exe = Build-Snapshot $tree
    Assert-PackageVersion $exe $next
    $trailers = "Qige-Release: $next"
    if (![string]::IsNullOrWhiteSpace($ReleaseNotes)) {
        $trailers += "`nQige-Notes: " + ($ReleaseNotes.Trim() -replace '\s+', ' ')
    }
    Invoke-Git commit --allow-empty -m $Message -m $trailers | Out-Host
    $commit = Invoke-Git rev-parse HEAD
    if ((Invoke-Git rev-parse 'HEAD^{tree}') -ne $tree) { throw 'Index changed during build. Check the release commit before retrying.' }
    Complete-Release $next $commit $headers $metadata
}

function Assert-PackageVersion([string]$exe, [string]$tag) {
    $info = (Get-Item -LiteralPath $exe).VersionInfo
    $number = $tag.Substring(1)
    $fileVersion = "$number.0"
    if ($info.FileVersion -cne $fileVersion -or $info.ProductVersion -cnotin @($number, $fileVersion)) {
        throw "Package version does not match $tag."
    }
}

function Receive-Asset($asset, [string]$download, $headers, [bool]$useAssetApi) {
    if (!$asset -or $asset.state -ne 'uploaded' -or $asset.digest -notmatch '^sha256:[a-f0-9]{64}$') {
        throw "Invalid release asset for $download."
    }
    if (!$useAssetApi) {
        try {
            Invoke-WebRequest -UseBasicParsing -Uri $asset.browser_download_url -OutFile $download -TimeoutSec 300
            $useAssetApi = ("sha256:$(Get-Sha256 $download)" -ne $asset.digest)
        } catch { $useAssetApi = $true }
    }
    if ($useAssetApi) {
        $downloadHeaders = $headers.Clone()
        $downloadHeaders.Accept = 'application/octet-stream'
        Invoke-WebRequest -UseBasicParsing -Uri "$api/releases/assets/$($asset.id)" -Headers $downloadHeaders -OutFile $download -TimeoutSec 300
    }
    if ("sha256:$(Get-Sha256 $download)" -ne $asset.digest) { throw "Downloaded asset checksum mismatch: $download" }
}

function Send-Asset($release, [string]$name, [string]$path, $headers) {
    $asset = $release.assets | Where-Object { $_.name -ceq $name } | Select-Object -First 1
    if ($asset -and $asset.state -eq 'starter' -and $asset.size -eq 0) {
        Invoke-RestMethod -Method Delete -Uri "$api/releases/assets/$($asset.id)" -Headers $headers | Out-Null
        $asset = $null
    }
    if (!$asset) {
        $upload = "https://uploads.github.com/repos/$repo/releases/$($release.id)/assets?name=$name"
        $asset = Invoke-RestMethod -Method Post -Uri $upload -Headers $headers -InFile $path -ContentType 'application/octet-stream' -TimeoutSec 1200
        if ($asset.digest -ne "sha256:$(Get-Sha256 $path)") { throw "Upload checksum mismatch: $name" }
    }
    if ($asset.state -ne 'uploaded' -or $asset.digest -notmatch '^sha256:[a-f0-9]{64}$') { throw "Incomplete asset: $name" }
    return $asset
}

function Get-DeltaVersionCount([string]$tree) {
    # Resume using the exact release configuration, even if the working copy changed.
    $config = Invoke-Git show "${tree}:publish.config.json" | Out-String | ConvertFrom-Json
    $count = $config.deltaVersions
    if (($count -isnot [int] -and $count -isnot [long]) -or $count -lt 0 -or $count -gt 65534) {
        throw 'publish.config.json requires an integer deltaVersions from 0 to 65534.'
    }
    return [int]$count
}

function Get-DeltaBases([string]$tag, [int]$count) {
    $target = [version]$tag.Substring(1)
    for ($step=1; $step -le $count -and $step -le $target.Build; $step++) {
        $version = [version]::new($target.Major,$target.Minor,($target.Build-$step))
        $previous = "v$version"
        # Only use previously downloaded release bytes and their verified manifest.
        # A cold cache must not trigger extra full downloads.
        $source = Join-Path $cache "download-$previous.exe"
        $receipt = Join-Path $cache "download-$previous-Qige-update.json"
        if (!(Test-Path -LiteralPath $source) -or !(Test-Path -LiteralPath $receipt)) { continue }
        try {
            $old = [IO.File]::ReadAllText($receipt) | ConvertFrom-Json
            $asset = $old.assets | Where-Object { $_.name -ceq 'Qige.exe' -and $_.state -eq 'uploaded' } | Select-Object -First 1
            if ($old.tag_name -cne $previous -or $old.draft -or $old.prerelease -or
                !$asset -or "sha256:$(Get-Sha256 $source)" -ne $asset.digest) { continue }
            Assert-PackageVersion $source $previous
            [pscustomobject]@{ Version=$version; Name="Qige-from-v$version.delta"; Source=$source }
        } catch { Write-Verbose "Skipping unavailable base $previous" }
    }
}

function Start-DeltaBuild([string]$tag, [string]$exe, $bases) {
    $versions = @($bases | Where-Object { !(Test-Path -LiteralPath (Join-Path $cache "$tag-$($_.Name)")) } |
        ForEach-Object { $_.Version.ToString() })
    if (!$versions.Count) { return }
    # MSDelta is a blocking native call. Isolate it so a slow patch can be
    # cancelled without waiting for it to finish or affecting the publisher.
    $info = [Diagnostics.ProcessStartInfo]::new((Join-Path $cache 'Qige-Delta.exe'))
    $info.UseShellExecute=$false
    $info.CreateNoWindow=$true
    $info.Arguments='batch "'+$exe+'" "'+$cache+'" '+$tag+' '+($versions -join ' ')
    [Diagnostics.Process]::Start($info)
}

function Stop-DeltaBuild($worker, [int]$seconds, [string]$tag) {
    if (!$worker) { return }
    try {
        if (!$worker.WaitForExit($seconds*1000)) {
            try { $worker.Kill() } catch [InvalidOperationException] { }
            [void]$worker.WaitForExit(2000)
        }
        if ($worker.HasExited) {
            $part=Join-Path $cache "$tag-$($worker.Id).delta.part"
            if (Test-Path -LiteralPath $part) { [IO.File]::Delete($part) }
        }
    } catch { Write-Warning "Delta worker cleanup: $_" }
    finally { $worker.Dispose() }
}

function Assert-Delta([string]$source, [string]$patch, [string]$expected) {
    & (Join-Path $cache 'Qige-Delta.exe') verify $source $patch $expected | Out-Host
    if ($LASTEXITCODE) { throw "Delta does not reproduce the published program: $patch" }
}

function Get-ReleaseChanges([string]$tag) {
    # Read only deliberate product notes. A commit subject can also describe internal work.
    $notes = @{}
    if (Invoke-Git ls-tree --name-only $tag -- publish.config.json) {
        $config = Invoke-Git show "${tag}:publish.config.json" | Out-String | ConvertFrom-Json
        foreach ($entry in $config.releaseNotes.PSObject.Properties) {
            $notes[$entry.Name] = $entry.Value
        }
    }
    $format = '--format=%(refname:short)%09%(trailers:key=Qige-Notes,valueonly,separator=%20)'
    foreach ($row in (Invoke-Git for-each-ref "--merged=$tag" --sort=-version:refname $format 'refs/tags/v*')) {
        $label,$summary = $row.Split([char]9,2)
        if ($label -cnotmatch $tagPattern -or [version]$label.Substring(1) -gt [version]$tag.Substring(1)) { continue }
        if ($notes.ContainsKey($label)) { $summary=$notes[$label] }
        # Skip notes about the changelog itself or release operations, including historical overrides.
        $visible = Get-ProductSummary $summary
        if (!$visible) { continue }
        [pscustomobject]@{ tag_name=$label; summary=$visible }
    }
}

function Write-UpdateManifest([string]$tag, $assets, [string]$file) {
    $entries = @(foreach ($asset in $assets) {
        if ($asset.state -cne 'uploaded' -or $asset.size -le 0 -or $asset.digest -cnotmatch '^sha256:[a-f0-9]{64}$') {
            throw "Missing published metadata for $($asset.name)"
        }
        $url=if($asset.name -ceq 'Qige.exe'){"https://github.com/$repo/releases/download/$tag/Qige.exe"}
             else{"$rawGitHub/qige-updates/$($asset.name)"}
        [ordered]@{ name=$asset.name; state='uploaded'; size=$asset.size; digest=$asset.digest; browser_download_url=$url }
    })
    $changes = @(Get-ReleaseChanges $tag)
    $json = [ordered]@{ tag_name=$tag; draft=$false; prerelease=$false; update_branch='qige-updates'; assets=$entries; change_format='product'; changes=$changes } | ConvertTo-Json -Depth 5 -Compress
    [IO.File]::WriteAllText($file,$json,[Text.UTF8Encoding]::new($false))
}

function Publish-Launcher([string]$tag, [string]$commit, $headers, $metadata, $exe, $download) {
    $refs = @("${commit}:refs/tags/$tag")
    if (!(Test-GitAncestor $commit 'origin/main')) { $refs += "${commit}:refs/heads/main" }
    Invoke-GitNetwork push --atomic origin @refs | Out-Host
    if (!(Invoke-Git tag --list $tag)) { Invoke-Git tag $tag $commit }
    if ((Invoke-Git rev-list -n 1 $tag) -cne $commit) { throw "Tag $tag already belongs to another commit." }

    $localHash = Get-Sha256 $exe
    $release = Find-Release $tag $headers
    $notes = "[下载 Qige.exe](https://github.com/$repo/releases/download/$tag/Qige.exe) · [下载源码 ZIP](https://github.com/$repo/archive/refs/tags/$tag.zip)`n`n已安装启格可在「设置 → 关于」中点击「立即更新」。`n`n提交 $commit`n`nSHA-256 $localHash"
    $summary = Get-ReleaseChanges $tag | Where-Object tag_name -ceq $tag | Select-Object -First 1
    if ($summary) { $notes = "$($summary.summary)`n`n$notes" }
    if (!$release) {
        $release = Send-ReleaseJson Post "$api/releases" @{tag_name=$tag;target_commitish=$commit;name="启格 $tag";body=$notes;draft=$true} $headers
    }

    if (@($release.assets | Where-Object name -cne 'Qige.exe').Count) { throw "Unexpected attachments on $tag. Existing files were preserved." }
    $wasUploaded = @($release.assets | Where-Object { $_.name -ceq 'Qige.exe' -and $_.state -eq 'uploaded' }).Count -eq 1
    $asset = Send-Asset $release 'Qige.exe' $exe $headers
    if ($asset.digest -cne "sha256:$localHash") { throw "Published $tag does not match the build snapshot." }
    if ($release.draft) {
        $release = Send-ReleaseJson Patch "$api/releases/$($release.id)" @{draft=$false;body=$notes;make_latest='true'} $headers
    }
    if ($release.draft -or $release.prerelease -or @($release.assets).Count -ne 1 -or $release.assets[0].name -cne 'Qige.exe') {
        throw "Expected only Qige.exe on the official release for $tag."
    }
    if (!$wasUploaded -or !(Test-Path -LiteralPath $download) -or (Get-Sha256 $download) -cne $localHash) {
        Receive-Asset $asset $download $headers $metadata.private
    }
    $verified = Get-Sha256 $download
    if ($verified -cne $localHash -or $release.body -notmatch $verified) { throw 'Downloaded release checksum mismatch.' }
    Assert-PackageVersion $download $tag

    return @{ Release=$release; Asset=$asset; Hash=$verified }
}

function Complete-Release([string]$tag, [string]$commit, $headers, $metadata) {
    $tree = Invoke-Git rev-parse "${commit}^{tree}"
    # Releases created before configuration was introduced used three bases.
    $count = if (Invoke-Git ls-tree --name-only $tree -- publish.config.json) { Get-DeltaVersionCount $tree } else { 3 }
    $exe = Build-Snapshot $tree
    Assert-PackageVersion $exe $tag
    $assistantName='Qige-Upgrade.exe'
    $manifestName='Qige-update.json'
    $assistant=Join-Path (Split-Path $exe -Parent) $assistantName
    Assert-PackageVersion $assistant $tag
    $pending = Join-Path $cache "verify-$tag.pending"
    [IO.File]::WriteAllText($pending, $commit)
    $download = Join-Path $cache "download-$tag.exe"
    $manifest = Join-Path $cache "$tag-$manifestName"
    $bases=@()
    $worker=$null
    $published=$null
    $retry=Test-Path -LiteralPath $manifest
    try {
        try {
            if ($count -gt 0) {
                $bases=@(Get-DeltaBases $tag $count)
                if ($bases.Count) {
                    & (Join-Path $root 'src\build-delta-tool.cmd') $cache | Out-Host
                    if ($LASTEXITCODE) { $bases=@(); throw 'Native delta build unavailable.' }
                    if (!$retry) { $worker=Start-DeltaBuild $tag $exe $bases }
                }
            }
        } catch { Write-Verbose "Optional delta build unavailable: $_" }
        $published=Publish-Launcher $tag $commit $headers $metadata $exe $download
    } finally {
        # One extra wait for all bases combined, only after the upload succeeds.
        $wait=if ($published) { $DeltaWaitSeconds } else { 0 }
        Stop-DeltaBuild $worker $wait $tag
    }
    $release=$published.Release
    $asset=$published.Asset
    $verified=$published.Hash
    $updates=@($asset)
    $files=[ordered]@{}
    $files[$assistantName]=$assistant
    if (Test-NativeFeed $root $tree) { Add-NativeFeed $files (Split-Path $exe -Parent) '' }
    # Once the update branch may have been pushed, retry the exact same set.
    if ($retry) { $prior=[IO.File]::ReadAllText($manifest) | ConvertFrom-Json }
    foreach ($base in $bases) {
        $patch=Join-Path $cache "$tag-$($base.Name)"
        if ($retry -and $prior.assets.name -cnotcontains $base.Name) { continue }
        if (!(Test-Path -LiteralPath $patch) -or (Get-Item -LiteralPath $patch).Length -ge $asset.size) { continue }
        try { Assert-Delta $base.Source $patch $verified }
        catch { Write-Warning "Skipping invalid patch $($base.Name)"; continue }
        $files[$base.Name]=$patch
        $updates += [pscustomobject]@{name=$base.Name;state='uploaded';size=(Get-Item -LiteralPath $patch).Length;digest="sha256:$(Get-Sha256 $patch)"}
    }
    Write-Host "Verified $($updates.Count-1) delta(s) for $tag"
    $files[$manifestName]=$manifest
    if ($retry) {
        if ($prior.tag_name -cne $tag -or $prior.assets.Count -ne $updates.Count -or
            ($prior.assets.name -join ',') -cne ($updates.name -join ',') -or
            ($prior.assets.digest -join ',') -cne ($updates.digest -join ',')) { throw "Cannot reproduce the previous feed for $tag" }
    } else { Write-UpdateManifest $tag $updates $manifest }
    $feed=Publish-UpdateFeed $root origin $tag $files $rawGitHub (Join-Path $cache "download-$tag-")
    Assert-PackageVersion (Join-Path $cache "download-$tag-$assistantName") $tag
    foreach ($base in $bases) {
        if (!$files.Contains($base.Name)) { continue }
        Assert-Delta $base.Source (Join-Path $cache "download-$tag-$($base.Name)") $verified
    }
    Write-Host "GitHub update branch verified: $feed"
    # Persist the handoff before clearing GitHub verification so retries cannot skip Gitee.
    [IO.File]::WriteAllText((Join-Path $cache "mirror-$tag.pending"), $commit)
    [IO.File]::Delete($pending)
    Complete-Mirror $tag $commit
    Write-Host "Published: $($release.html_url)"
    Write-Host "Download: $($asset.browser_download_url)"
    Write-Host "Verified file: $download"
    Write-Host "Commit: $commit   SHA-256: $verified"
}

function Get-SourceStamp {
    $head = & git rev-parse --verify --quiet HEAD
    $files = Invoke-Git ls-files --cached --others --exclude-standard -- @paths
    $stamp = foreach ($file in $files) {
        if ($file -ceq $versionPath) { continue }
        if (Test-Path -LiteralPath $file -PathType Leaf) {
            $item = Get-Item -LiteralPath $file
            "$file|$($item.Length)|$($item.LastWriteTimeUtc.Ticks)"
        } else { "$file|deleted" }
    }
    return "$head|$($stamp -join ';')"
}

if ($MyInvocation.InvocationName -eq '.') { return }
$oldConsoleEncoding = [Console]::OutputEncoding
$OutputEncoding = New-Object Text.UTF8Encoding($false)
Push-Location -LiteralPath $root
try {
    [Console]::OutputEncoding = $OutputEncoding
    [void][IO.Directory]::CreateDirectory($cache)
    try { $lock = [IO.File]::Open((Join-Path $cache 'publisher.lock'),'OpenOrCreate','ReadWrite','None') }
    catch { throw 'Another publisher already owns this project. Stop its watcher before publishing manually.' }
    try {
        if (!$Watch) { Publish-Changes; return }
        Write-Host "Watching $root. Changes are published after $QuietSeconds quiet seconds. Ctrl+C stops."
        $last = Get-SourceStamp
        $pending = $true
        $due = [datetime]::UtcNow.AddSeconds($QuietSeconds)
        while ($true) {
            Start-Sleep -Seconds 2
            $now = Get-SourceStamp
            if ($last -cne $now) {
                $last = $now
                $pending = $true
                $due = [datetime]::UtcNow.AddSeconds($QuietSeconds)
            }
            if ($pending -and [datetime]::UtcNow -ge $due) {
                try {
                    $before = $last.Substring($last.IndexOf('|')+1)
                    Publish-Changes -OnlyIfChanged
                    $last = Get-SourceStamp
                    $pending = $before -cne $last.Substring($last.IndexOf('|')+1)
                    $due = [datetime]::UtcNow.AddSeconds($QuietSeconds)
                } catch {
                    Write-Warning $_.Exception.Message
                    $due = [datetime]::UtcNow.AddSeconds(60)
                }
            }
        }
    } finally { $lock.Dispose() }
} finally { [Console]::OutputEncoding = $oldConsoleEncoding; Pop-Location }

