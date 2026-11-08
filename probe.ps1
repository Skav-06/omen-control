# Read-only OMEN BIOS probe. Sends GET queries only; results go to probe-output.txt.
$ErrorActionPreference = 'Stop'
$outFile = Join-Path $PSScriptRoot 'probe-output.txt'
$bios = Get-CimInstance -Namespace root\wmi -ClassName hpqBIntM
$inCls = Get-CimClass -Namespace root\wmi -ClassName hpqBDataIn

function Invoke-Bios([int]$command, [int]$type, [byte[]]$data, [int]$outSize) {
    $method = switch ($outSize) { 0 {'hpqBIOSInt0'} 4 {'hpqBIOSInt4'} 128 {'hpqBIOSInt128'} 1024 {'hpqBIOSInt1024'} default {'hpqBIOSInt4096'} }
    $in = New-CimInstance -CimClass $inCls -ClientOnly -Property @{
        Sign = [byte[]](0x53,0x45,0x43,0x55); Command = [uint32]$command
        CommandType = [uint32]$type; Size = [uint32]$data.Length; hpqBData = [byte[]]$data }
    $r = Invoke-CimMethod -InputObject $bios -MethodName $method -Arguments @{ InData = $in }
    [pscustomobject]@{ Return = $r.OutData.rwReturnCode; Data = $r.OutData.Data }
}
function Hex($b, $n = 24) { (($b | Select-Object -First $n) | ForEach-Object { '{0:X2}' -f $_ }) -join ' ' }

$GM = 0x20008; $LB = 0x20009
$queries = @(
    @{ Name = 'System design data';     Cmd = $GM; Type = 0x28; Out = 128; Data = [byte[]](0,0,0,0) },
    @{ Name = 'Fan count';              Cmd = $GM; Type = 0x10; Out = 4;   Data = [byte[]](0,0,0,0) },
    @{ Name = 'Fan type/capabilities';  Cmd = $GM; Type = 0x2C; Out = 128; Data = [byte[]](0,0,0,0) },
    @{ Name = 'Fan speeds (x100 RPM)';  Cmd = $GM; Type = 0x2D; Out = 128; Data = [byte[]](0,0,0,0) },
    @{ Name = 'Fan table';              Cmd = $GM; Type = 0x2F; Out = 128; Data = [byte[]](0,0,0,0) },
    @{ Name = 'Max fan state';          Cmd = $GM; Type = 0x26; Out = 4;   Data = [byte[]](0,0,0,0) },
    @{ Name = 'Temp IR/chassis';        Cmd = $GM; Type = 0x23; Out = 4;   Data = [byte[]](0,0,0,0) },
    @{ Name = 'Temp ambient';           Cmd = $GM; Type = 0x23; Out = 4;   Data = [byte[]](1,0,0,0) },
    @{ Name = 'Temp PCH';               Cmd = $GM; Type = 0x23; Out = 4;   Data = [byte[]](2,0,0,0) },
    @{ Name = 'Temp VR';                Cmd = $GM; Type = 0x23; Out = 4;   Data = [byte[]](3,0,0,0) },
    @{ Name = 'GPU power state';        Cmd = $GM; Type = 0x21; Out = 4;   Data = [byte[]](0,0,0,0) },
    @{ Name = 'Power data (PL4,cTDP)';  Cmd = $GM; Type = 0x2A; Out = 128; Data = [byte[]]@() },
    @{ Name = 'Load line';              Cmd = $GM; Type = 0x36; Out = 128; Data = [byte[]](0,13,0,0) },
    @{ Name = 'OC: core ratio';         Cmd = $GM; Type = 0x36; Out = 128; Data = [byte[]](0,0,0,0) },
    @{ Name = 'OC: voltage offset';     Cmd = $GM; Type = 0x36; Out = 128; Data = [byte[]](0,3,0,0) },
    @{ Name = 'OC: P-core count';       Cmd = $GM; Type = 0x35; Out = 128; Data = [byte[]](0,2,0,0) },
    @{ Name = 'OC: E-core count';       Cmd = $GM; Type = 0x35; Out = 128; Data = [byte[]](0,3,0,0) },
    @{ Name = 'OC: P-core ratios now';  Cmd = $GM; Type = 0x36; Out = 128; Data = [byte[]](0,5,0,0) },
    @{ Name = 'OC: E-core ratios now';  Cmd = $GM; Type = 0x36; Out = 128; Data = [byte[]](0,10,0,0) },
    @{ Name = 'Graphics mode';          Cmd = 1;   Type = 0x52; Out = 4;   Data = [byte[]](0,0,0,0) },
    @{ Name = 'Light bar support';      Cmd = $GM; Type = 0x01; Out = 4;   Data = [byte[]]@() },
    @{ Name = 'Light bar colour';       Cmd = $LB; Type = 0x02; Out = 128; Data = [byte[]](0,0,0,0) },
    @{ Name = 'Light bar brightness';   Cmd = $LB; Type = 0x04; Out = 128; Data = [byte[]](0,0,0,0) }
)
$lines = foreach ($q in $queries) {
    try {
        $r = Invoke-Bios $q.Cmd $q.Type $q.Data $q.Out
        '{0,-24} rc={1}  {2}' -f $q.Name, $r.Return, (Hex $r.Data)
    } catch { '{0,-24} ERROR: {1}' -f $q.Name, $_.Exception.Message }
}
$lines | Set-Content -Encoding utf8 $outFile
$lines
