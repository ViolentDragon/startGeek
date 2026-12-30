# The x64 preview is deliberately outside the official launcher manifest.
# Publish both payloads in one Git tree, so a failed build can never advance
# just the manifest. Four-MiB chunks fit the raw download endpoints.
function Test-PreviewFeed([string]$root,[string]$tree) {
    $path=& git -C $root ls-tree --name-only $tree -- publish.config.json
    if($LASTEXITCODE){throw 'Cannot inspect preview configuration'}
    if(!$path){return $false}
    $json=& git -C $root show "${tree}:publish.config.json"
    if($LASTEXITCODE){throw 'Missing preview configuration'}
    return $true -eq (($json | Out-String | ConvertFrom-Json).rustPreview)
}
function New-PreviewFeed([string]$directory) {
    $exe=Join-Path $directory 'Qige-Rust.exe'
    $binary=Get-Item -LiteralPath $exe
    $version=$binary.VersionInfo.ProductVersion
    if($binary.VersionInfo.OriginalFilename -cne 'Qige-Rust.exe' -or
       $binary.VersionInfo.ProductName -cne ([string][char]0x542f+[char]0x683c+' Rust') -or $version -cnotmatch '^\d+\.\d+\.\d+$' -or
       $binary.Length -gt 100MB -or $binary.Length -lt 4096){throw 'Invalid standalone Rust preview'}
    $digest=(Get-FileHash -LiteralPath $exe).Hash.ToLowerInvariant()
    $lines=@('QIGE-RUST-WIN64/1',"v$version",$binary.Length.ToString(),$digest)
    $stream=[IO.File]::OpenRead($exe)
    try {
        $reader=[IO.BinaryReader]::new($stream)
        $stream.Position=60
        $stream.Position=$reader.ReadUInt32()
        if($reader.ReadUInt32() -ne 17744 -or $reader.ReadUInt16() -ne 34404){throw 'Not an x64 PE'}
        $stream.Position+=18
        $optional=$stream.Position
        if($reader.ReadUInt16() -ne 523){throw 'Not a PE32+ binary'}
        $stream.Position=$optional+68
        if($reader.ReadUInt16() -ne 2){throw 'Expected Windows GUI subsystem'}
        $stream.Position=$optional+224
        if($reader.ReadUInt64() -ne 0){throw 'A CLR assembly cannot be published as a Rust preview'}
        $stream.Position=0
        for($i=0;$stream.Position -lt $binary.Length;$i++){
            $part=Join-Path $directory ('Qige-Rust-{0:D2}.bin' -f $i)
            [IO.File]::WriteAllBytes($part,$reader.ReadBytes(4MB))
            $lines+=(Get-FileHash -LiteralPath $part).Hash.ToLowerInvariant()
        }
    }finally{$stream.Dispose()}
    [IO.File]::WriteAllLines((Join-Path $directory 'Qige-Rust.txt'),$lines,[Text.UTF8Encoding]::new($false))
}

function Add-PreviewFeed($files,[string]$directory,[string]$prefix) {
    $manifest=Join-Path $directory 'Qige-Rust.txt'
    $exe=Join-Path $directory 'Qige-Rust.exe'
    if(!(Test-Path -LiteralPath $manifest) -or !(Test-Path -LiteralPath $exe)){throw 'Incomplete standalone preview snapshot'}
    $lines=[IO.File]::ReadAllLines($manifest)
    $binary=Get-Item -LiteralPath $exe
    if($lines[0] -cne 'QIGE-RUST-WIN64/1' -or $lines[1] -cne ('v'+$binary.VersionInfo.ProductVersion) -or
        $lines[2] -cne $binary.Length.ToString() -or $lines[3] -cne (Get-FileHash -LiteralPath $exe).Hash.ToLowerInvariant() -or
        $lines.Length -ne (4+[Math]::Ceiling($binary.Length/4MB))){throw 'Rust feed does not match the build snapshot'}
    $sha=[Security.Cryptography.SHA256]::Create()
    try{
        for($i=0;$i -lt $lines.Length-4;$i++){
            $name='Qige-Rust-{0:D2}.bin' -f $i
            $path=if($prefix){$prefix+$name}else{Join-Path $directory $name}
            $bytes=[IO.File]::ReadAllBytes($path)
            if($lines[4+$i] -cne (Get-FileHash -LiteralPath $path).Hash.ToLowerInvariant() -or
                $bytes.Length -ne [Math]::Min([long]4MB,($binary.Length-$i*4MB))){throw "Rust part mismatch: $name"}
            [void]$sha.TransformBlock($bytes,0,$bytes.Length,$null,0)
            $files[$name]=$path
        }
        [void]$sha.TransformFinalBlock([byte[]]::new(0),0,0)
        if([BitConverter]::ToString($sha.Hash).Replace('-','') -ine $lines[3]){throw 'Reassembled Rust package mismatch'}
    }finally{$sha.Dispose()}
    if($prefix){
        $copy=$prefix+'Qige-Rust.txt'
        if((Get-FileHash -LiteralPath $copy).Hash -cne (Get-FileHash -LiteralPath $manifest).Hash){throw 'Rust manifest mirror mismatch'}
        $manifest=$copy
    }
    $files['Qige-Rust.txt']=$manifest
}
