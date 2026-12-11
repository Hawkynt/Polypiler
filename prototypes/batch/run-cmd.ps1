# Runs every generated script of the spike #2232 under cmd.exe three times and writes the wall-clock
# seconds and whether the output equals the expected results.
param([string]$Dir)
Set-Location $Dir
Set-Content -Path EMPTY.BAT -Value "@ECHO OFF" -Encoding ascii
$rows = @("| Script | Run | Seconds | Output equals expected |", "| --- | ---: | ---: | --- |")
$fixed = @{ BASE = "baseline.expected.txt"; OPT1 = "option1-nibble.expected.txt"; OPT2 = "option2-byte.expected.txt" }
$files = @("EMPTY.BAT", "BASE.BAT", "OPT1.BAT", "OPT2.BAT") + (Get-ChildItem -Name -Filter "*.*.BAT" | Sort-Object)
foreach ($file in $files) {
  if (-not (Test-Path $file)) { continue }
  $script = $file.Substring(0, $file.Length - 4)
  $exp = if ($fixed.ContainsKey($script)) { $fixed[$script] } elseif ($script -eq "EMPTY") { $null } else { $script.Split('.')[0] + ".expected.txt" }
  foreach ($run in 1..3) {
    $work = Join-Path $PWD ("w-" + [guid]::NewGuid().ToString("N"))
    New-Item -ItemType Directory $work | Out-Null
    Copy-Item $file (Join-Path $work "K.BAT")
    Push-Location $work
    $t = Measure-Command { cmd.exe /d /c "K.BAT > OUT.TXT" }
    Pop-Location
    $ok = "n/a"
    if ($exp) {
      $a = (Get-Content (Join-Path $work "OUT.TXT") | Where-Object { $_ -ne "" }) -join "`n"
      $b = (Get-Content $exp | Where-Object { $_ -ne "" }) -join "`n"
      $ok = if ($a -eq $b) { "yes" } else { "no" }
    }
    $rows += "| $script | $run | $([math]::Round($t.TotalSeconds, 2)) | $ok |"
  }
}
$rows | Set-Content -Path cmd.md -Encoding utf8
Get-Content cmd.md
