$ErrorActionPreference='Stop'
$root=(Resolve-Path "$PSScriptRoot\..").Path
$w='C:\menu'; New-Item -ItemType Directory $w,"$w\folder" -Force | Out-Null; Set-Location $w
Set-Content "$w\film.mkv" x; Set-Content "$w\note.txt" x; Copy-Item "$env:SystemRoot\System32\notepad.exe" "$w\app.exe"
& $env:ComSpec /d /c "`"$root\src\MediaMatch.ShellExtension\BuildExplorerCommand.cmd`" x64 MediaMatch.ExplorerMenu.dll"
$tools = & "${env:ProgramFiles(x86)}\Microsoft Visual Studio\Installer\vswhere.exe" -all -products '*' -prerelease -find 'VC\Auxiliary\Build\vcvars64.bat' | Select-Object -First 1
& $env:ComSpec /d /c "call `"$tools`" >nul && cl /nologo /std:c++17 /EHsc /MT /DUNICODE /D_UNICODE `"$root\tmp-menu\probe.cpp`" shell32.lib ole32.lib user32.lib advapi32.lib"
icacls $w /grant 'Everyone:(OI)(CI)F' | Out-Null
$id='{8c1f6d0e-4b0a-4a53-9c58-2f7e6b3d91a4}'
Get-ComputerInfo OsName,OsVersion | Format-List | Out-Host
Get-ItemProperty HKLM:\SOFTWARE\Microsoft\Windows\CurrentVersion\Policies\System | Select-Object EnableLUA | Out-Host

$user=@'
$ErrorActionPreference='Stop'; $w='C:\menu'; $id='{8c1f6d0e-4b0a-4a53-9c58-2f7e6b3d91a4}'; $log="$w\log.txt"; Set-Location $w
function Reg($hive,$class,$never,$default){
  $k=[Microsoft.Win32.Registry]::$hive
  $c=$k.CreateSubKey("Software\Classes\CLSID\$id"); $c.SetValue('AppPath',"$w\app.exe"); $s=$c.CreateSubKey('InprocServer32'); $s.SetValue('',"$w\MediaMatch.ExplorerMenu.dll"); $s.SetValue('ThreadingModel','Apartment')
  $u=[Microsoft.Win32.Registry]::CurrentUser.CreateSubKey("Software\Classes\CLSID\$id"); $u.SetValue('AppPath',"$w\app.exe")
  foreach($t in $class){ $v=$k.CreateSubKey("Software\Classes\$t\shell\MediaMatch.Open"); if($default){$v.SetValue('','Open in Media Match')}; $v.SetValue('ExplorerCommandHandler',$id); if($never){$v.SetValue('NeverDefault','')}
    $p=$k.CreateSubKey("Software\Classes\$t\shell\MmPlain"); $p.SetValue('','PlainVerb'); $p.CreateSubKey('command').SetValue('','notepad.exe "%1"') }
}
function Unreg { foreach($h in 'CurrentUser','LocalMachine'){ $k=[Microsoft.Win32.Registry]::$h; $k.DeleteSubKeyTree("Software\Classes\CLSID\$id",$false); foreach($t in '*','Directory','AllFilesystemObjects'){ foreach($v in 'MediaMatch.Open','MmPlain'){ $k.DeleteSubKeyTree("Software\Classes\$t\shell\$v",$false) } } } }

foreach($v in @(@('as shipped',$true,$true),@('no NeverDefault',$false,$true))){
  Unreg2; Reg CurrentUser @('*','Directory') $v[1] $v[2]; Add-Content $log "== $($v[0]) as $env:USERNAME"
  & "$w\probe.exe" $log user "$w\film.mkv" "$w\folder" }
'@
$user=$user.Replace('function Unreg ','function Unreg2 ').Replace("'CurrentUser','LocalMachine'","'CurrentUser'")
Set-Content "$w\user.ps1" $user
$pw=ConvertTo-SecureString 'Tmp-Probe-9431!x' -AsPlainText -Force
New-LocalUser menuuser -Password $pw | Out-Null; Add-LocalGroupMember Users menuuser
$c=[pscredential]::new("$env:COMPUTERNAME\menuuser",$pw)
$p=Start-Process powershell.exe -Credential $c -LoadUserProfile -WorkingDirectory $w -ArgumentList "-NoProfile -ExecutionPolicy Bypass -File $w\user.ps1" -PassThru -RedirectStandardError "$w\err.txt" -RedirectStandardOutput "$w\out.txt"
$p.WaitForExit(90000) | Out-Null
Get-Content "$w\err.txt","$w\out.txt"
Get-Content "$w\log.txt"
