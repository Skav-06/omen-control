# Finds the lowest fan level each fan actually honours. Run elevated, with OmenControl closed.
# Steps one fan down through low levels while the other is held at a fixed level, and records measured RPM.
# Level 0 is not tested: the BIOS treats 0 as "return to automatic control".
param([int]$HoldSeconds = 7)
$ErrorActionPreference = 'Stop'
$out = Join-Path $PSScriptRoot 'fan-floor-results.txt'
$bios = Get-CimInstance -Namespace root\wmi -ClassName hpqBIntM
$inCls = Get-CimClass -Namespace root\wmi -ClassName hpqBDataIn

function Bios([int]$type, [byte[]]$data, [int]$outSize) {
    $method = switch ($outSize) { 0 {'hpqBIOSInt0'} 4 {'hpqBIOSInt4'} default {'hpqBIOSInt128'} }
    $in = New-CimInstance -CimClass $inCls -ClientOnly -Property @{
        Sign = [byte[]](0x53,0x45,0x43,0x55); Command = [uint32]0x20008
        CommandType = [uint32]$type; Size = [uint32]$data.Length; hpqBData = [byte[]]$data }
    (Invoke-CimMethod -InputObject $bios -MethodName $method -Arguments @{ InData = $in }).OutData
}
function SetLevels([byte]$cpu, [byte]$gpu) { $d = New-Object byte[] 128; $d[0] = $cpu; $d[1] = $gpu; (Bios 0x2E $d 0).rwReturnCode }
function Rpm { $r = Bios 0x2D ([byte[]](0,0,0,0)) 128; @(([int]$r.Data[0] * 100), ([int]$r.Data[1] * 100)) }

$lines = @("Fan floor test $(Get-Date)")
Bios 0x27 ([byte[]](0,0,0,0)) 0 | Out-Null   # max fan off
try {
    foreach ($fan in 1, 0) {
        $name = @('CPU', 'GPU')[$fan]
        $lines += "--- $name fan (other fan held at level 40)"
        foreach ($lvl in 21, 18, 15, 12, 10, 8, 6, 4, 2, 1) {
            $rc = if ($fan -eq 1) { SetLevels 40 $lvl } else { SetLevels $lvl 40 }
            Start-Sleep -Seconds $HoldSeconds
            $rpm = Rpm
            $lines += '{0} level {1,2} (asked {2,4} RPM): rc={3} measured CPU={4} GPU={5}' -f $name, $lvl, ($lvl * 100), $rc, $rpm[0], $rpm[1]
            Write-Host $lines[-1]
        }
    }
}
catch {
    $lines += "ERROR: $($_.Exception.Message) at line $($_.InvocationInfo.ScriptLineNumber)"
}
finally {
    SetLevels 0 0 | Out-Null   # hand control back to the BIOS
    $lines | Set-Content -Encoding utf8 $out
}
