param(
    [string]$VmUser = $env:USERNAME,
    [int]$Port = 19527
)
$ErrorActionPreference = 'Stop'

$scriptRoot = Split-Path -Parent $MyInvocation.MyCommand.Path
$dir = 'C:\ProgramData\ego-bridge'
New-Item -ItemType Directory -Force $dir | Out-Null

Stop-Process -Name ego-agentd -Force -ErrorAction SilentlyContinue
Start-Sleep -Milliseconds 500

Copy-Item (Join-Path $scriptRoot 'token.txt') "$dir\token.txt" -Force
Copy-Item (Join-Path $scriptRoot 'ego-agentd.cs') "$dir\ego-agentd.cs" -Force
& icacls.exe $dir /grant '*S-1-1-0:(OI)(CI)RX' | Out-Null

& 'C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe' /nologo /target:winexe /r:System.Web.Extensions.dll "/out:$dir\ego-agentd.exe" "$dir\ego-agentd.cs"
if ($LASTEXITCODE -ne 0) { throw "csc failed: $LASTEXITCODE" }
& icacls.exe "$dir\ego-agentd.exe" /grant '*S-1-1-0:RX' | Out-Null

& netsh.exe advfirewall firewall delete rule name="ego-bridge-$Port" 2>$null | Out-Null
& netsh.exe advfirewall firewall add rule name="ego-bridge-$Port" dir=in action=allow protocol=TCP localport=$Port profile=any | Out-Null

# Enable single-session RDP + Dynamic Resolution support
Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server' -Name fDenyTSConnections -Value 0 -Type DWord -Force
Set-ItemProperty -Path 'HKLM:\SYSTEM\CurrentControlSet\Control\Terminal Server' -Name fSingleSessionPerUser -Value 1 -Type DWord -Force
& netsh.exe advfirewall firewall add rule name="ego-rdp-3389" dir=in action=allow protocol=TCP localport=3389 profile=any 2>$null | Out-Null
Set-Service TermService -StartupType Automatic
Start-Service TermService -ErrorAction SilentlyContinue
Set-Service VirtioFsSvc -StartupType Automatic -ErrorAction SilentlyContinue
Start-Service VirtioFsSvc -ErrorAction SilentlyContinue

# Register interactive non-elevated (Medium integrity) tasks in the user's desktop session
$trg  = New-ScheduledTaskTrigger -AtLogOn -User $VmUser
$prin = New-ScheduledTaskPrincipal -UserId $VmUser -LogonType Interactive -RunLevel Limited
$set  = New-ScheduledTaskSettingsSet -AllowStartIfOnBatteries -DontStopIfGoingOnBatteries -ExecutionTimeLimit ([TimeSpan]::Zero) -RestartCount 999 -RestartInterval (New-TimeSpan -Minutes 1)

$act1 = New-ScheduledTaskAction -Execute 'C:\Program Files\Citro Labs\ego lite\Application\ego.exe' -Argument '--start-maximized'
Register-ScheduledTask -TaskName 'EgoLaunch' -Action $act1 -Trigger $trg -Principal $prin -Settings $set -Force | Out-Null

$act2 = New-ScheduledTaskAction -Execute "$dir\ego-agentd.exe"
Register-ScheduledTask -TaskName 'EgoBridged' -Action $act2 -Trigger $trg -Principal $prin -Settings $set -Force | Out-Null

Start-ScheduledTask -TaskName 'EgoBridged'
Start-Sleep -Seconds 2
Write-Output 'EGO_BRIDGE_INSTALLED_OK'
