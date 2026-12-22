# Run in Windows PowerShell with a built launcher. Only the isolated copy is changed.
param([string]$Application=(Join-Path $PSScriptRoot '..\Qige.exe'))
$ErrorActionPreference='Stop'
$assembly=[Reflection.Assembly]::Load([IO.File]::ReadAllBytes((Resolve-Path -LiteralPath $Application).Path))
$install=$assembly.GetType('Qige.DockGenie').GetMethod('Install',[Reflection.BindingFlags]'Static,NonPublic')
$root=Join-Path $PSScriptRoot ('verify\install-'+[Guid]::NewGuid().ToString('N'))
$params=[object[]]@([string]$root)
$directory=$install.Invoke($null,$params)
if (!$directory) { throw 'Missing animation package' }
$dll=Join-Path $directory 'LumeMinimizeHook64.dll'
$host32=Join-Path $directory 'LumeMinimizeHost32.exe'
$size=[IO.FileInfo]::new($host32).Length
$lock=[IO.File]::Open($dll,'Open','Read','Read')
try {
    [IO.File]::WriteAllText($host32,'old')
    if ($install.Invoke($null,$params) -ne $directory -or [IO.FileInfo]::new($host32).Length -ne $size) {
        throw 'Could not upgrade while the unchanged DLL was mapped'
    }
    $backup=[IO.Directory]::GetDirectories($root,'current.previous-*')
    if ($backup.Length -ne 1 -or [IO.File]::ReadAllText((Join-Path $backup[0] 'LumeMinimizeHost32.exe')) -ne 'old' -or
        ![IO.File]::Exists((Join-Path $backup[0] 'LumeMinimizeHook64.dll'))) { throw 'Incomplete backup' }
} finally { $lock.Dispose() }
[IO.File]::WriteAllText($dll,'different')
$lock=[IO.File]::Open($dll,'Open','Read','Read')
try {
    $blocked=$false
    try { [void]$install.Invoke($null,$params) } catch [IO.IOException] { $blocked=$true }
    if (!$blocked -or [IO.File]::ReadAllText($dll) -ne 'different') { throw 'Accepted or replaced a mismatched locked DLL' }
} finally { $lock.Dispose() }
if ($install.Invoke($null,$params) -ne $directory -or [IO.FileInfo]::new($dll).Length -le 9) {
    throw 'Could not recover after releasing the file'
}
'PASS animation upgrade, backup, rejection of stale DLL and retry'
