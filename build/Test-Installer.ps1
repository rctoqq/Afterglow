$ErrorActionPreference='Stop'
$root=Split-Path $PSScriptRoot -Parent
$dir=Join-Path ([IO.Path]::GetTempPath()) ('AfterglowTest-'+[guid]::NewGuid().ToString('N'))
$setup=Join-Path $root 'release\Afterglow-Setup.exe'
try {
 $p=Start-Process $setup -ArgumentList @('/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART','/NOICONS',('/DIR="'+$dir+'"')) -PassThru -Wait
 if($p.ExitCode -ne 0){throw "Installer failed: $($p.ExitCode)"}
 foreach($file in @('Afterglow.exe','LICENSE.txt','USER-GUIDE.txt','Discord-Afterglow.png')){if(!(Test-Path (Join-Path $dir $file))){throw "Missing installed file: $file"}}
 if(Get-ChildItem $dir -Recurse -File | Where-Object {$_.Extension -in '.cs','.xaml','.pdb','.cmd','.ps1','.iss'}){throw 'Source or development file found in installed payload.'}
 $p=Start-Process (Join-Path $dir 'Afterglow.exe') -ArgumentList '--smoke-test' -PassThru
 if(!$p.WaitForExit(30000)){$p.Kill();throw 'Installed app smoke test timed out.'}
 if($p.ExitCode -ne 0){throw 'Installed app smoke test failed.'}
} finally {
 $uninstaller=Get-ChildItem $dir -Filter 'unins*.exe' -ErrorAction SilentlyContinue | Select-Object -First 1
 if($uninstaller){$p=Start-Process $uninstaller.FullName -ArgumentList '/VERYSILENT','/SUPPRESSMSGBOXES','/NORESTART' -PassThru -Wait; if($p.ExitCode -ne 0){throw 'Uninstall failed.'}}
}
Write-Host 'Installer and installed smoke tests passed.'
