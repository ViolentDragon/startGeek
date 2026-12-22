param([string]$EverythingPath = $env:EVERYTHING_EXE, [string]$Testing = (Join-Path $PSScriptRoot 'verify'))
$ErrorActionPreference='Stop'

$instance='QigeVerification'+$PID
$engine=$EverythingPath
if (!$engine) {
  $locations = @(
    (Get-ItemProperty 'HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Everything' -ErrorAction SilentlyContinue).InstallLocation
    (Get-ItemProperty 'HKCU:\SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\Everything' -ErrorAction SilentlyContinue).InstallLocation
    (Join-Path $env:ProgramFiles 'Everything')
  )
  $engine = $locations | Where-Object { $_ } | ForEach-Object { Join-Path $_ 'Everything.exe' } | Where-Object { Test-Path -LiteralPath $_ -PathType Leaf } | Select-Object -First 1
}
if (!$engine -or !(Test-Path -LiteralPath $engine -PathType Leaf)) { throw 'Supply -EverythingPath with the path to Everything.exe.' }
$arguments='-instance '+$instance+' -startup -nodb -config "'+(Join-Path $testing 'test.ini')+'"'
$process=Start-Process -FilePath $engine -ArgumentList $arguments -WorkingDirectory $testing -PassThru -WindowStyle Hidden
try{
  $marker=Join-Path $testing 'fixture\opened.ok'
  if(Test-Path -LiteralPath $marker){[IO.File]::WriteAllText($marker,'')}
  $out=Join-Path $testing 'result.log'
  $start = New-Object System.Diagnostics.ProcessStartInfo
  $start.FileName=Join-Path $testing 'Test.exe'
  $start.Arguments='"'+$testing+'" '+$instance
  $start.WorkingDirectory=$testing
  $start.UseShellExecute=$false
  $start.CreateNoWindow=$true
  $start.RedirectStandardOutput=$true
  $start.RedirectStandardError=$true
  $test=[Diagnostics.Process]::Start($start)
  try {
    $stdout=$test.StandardOutput.ReadToEndAsync()
    $stderr=$test.StandardError.ReadToEndAsync()
    # Includes separate updater, restart and rollback processes as well as the desktop tests.
    if(!$test.WaitForExit(90000)){ $test.Kill();throw 'Interface test timed out' }
    $test.WaitForExit()
    [IO.File]::WriteAllText($out,$stdout.Result)
    [IO.File]::WriteAllText((Join-Path $testing 'error.log'),$stderr.Result)
    Write-Output $stdout.Result
    if($test.ExitCode -ne 0){throw ('Interface test exit code ' + $test.ExitCode)}
  } finally {$test.Dispose()}
}finally{
  if(!$process.HasExited){$quit=Start-Process -FilePath $engine -ArgumentList ('-instance '+$instance+' -exit') -WindowStyle Hidden -PassThru;[void]$quit.WaitForExit(3000);if(!$process.WaitForExit(3000)){$process.Kill()}}
}
