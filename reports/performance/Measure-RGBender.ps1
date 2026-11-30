param(
    [Parameter(Mandatory)]
    [ValidatePattern('^\d+\.\d+\.\d+$')]
    [string]$Version,

    [Parameter(Mandatory)]
    [ValidatePattern('^[A-Za-z0-9][A-Za-z0-9-]*$')]
    [string]$Scenario,

    [ValidateRange(1, 3600)]
    [int]$Seconds = 20,

    [ValidateRange(50, 10000)]
    [int]$IntervalMilliseconds = 1000,

    [string]$OutputDirectory,

    [switch]$Launch
)
$ErrorActionPreference='Stop'
$root=Join-Path $env:LOCALAPPDATA 'Programs\RGBender'
$executable=Join-Path $root 'RGBender.exe'
$installed=(Get-Item -LiteralPath $executable).VersionInfo.ProductVersion -split '\+', 2
if ($installed[0] -ne $Version) {
    throw "Installed RGBender version is $($installed[0]). Use that value for -Version."
}
if (!$OutputDirectory) {
    $runs=Join-Path $env:LOCALAPPDATA 'RGBender\benchmarks'
    $OutputDirectory=Join-Path $runs (Get-Date -Format 'yyyyMMdd-HHmmss-fff')
}
$output=(New-Item -ItemType Directory -Path $OutputDirectory -Force).FullName
$name="$Version-$Scenario"
if ((Test-Path -LiteralPath (Join-Path $output "$name.csv")) -or
    (Test-Path -LiteralPath (Join-Path $output "$name.json"))) {
    throw "A sample already exists for $name in $output. Choose a new output directory."
}
$logical=(Get-CimInstance Win32_ComputerSystem).NumberOfLogicalProcessors
function Get-RgbenderProcesses {
    @(Get-Process RGBender,OpenRGB -ErrorAction SilentlyContinue | Where-Object {
        $_.Path -eq (Join-Path $root 'RGBender.exe') -or $_.Path -eq (Join-Path $root 'engine\OpenRGB.exe')
    })
}
$previous=@{}
$samples=[System.Collections.Generic.List[object]]::new()
$clock=[Diagnostics.Stopwatch]::StartNew()
$firstWindow=$null
if ($Launch) {
    if ((Get-Process RGBender -ErrorAction SilentlyContinue)) { throw 'Exit RGBender before taking a startup sample.' }
    $app=Start-Process -FilePath $executable -PassThru
    $previous[$app.Id]=0.0
}
$previousTime=0.0
do {
    $processes=Get-RgbenderProcesses
    $elapsed=$clock.Elapsed.TotalSeconds
    $period=$elapsed-$previousTime
    $previousTime=$elapsed
    $cpu=@{RGBender=0.0; OpenRGB=0.0}
    $working=@{RGBender=0.0; OpenRGB=0.0}
    $private=@{RGBender=0.0; OpenRGB=0.0}
    foreach ($p in $processes) {
        $total=$p.TotalProcessorTime.TotalSeconds
        if ($previous.ContainsKey($p.Id) -or $Launch) {
            $cpu[$p.Name]+=100*($total-$previous[$p.Id])/$period/$logical
        }
        $previous[$p.Id]=$total
        $working[$p.Name]+=$p.WorkingSet64/1MB
        $private[$p.Name]+=$p.PrivateMemorySize64/1MB
        if ($p.Name -eq 'RGBender' -and !$firstWindow -and $p.MainWindowHandle -ne 0 -and $p.Responding) {
            $firstWindow=$elapsed
        }
    }
    if ($elapsed -ge $IntervalMilliseconds/1000 -or $Launch) {
        if (!$Launch -and !($processes.Name -contains 'RGBender')) { throw 'RGBender exited during the measurement.' }
        $samples.Add([pscustomobject]@{
            Version=$Version
            Scenario=$Scenario
            Seconds=[Math]::Round($elapsed,3)
            Interval=[Math]::Round($period,3)
            AppCpu=[Math]::Round($cpu.RGBender,4)
            EngineCpu=[Math]::Round($cpu.OpenRGB,4)
            AppWorkingMiB=[Math]::Round($working.RGBender,2)
            EngineWorkingMiB=[Math]::Round($working.OpenRGB,2)
            AppPrivateMiB=[Math]::Round($private.RGBender,2)
            EnginePrivateMiB=[Math]::Round($private.OpenRGB,2)
        })
    }
    if ($clock.Elapsed.TotalSeconds -lt $Seconds) { Start-Sleep -Milliseconds $IntervalMilliseconds }
} while ($elapsed -lt $Seconds)
$averages=@{}
foreach ($field in 'AppCpu','EngineCpu','AppWorkingMiB','EngineWorkingMiB','AppPrivateMiB','EnginePrivateMiB') {
    $summary=$samples | Measure-Object -Property $field -Average -Maximum
    $averages[$field]=[ordered]@{ Mean=[Math]::Round($summary.Average,3); Peak=[Math]::Round($summary.Maximum,3) }
}
$samples | Export-Csv -LiteralPath (Join-Path $output "$name.csv") -NoTypeInformation
$report=[ordered]@{ Version=$Version; Scenario=$Scenario; LogicalProcessors=$logical; Samples=$samples.Count
    FirstWindowSeconds=if($Launch -and $firstWindow){ [Math]::Round($firstWindow,3) }else{ $null }
    Statistics=$averages
}
$report | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath (Join-Path $output "$name.json") -Encoding utf8
$report | ConvertTo-Json -Depth 5
Write-Host "Saved samples in $output"
