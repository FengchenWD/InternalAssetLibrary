param([ValidateSet('Test','Production')][string]$Scope='Test')
& {
    $ErrorActionPreference='Stop'
    $registryPath=if($Scope -eq 'Test'){'HKCU:\Software\FengchenWD\InternalAssetLibrary.R2Test'}else{'HKCU:\Software\FengchenWD\InternalAssetLibrary'}
    $registration=Get-ItemProperty -LiteralPath $registryPath
    $installRoot=[IO.Path]::GetFullPath([string]$registration.InstallLocation)
    $profileRoot=if($Scope -eq 'Test'){
        $canonical=$installRoot.TrimEnd([IO.Path]::DirectorySeparatorChar).ToUpperInvariant()
        $hasher=[Security.Cryptography.SHA256]::Create()
        try{$identity=([BitConverter]::ToString($hasher.ComputeHash([Text.Encoding]::UTF8.GetBytes($canonical)))).Replace('-','').Substring(0,24)}finally{$hasher.Dispose()}
        Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) ('FengchenWD\InternalAssetLibrary.R2TestUpdates\'+$identity)
    }else{Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'FengchenWD\InternalAssetLibrary'}
    $transactions=Join-Path $profileRoot 'updates\transactions'
    if(-not [IO.Directory]::Exists($transactions)){throw 'STOP: no update transactions'}
    $pending=@()
    foreach($directory in Get-ChildItem -LiteralPath $transactions -Directory){
        if(($directory.Attributes -band [IO.FileAttributes]::ReparsePoint) -or $directory.Name -notmatch '^[0-9a-f]{32}$'){continue}
        $journal=Join-Path $directory.FullName 'updater-state.json'
        $transaction=Join-Path $directory.FullName 'transaction.json'
        $runner=Join-Path $directory.FullName 'InternalAssetLibrary.Updater.exe'
        if(-not ([IO.File]::Exists($journal) -and [IO.File]::Exists($transaction) -and [IO.File]::Exists($runner))){continue}
        foreach($file in @($journal,$transaction,$runner)){if(([IO.File]::GetAttributes($file) -band [IO.FileAttributes]::ReparsePoint)){throw 'STOP: recovery link'}}
        $state=Get-Content -LiteralPath $journal -Raw | ConvertFrom-Json
        if($state.Phase -in @('completed','rolled-back')){continue}
        $details=Get-Content -LiteralPath $transaction -Raw | ConvertFrom-Json
        if([IO.Path]::GetFullPath([string]$details.installDirectory) -ine $installRoot -or ([guid]$details.transactionId).ToString('N') -ine $directory.Name){throw 'STOP: transaction ownership mismatch'}
        $pending+=@{Id=$directory.Name;Runner=$runner;Transaction=$transaction;Phase=$state.Phase}
    }
    if($pending.Count -eq 0){Write-Host 'No interrupted update needs recovery.';return}
    foreach($entry in $pending){Write-Host ($entry.Id+'  '+$entry.Phase)}
    $selectedId=Read-Host 'Enter the exact transaction ID to restore its verified previous program files'
    $selected=@($pending | Where-Object {$_.Id -ceq $selectedId})
    if($selected.Count -ne 1){throw 'STOP: no exact transaction selected'}
    if((Read-Host 'Type RECOVER to continue; user media and databases are not restored') -cne 'RECOVER'){throw 'STOP: cancelled'}
    $global:LASTEXITCODE=$null
    & $selected[0].Runner '--transaction' $selected[0].Transaction
    $recoveryExit=$global:LASTEXITCODE
    Write-Host ('UPDATER_NATIVE_EXIT='+$recoveryExit)
    if($recoveryExit -isnot [int] -or $recoveryExit -ne 0){throw 'STOP: recovery did not complete; preserve all evidence'}
}
