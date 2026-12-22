[CmdletBinding()]
param(
    [string]$Message = 'Update Qige launcher',
    [switch]$Upgrade70,
    [switch]$Watch,
    [ValidateRange(2,3600)][int]$QuietSeconds = 30
)

$ErrorActionPreference = 'Stop'
$ProgressPreference = 'SilentlyContinue'
$root = $PSScriptRoot
$repo = 'ViolentDragon/startGeek'
$remoteUrl = 'https://github.com/ViolentDragon/startGeek.git'
$api = "https://api.github.com/repos/$repo"
$cache = Join-Path $root '.publish'
$paths = @('.gitignore','.gitattributes','README.md','publish.ps1','publish.cmd','界面预览.png','src','tests')
$versionPath = 'src/ReleaseVersion.cs'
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
    $receipt = Join-Path $working 'sha256.txt'
    if ((Test-Path -LiteralPath $exe) -and (Test-Path -LiteralPath $receipt)) {
        if ((Get-Sha256 $exe) -eq [IO.File]::ReadAllText($receipt).Trim()) { return $exe }
    }
    [void][IO.Directory]::CreateDirectory($working)
    $zip = Join-Path $working 'snapshot.zip'
    Invoke-Git archive --format=zip "--output=$zip" $tree
    $snapshot = Join-Path $working 'source'
    Expand-Archive -LiteralPath $zip -DestinationPath $snapshot -Force
    & (Join-Path $snapshot 'src\build.ps1') -OutDir (Split-Path $exe -Parent) | Out-Host
    if (!(Test-Path -LiteralPath $exe -PathType Leaf)) { throw 'Build did not produce Qige.exe.' }
    [IO.File]::WriteAllText($receipt,(Get-Sha256 $exe))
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

function Set-ReleaseVersion([string]$tag) {
    $number = $tag.Substring(1)
    $lines = @('using System.Reflection;', '', "[assembly: AssemblyVersion(`"$number.0`")]", "[assembly: AssemblyInformationalVersion(`"$number`")]")
    [IO.File]::WriteAllLines((Join-Path $root $versionPath), $lines, [Text.UTF8Encoding]::new($false))
}

function Test-GitAncestor([string]$older, [string]$newer) {
    & git merge-base --is-ancestor $older $newer
    if ($LASTEXITCODE -gt 1) { throw "Could not compare commits $older and $newer." }
    return ($LASTEXITCODE -eq 0)
}

function Publish-Upgrade70($headers, $metadata) {
    # This is an extra, separately named asset. The launcher, patches and tag must stay byte-for-byte unchanged.
    $tag='v3.2.70'
    $name='Qige-Upgrade-3.2.70.exe'
    $release=Find-Release $tag $headers
    $app=$release.assets | Where-Object { $_.name -ceq 'Qige.exe' }
    if (!$release -or $release.draft -or $release.immutable -or
        $app.digest -cne 'sha256:92fb394831314bfb987558509ff56e99cd1b69e1e80535e045d368c939ceb8db') {
        throw 'Expected the original v3.2.70 release.'
    }
    if (!(Test-GitAncestor $tag HEAD) -or !(Test-GitAncestor 'origin/main' HEAD)) { throw 'Update main before publishing the assistant.' }
    $allowed=@('README.md','publish.ps1','src/README.md','src/AppUpdate.cs','src/Upgrade70.cs','src/Upgrade70.xaml',
        'src/build-upgrade70.ps1','tests/Upgrade70Tests.cs','tests/test-publish.ps1','src/AboutSettings.cs','tests/Test.cs')
    $changes=@(Invoke-Git diff --name-only HEAD) + @(Invoke-Git ls-files --others --exclude-standard)
    foreach($file in $changes) {
        if($allowed -cnotcontains $file) { throw "Unexpected change during assistant publication: $file" }
    }
    $helper=& (Join-Path $root 'src\build-upgrade70.ps1')
    $hash=Get-Sha256 $helper
    if(![IO.File]::ReadAllText((Join-Path $root 'README.md')).ToLowerInvariant().Contains($hash)) {
        throw 'Verify the helper and pin its exact SHA-256 in the upgrade instructions first.'
    }
    if($changes.Count) {
        Invoke-Git add -- @changes
        Invoke-Git commit -m $Message -m "Qige-Assistant: $tag" | Out-Host
    }
    $asset=Send-Asset $release $name $helper $headers
    if($asset.digest -cne "sha256:$hash") { throw 'Existing upgrade assistant differs from the tested file.' }
    $verified=Join-Path $cache "download-$name"
    Receive-Asset $asset $verified $headers $metadata.private
    Invoke-GitNetwork push origin HEAD:refs/heads/main | Out-Host
    if(!$release.body.Contains($name)) {
        $note="[旧版直升 3.2.70](https://github.com/$repo#upgrade70) · [升级助手]($($asset.browser_download_url))"
        [void](Send-ReleaseJson Patch "$api/releases/$($release.id)" @{body="$note`n`n$($release.body)"} $headers)
    }
    Write-Host "Verified: $($asset.browser_download_url)   SHA-256: $hash"
}

