# Emit csc resource arguments for the complete, unmodified upstream Windows packages.
# Only the build machine fetches these files. A prefilled cache works offline.
param([string]$CacheDir = $env:QIGE_SCRCPY_CACHE)
$ErrorActionPreference = 'Stop'
if (!$CacheDir) { $CacheDir = Join-Path $env:LOCALAPPDATA 'QigeBuildCache\scrcpy' }
$CacheDir = [IO.Directory]::CreateDirectory($CacheDir).FullName
$version = '5.0.1'
$hashes = [ordered]@{
    win32    = '0cb65ebf1bce892fa4d1502d699af0c7a1a7f24d7febcb9ef72894e3f23fc2ad'
    win64    = 'b12a2c4ee8be317422451fc7dcf8ee20a71b5ea7ef9ad73ddd825a25316227a5'
    winarm64 = '16c3fc2068df64946f670e3504b4752073ebae47a416a45b46e79a5ab19c689b'
}
foreach ($platform in $hashes.Keys) {
    $name = "scrcpy-$platform-v$version.zip"
    $path = Join-Path $CacheDir $name
    if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash -ne $hashes[$platform]) {
        $url = "https://github.com/Genymobile/scrcpy/releases/download/v$version/$name"
        $temp = Join-Path $CacheDir ("$name." + [guid]::NewGuid().ToString('N') + '.tmp')
        try {
            if (Get-Command curl.exe -ErrorAction SilentlyContinue) {
                & curl.exe --fail --location --silent --show-error --retry 3 --connect-timeout 15 --max-time 180 --output $temp $url
                if ($LASTEXITCODE -ne 0) { throw "Download failed: $name" }
            } else {
                Invoke-WebRequest -UseBasicParsing -Uri $url -OutFile $temp -TimeoutSec 180
            }
            if ((Get-FileHash -LiteralPath $temp -Algorithm SHA256).Hash -ne $hashes[$platform]) { throw "SHA-256 mismatch: $name" }
            try {
                if ([IO.File]::Exists($path)) { [IO.File]::Replace($temp, $path, [System.Management.Automation.Language.NullString]::Value) }
                else { [IO.File]::Move($temp, $path) }
            } catch [IO.IOException] {
                if (!(Test-Path -LiteralPath $path -PathType Leaf) -or (Get-FileHash -LiteralPath $path).Hash -ne $hashes[$platform]) { throw }
            }
        } finally { [IO.File]::Delete($temp) }
    }
    "/resource:$path,$name"
}
