# Read-only: asks the BIOS tuning interface (0x36) for IccMax / load line, and reads power data (0x2A).
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'power-probe-results.txt'
$bios = Get-CimInstance -Namespace root\wmi -ClassName hpqBIntM
$inCls = Get-CimClass -Namespace root\wmi -ClassName hpqBDataIn
function Bios([int]$type, [byte[]]$data) {
    $in = New-CimInstance -CimClass $inCls -ClientOnly -Property @{
        Sign = [byte[]](0x53,0x45,0x43,0x55); Command = [uint32]0x20008
        CommandType = [uint32]$type; Size = [uint32]$data.Length; hpqBData = [byte[]]$data }
    (Invoke-CimMethod -InputObject $bios -MethodName hpqBIOSInt128 -Arguments @{ InData = $in }).OutData
}
function Hex($b) { (($b | Select-Object -First 16) | ForEach-Object { '{0:X2}' -f $_ }) -join ' ' }
$lines = @()
try {
    foreach ($q in @(@{n='IccMax (0x36 0,15)'; t=0x36; d=[byte[]](0,15,0,0)},
                     @{n='Load line (0x36 0,13)'; t=0x36; d=[byte[]](0,13,0,0)},
                     @{n='Two-byte PL (0x36 0x20,0)'; t=0x36; d=[byte[]](0x20,0,0,0)},
                     @{n='Power data (0x2A)'; t=0x2A; d=[byte[]]@()})) {
        $r = Bios $q.t $q.d
        $lines += '{0,-28} rc={1} {2}' -f $q.n, $r.rwReturnCode, (Hex $r.Data)
    }
} catch { $lines += "ERROR: $($_.Exception.Message)" }
$lines | Set-Content -Encoding utf8 $out