function Publish-Changes([switch]$OnlyIfChanged) {
    if ((Invoke-Git symbolic-ref --short HEAD) -cne 'main') { throw 'Publish from the main branch.' }
    if ((Invoke-Git remote get-url --push origin) -cne $remoteUrl -or (Invoke-Git remote get-url origin) -cne $remoteUrl) {
        throw "Expected origin to be $remoteUrl."
    }
    $headers = Get-ApiHeaders
    $metadata = Invoke-RestMethod -Uri $api -Headers $headers -TimeoutSec 45
    if (!$metadata.permissions.push) { throw "GitHub account has no push access to $repo." }
    Invoke-GitNetwork fetch --tags origin
    if ($Upgrade70) {
        if ($Watch) { throw 'Publish the upgrade assistant separately from the watcher.' }
        Publish-Upgrade70 $headers $metadata
        return
    }
    Invoke-Git add -A -- @paths
    # Never include an independently staged file outside this project's publication paths.
    $staged = @(Invoke-Git diff --cached --no-renames --name-only)
    foreach ($file in $staged) {
        if (($paths -cnotcontains $file) -and $file -cnotmatch '^(src|tests)/[^/]+\.(cs|ps1|xaml|manifest|ico|png|jpe?g|md)$') {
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
    if ($OnlyIfChanged -and !$staged.Count -and $latest -and
        (Invoke-Git log -1 '--format=%(trailers:key=Qige-Assistant,valueonly)') -ceq $latest) { return }
    if (!(Test-GitAncestor 'origin/main' $head)) { throw 'Update your local main branch from origin/main before publishing.' }

    Set-ReleaseVersion $next
    Invoke-Git add -- $versionPath
    $tree = Invoke-Git write-tree
    $exe = Build-Snapshot $tree
    Assert-PackageVersion $exe $next
    Invoke-Git commit --allow-empty -m $Message -m "Qige-Release: $next" | Out-Host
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
        $asset = Invoke-RestMethod -Method Post -Uri $upload -Headers $headers -InFile $path -ContentType 'application/octet-stream' -TimeoutSec 120
        if ($asset.digest -ne "sha256:$(Get-Sha256 $path)") { throw "Upload checksum mismatch: $name" }
    }
    if ($asset.state -ne 'uploaded' -or $asset.digest -notmatch '^sha256:[a-f0-9]{64}$') { throw "Incomplete asset: $name" }
    return $asset
}

function Get-DeltaBases([string]$tag, $headers, $metadata) {
    if (!('Qige.UpdateDelta' -as [type])) { Add-Type -Path (Join-Path $root 'src\UpdateDelta.cs') }
    $target = [version]$tag.Substring(1)
    for ($step=1; $step -le [Qige.UpdateDelta]::Window -and $step -le $target.Build; $step++) {
        $version = [version]::new($target.Major,$target.Minor,($target.Build-$step))
        $previous = "v$version"
        if (!(Invoke-Git tag --list $previous)) { continue }
        $old = Find-Release $previous $headers
        $asset = $old.assets | Where-Object { $_.name -ceq 'Qige.exe' -and $_.state -eq 'uploaded' } | Select-Object -First 1
        if (!$asset -or $old.draft -or !$asset.digest) { continue }
        # Deltas must start from the exact published bytes, never a local rebuild of an old commit.
        $source = Join-Path $cache "download-$previous.exe"
        if (!(Test-Path -LiteralPath $source) -or "sha256:$(Get-Sha256 $source)" -ne $asset.digest) {
            Receive-Asset $asset $source $headers $metadata.private
        }
        Assert-PackageVersion $source $previous
        [pscustomobject]@{ Name=[Qige.UpdateDelta]::AssetName($version); Source=$source }
    }
}

function Assert-Delta([string]$source, [string]$patch, [string]$expected) {
    $result = Join-Path $cache ("check-" + [guid]::NewGuid().ToString('N') + ".exe")
    try {
        [Qige.UpdateDelta]::Apply($source,$patch,$result)
        if ((Get-Sha256 $result) -ne $expected) { throw "Delta does not reproduce the published program: $patch" }
    } finally { [IO.File]::Delete($result) }
}

function Complete-Release([string]$tag, [string]$commit, $headers, $metadata) {
    $tree = Invoke-Git rev-parse "${commit}^{tree}"
    $exe = Build-Snapshot $tree
    Assert-PackageVersion $exe $tag
    $pending = Join-Path $cache "verify-$tag.pending"
    [IO.File]::WriteAllText($pending, $commit)
    $refs = @("${commit}:refs/tags/$tag")
    if (!(Test-GitAncestor $commit 'origin/main')) { $refs += "${commit}:refs/heads/main" }
    Invoke-GitNetwork push --atomic origin @refs | Out-Host
    if (!(Invoke-Git tag --list $tag)) { Invoke-Git tag $tag $commit }
    if ((Invoke-Git rev-list -n 1 $tag) -cne $commit) { throw "Tag $tag already belongs to another commit." }

    $localHash = Get-Sha256 $exe
    $release = Find-Release $tag $headers
    $notes = "Windows desktop launcher. Download Qige.exe below.$([Environment]::NewLine)$([Environment]::NewLine)Commit: $commit$([Environment]::NewLine)SHA-256: $localHash"
    if (!$release) {
        $release = Send-ReleaseJson Post "$api/releases" @{tag_name=$tag;target_commitish=$commit;name="启格 $tag";body=$notes;draft=$true} $headers
    }

    $bases = @(Get-DeltaBases $tag $headers $metadata)
    $asset = $release.assets | Where-Object { $_.name -ceq 'Qige.exe' } | Select-Object -First 1
    if ($release.draft -or !$asset -or $asset.state -ne 'uploaded') {
        $asset = Send-Asset $release 'Qige.exe' $exe $headers
        $expected = $asset.digest.Substring(7)
        if ($expected -ne $localHash) {
            # A resumed draft can contain a previous machine's build.
            $exe = Join-Path $cache "draft-$tag.exe"
            Receive-Asset $asset $exe $headers $true
            Assert-PackageVersion $exe $tag
        }
        foreach ($base in $bases) {
            $patch = Join-Path $cache "$tag-$($base.Name)"
            $existing = $release.assets | Where-Object { $_.name -ceq $base.Name -and $_.state -eq 'uploaded' } | Select-Object -First 1
            if ($existing) {
                Receive-Asset $existing $patch $headers $true
            } else {
                Write-Host "Creating $($base.Name) for $tag"
                [Qige.UpdateDelta]::Create($base.Source,$exe,$patch)
            }
            Assert-Delta $base.Source $patch $expected
            if (!$existing) { [void](Send-Asset $release $base.Name $patch $headers) }
        }
        $notes = $notes.Replace($localHash,$expected)
        $release = Send-ReleaseJson Patch "$api/releases/$($release.id)" @{draft=$false;body=$notes;make_latest='true'} $headers
    }

    $asset = $release.assets | Where-Object { $_.name -ceq 'Qige.exe' -and $_.state -eq 'uploaded' } | Select-Object -First 1
    if (!$asset) { throw "Release $tag has no uploaded Qige.exe." }
    $download = Join-Path $cache "download-$tag.exe"
    Receive-Asset $asset $download $headers $metadata.private
    $verified = Get-Sha256 $download
    if ("sha256:$verified" -ne $asset.digest -or $release.body -notmatch $verified) { throw 'Downloaded release checksum mismatch.' }
    Assert-PackageVersion $download $tag
    foreach ($base in $bases) {
        $delta = $release.assets | Where-Object { $_.name -ceq $base.Name } | Select-Object -First 1
        $patch = Join-Path $cache "download-$tag-$($base.Name)"
        Receive-Asset $delta $patch $headers $metadata.private
        Assert-Delta $base.Source $patch $verified
        Write-Host "Verified $($base.Name): $((Get-Item -LiteralPath $patch).Length) bytes"
    }
    [IO.File]::Delete($pending)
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

