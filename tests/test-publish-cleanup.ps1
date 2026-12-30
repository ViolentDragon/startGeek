# All release operations are local fixtures. Unexpected API routes fail the test.
$ErrorActionPreference='Stop'
. (Join-Path $PSScriptRoot '..\src\publish-cleanup.ps1')
function Assert-Result($ok,$message) {
    if(!$ok){throw $message}
    Write-Host "PASS $message"
}
function New-Scenario {
    @{
        verified=$false
        old=@{tag_name='v3.2.9';id=9;prerelease=$false}
        latest=@{tag_name='v3.2.10';id=10;prerelease=$false;assets=@(@{name='Qige.exe'})}
        files=@(@{id=91;name='Qige.exe'},@{id=92;name='extra.zip'},@{id=93;name='other.json'})
        deleted=@()
    }
}
function Confirm-UpdateDownloads($build,$previous,$tag,$hash){
    if($previous -cne 'v3.2.9' -or $tag -cne 'v3.2.10' -or $build -ne 'fixture' -or $hash -ne 'digest'){throw 'Wrong package'}
    if($state.failCheck){throw 'Download failed'}
    $state.verified=$true
}
function Send-GiteeRequest($method,$path){
    if(!$state.verified){throw 'Premature cleanup'}
    switch -Exact ("$method $path"){
        'GET /tags/v3.2.9' {return $state.old}
        'GET /latest' {return $state.latest}
        'GET /9/attach_files' {return $state.files | Select-Object -First 2}
    }
    if($method -cne 'DELETE' -or $path -cnotmatch '^/9/attach_files/(9[123])$'){throw "Unexpected request $method $path"}
    $id=[int]$Matches[1]
    if($id -eq $state.failId){throw 'Interrupted'}
    if($id -notin $state.files.id){throw 'Duplicate deletion'}
    $state.deleted+=$id
    $state.files=@($state.files|Where-Object id -ne $id)
}
function Invoke-Scenario([string]$failure){
    $state.verified=$false
    try{Complete-GiteeCleanup 'v3.2.10' 10 fixture digest}
    catch{if($failure -and $_.Exception.Message -like "$failure*"){return};throw}
    if($failure){throw "Expected $failure"}
}
$state=New-Scenario
$state.failCheck=$true
Invoke-Scenario 'Download failed'
Assert-Result (!$state.deleted.Count) 'failed client verification preserves every file'
$state=New-Scenario
$state.latest.tag_name='v3.2.11'
Invoke-Scenario 'Latest Gitee release changed'
Assert-Result (!$state.deleted.Count) 'a competing release blocks deletion'
$state=New-Scenario
$state.old.id=10
Invoke-Scenario 'Unexpected previous'
Assert-Result (!$state.deleted.Count) 'the current release cannot be a deletion target'
$state=New-Scenario
$state.old=$null
Invoke-Scenario
Assert-Result (!$state.deleted.Count) 'a missing version never selects an older release'
$state=New-Scenario
$state.files[1].id='../10'
Invoke-Scenario 'Unexpected Gitee attachment'
Assert-Result (!$state.deleted.Count) 'validate the entire page before deleting any file'
$state=New-Scenario
$state.failId=92
Invoke-Scenario 'Interrupted'
Assert-Result (($state.deleted -join ',') -eq '91') 'failure stops the batch'
$state.failId=$null
Invoke-Scenario
Invoke-Scenario
Assert-Result (!$state.files.Count -and ($state.deleted -join ',') -eq '91,92,93') 'retry clears all remaining names once and can be repeated'
$state=New-Scenario
Invoke-Scenario
Assert-Result (!$state.files.Count -and $state.deleted.Count -eq 3) 'all attachment pages are cleared'
