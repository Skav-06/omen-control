# Holds the GPU fan in reverse at two speeds for a while and records the RPM the BIOS reports.
# Run elevated with OmenControl closed. Ends by handing fans back to the BIOS.
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'reverse-test-results.txt'
$bios = Get-CimInstance -Namespace root\wmi -ClassName hpqBIntM
$inCls = Get-CimClass -Namespace root\wmi -ClassName hpqBDataIn
function Bios([int]$type, [byte[]]$data, [string]$method) {
    $in = New-CimInstance -CimClass $inCls -ClientOnly -Property @{
        Sign = [byte[]](0x53,0x45,0x43,0x55); Command = [uint32]0x20008
        CommandType = [uint32]$type; Size = [uint32]$data.Length; hpqBData = [byte[]]$data }
    (Invoke-CimMethod -InputObject $bios -MethodName $method -Arguments @{ InData = $in }).OutData
}
function Arm { Bios 0x10 ([byte[]](0,0,0,0)) hpqBIOSInt4 | Out-Null; Bios 0x2C ([byte[]](0,0,0,0)) hpqBIOSInt128 | Out-Null; Bios 0x2F ([byte[]](0,0,0,0)) hpqBIOSInt128 | Out-Null }
function SetLevels([byte]$cpu, [byte]$gpu) { $d = New-Object byte[] 128; $d[0] = $cpu; $d[1] = $gpu; (Bios 0x2E $d hpqBIOSInt4).rwReturnCode }
function Rpm { $r = Bios 0x2D ([byte[]](0,0,0,0)) hpqBIOSInt128; '{0}/{1}' -f ([int]$r.Data[0] * 100), ([int]$r.Data[1] * 100) }

$lines = @("Reverse test $(Get-Date)")
try {
    Bios 0x27 ([byte[]](0,0,0,0)) hpqBIOSInt4 | Out-Null
    foreach ($step in @(@{n='forward 35'; g=35}, @{n='reverse 35'; g=(35 + 128)}, @{n='reverse 55'; g=(55 + 128)}, @{n='forward 35 again'; g=35})) {
        Arm; $rc = SetLevels 50 $step.g
        for ($s = 1; $s -le 4; $s++) { Start-Sleep 5; Arm; $lines += '{0,-18} t={1,2}s rc={2} CPU/GPU RPM={3}' -f $step.n, ($s * 5), $rc, (Rpm) }
    }
} catch { $lines += "ERROR: $($_.Exception.Message)" }
finally {
    SetLevels 0 0 | Out-Null
    $lines | Set-Content -Encoding utf8 $out
}
