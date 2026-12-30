# Run with a local standalone build. Never uploads or installs a package.
param([Parameter(Mandatory)][string]$Preview)
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\src\publish-native.ps1')
$work=Join-Path $PSScriptRoot ('verify\preview-feed-'+[guid]::NewGuid().ToString('N'))
[void][IO.Directory]::CreateDirectory($work)
function Expect-Rejection([scriptblock]$job,[string]$reason) {
    try { & $job } catch { if($_.Exception.Message -like $reason){return};throw }
    throw "Accepted invalid input, expected $reason"
}
try {
    $exe=Join-Path $work 'Qige-Rust.exe'
    Copy-Item -LiteralPath $Preview -Destination $exe
    $list=[ordered]@{}
    Expect-Rejection {Add-PreviewFeed $list $work ''} 'Incomplete standalone preview snapshot'
    New-PreviewFeed $work
    Add-PreviewFeed $list $work ''
    $prefix=Join-Path $work 'download-'
    if($list.Count -ne 1+[math]::Ceiling((Get-Item $exe).Length/4MB)){throw 'Unexpected part count'}
    foreach($key in $list.Keys) {
        if($key -cnotmatch '^Qige-Rust(?:\.txt|-\d\d\.bin)$'){throw 'Non-preview file in standalone feed'}
        Copy-Item -LiteralPath $list[$key] -Destination ($prefix+$key)
    }
    $mirror=[ordered]@{}
    Add-PreviewFeed $mirror $work $prefix
    if(Compare-Object @($mirror.Keys) @($list.Keys) -CaseSensitive){throw 'Mirror incomplete'}
    [IO.File]::AppendAllText($mirror['Qige-Rust.txt'],'0')
    Expect-Rejection {Add-PreviewFeed @{} $work $prefix} 'Rust manifest mirror mismatch'
    [IO.File]::WriteAllBytes($mirror['Qige-Rust-00.bin'],[byte[]]@(1,2,3))
    Expect-Rejection {Add-PreviewFeed @{} $work $prefix} 'Rust part mismatch*'
    $part=$list['Qige-Rust-00.bin']
    $bytes=[IO.File]::ReadAllBytes($part)
    $bytes[0]=$bytes[0] -bxor 1
    [IO.File]::WriteAllBytes($part,$bytes)
    $lines=[IO.File]::ReadAllLines($list['Qige-Rust.txt'])
    $lines[4]=(Get-FileHash $part).Hash.ToLowerInvariant()
    [IO.File]::WriteAllLines($list['Qige-Rust.txt'],$lines)
    Expect-Rejection {Add-PreviewFeed @{} $work ''} 'Reassembled Rust package mismatch'
    [IO.File]::AppendAllText($exe,'0')
    Expect-Rejection {Add-PreviewFeed @{} $work ''} 'Rust feed does not match*'
    "PASS isolated native feed, $($list.Count-1) parts, mirror and corruption checks"
}finally{
    $root=(Resolve-Path -LiteralPath (Join-Path $PSScriptRoot 'verify')).Path
    $full=(Resolve-Path -LiteralPath $work).Path
    if((Split-Path $full -Parent) -eq $root -and (Split-Path $full -Leaf) -cmatch '^preview-feed-[a-f0-9]{32}$'){
        Remove-Item -LiteralPath $full -Force -Recurse
    }
}
