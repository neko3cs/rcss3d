#Requires -Version 5.1
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# .NET 11 エージェントを 1 チーム（既定 11 体）または 2 チーム対戦で一括起動する Windows 用ランチャー。
# 1 チーム内の異種タイプ制約（MaxRobotTypeCount=7, MinRobotTypesCount=3, MaxSumTwoRobotTypes=9）を満たすよう
# unum 1..11 に Type 0..3 を配分する。Ctrl+C 終了時に全子プロセスを停止する。

$Bin = if ($env:AGENT_BIN) {
    $env:AGENT_BIN
} else {
    Join-Path $PSScriptRoot 'Rcss3d.Agent\bin\Debug\net11.0\Rcss3d.Agent.exe'
}

$Team = 'FC-neko3cs'
$Opponent = ''
$PlayersRaw = '11'
$Interval = 0.25
$ExtraArgs = [System.Collections.Generic.List[string]]::new()

$i = 0
while ($i -lt $args.Count) {
    switch ($args[$i]) {
        '--team' {
            if ($i + 1 -ge $args.Count) {
                [Console]::Error.WriteLine('Error: --team requires a value.')
                exit 1
            }
            $Team = $args[$i + 1]
            $i += 2
        }
        '--opponent' {
            if ($i + 1 -ge $args.Count) {
                [Console]::Error.WriteLine('Error: --opponent requires a value.')
                exit 1
            }
            $Opponent = $args[$i + 1]
            $i += 2
        }
        '--players' {
            if ($i + 1 -ge $args.Count) {
                [Console]::Error.WriteLine('Error: --players requires a value.')
                exit 1
            }
            $PlayersRaw = $args[$i + 1]
            $i += 2
        }
        '--interval' {
            if ($i + 1 -ge $args.Count) {
                [Console]::Error.WriteLine('Error: --interval requires a value.')
                exit 1
            }
            $Interval = [double]$args[$i + 1]
            $i += 2
        }
        '--' {
            for ($j = $i + 1; $j -lt $args.Count; $j++) {
                $ExtraArgs.Add([string]$args[$j])
            }
            $i = $args.Count
            break
        }
        default {
            $ExtraArgs.Add([string]$args[$i])
            $i += 1
        }
    }
}

if (-not (Test-Path -LiteralPath $Bin -PathType Leaf)) {
    [Console]::Error.WriteLine("Error: agent binary not found at $Bin (run 'make agent-build' first).")
    exit 1
}

$Players = 0
if (-not [int]::TryParse($PlayersRaw, [ref]$Players) -or $Players -lt 1 -or $Players -gt 11) {
    [Console]::Error.WriteLine('Error: --players must be an integer in [1, 11].')
    exit 1
}

# unum:  1  2  3  4  5  6  7  8  9 10 11
$Types = @(0, 0, 0, 0, 1, 1, 1, 2, 2, 3, 3)

$Processes = [System.Collections.Generic.List[System.Diagnostics.Process]]::new()

function Start-Team {
    param(
        [string]$TeamName,
        [string[]]$TeamArgs = @()
    )

    Write-Host "Launching $TeamName ($Players players)..."
    for ($idx = 0; $idx -lt $Players; $idx++) {
        $unum = $idx + 1
        $type = $Types[$idx]

        $argList = [System.Collections.Generic.List[string]]::new()
        $argList.AddRange([string[]]@('--team', $TeamName, '--unum', "$unum", '--type', "$type", '--soccer'))
        if ($TeamArgs.Count -gt 0) {
            $argList.AddRange($TeamArgs)
        }
        if ($ExtraArgs.Count -gt 0) {
            $argList.AddRange($ExtraArgs)
        }

        $proc = Start-Process -FilePath $Bin -ArgumentList $argList -WindowStyle Hidden -PassThru
        $Processes.Add($proc)
        Start-Sleep -Milliseconds ([int]($Interval * 1000))
    }
}

try {
    Start-Team -TeamName $Team
    if ($Opponent) {
        Start-Team -TeamName $Opponent -TeamArgs @('--no-draw')
        Write-Host "All $($Players * 2) players launched ($Team vs $Opponent). Press Ctrl+C to stop."
    } else {
        Write-Host "All $Players players launched ($Team). Press Ctrl+C to stop."
    }

    while ($true) {
        $alive = $false
        foreach ($proc in $Processes) {
            if (-not $proc.HasExited) {
                $alive = $true
                break
            }
        }
        if (-not $alive) {
            break
        }
        Start-Sleep -Milliseconds 200
    }
} finally {
    foreach ($proc in $Processes) {
        if (-not $proc.HasExited) {
            try {
                $proc.Kill()
            } catch {
                # すでに終了している場合は無視
            }
        }
    }
}
