#requires -Version 5.1
$ErrorActionPreference = 'Continue'
$log = 'D:\personal agents\porthole-win\tools\fix-adb-driver.log'
"=== start $(Get-Date -Format 'yyyy-MM-dd HH:mm:ss') ===" | Out-File $log -Encoding utf8

function W($m) { $m | Out-File $log -Append -Encoding utf8 }

$adb = 'D:\personal agents\porthole-win\vendor\adb.exe'
$guid = '{F72FE0D4-CBCB-407d-8814-9ED673D0DD6B}'

$dev = Get-PnpDevice -PresentOnly -ErrorAction SilentlyContinue |
    Where-Object {
        $_.Status -eq 'OK' -and $_.FriendlyName -match 'ADB Interface|Android ADB|Composite ADB'
    } |
    Select-Object -First 1

if (-not $dev) {
    W 'NO_ADB_INTERFACE'
    exit 2
}
$id = $dev.InstanceId
W "instance: $id"

$rp = "HKLM:\SYSTEM\CurrentControlSet\Enum\$id\Device Parameters"
W "regpath: $rp"
if (-not (Test-Path $rp)) { W 'REG_PATH_MISSING'; exit 3 }

try {
    New-ItemProperty -Path $rp -Name 'DeviceInterfaceGUIDs' -PropertyType MultiString -Value @($guid) -Force | Out-Null
    W "registry: DeviceInterfaceGUIDs=$guid written"
} catch {
    W "REG_WRITE_FAILED: $($_.Exception.Message)"
    exit 4
}

$v = (Get-ItemProperty -Path $rp -Name 'DeviceInterfaceGUIDs' -ErrorAction SilentlyContinue).DeviceInterfaceGUIDs
W "verify: $v"

try {
    $r = & pnputil /restart-device "$id" 2>&1 | Out-String
    W "pnputil: $($r.Trim())"
} catch {
    W "PNPUTIL_FAILED: $($_.Exception.Message)"
}

Start-Sleep -Seconds 6

$ifaces = (Get-PnpDeviceProperty -InstanceId $id -KeyName 'DEVPKEY_Device_Interfaces' -ErrorAction SilentlyContinue).Data
W "interfaces: $ifaces"

& $adb kill-server 2>&1 | Out-Null
Start-Sleep -Seconds 1
& $adb start-server 2>&1 | Out-Null
Start-Sleep -Seconds 2

for ($i = 1; $i -le 12; $i++) {
    $out = (& $adb devices -l 2>&1 | Out-String)
    W "try $i : $($out.Trim())"
    if ($out -match "\s(device|unauthorized)\s*$" -or $out -match "\tdevice|\tunauthorized") { break }
    Start-Sleep -Seconds 3
}

W '=== done ==='
