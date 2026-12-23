# Startet das fertige Paket wirklich: Erststart mit Intro, danach der Start, den der Auto-Updater auslöst (--no-boot).
# Nur für einen leeren Rechner (CI) gedacht: FancyEngine ändert dabei Desktop und Autostart des angemeldeten Benutzers.
param(
  [Parameter(Mandatory)] [string] $Exe,
  [Parameter(Mandatory)] [string] $OutDir,
  [int] $TimeoutSeconds = 120
)
$ErrorActionPreference = 'Stop'
$Exe = (Resolve-Path $Exe).Path
New-Item -ItemType Directory -Force -Path $OutDir | Out-Null
$OutDir = (Resolve-Path $OutDir).Path
$config = Join-Path $OutDir 'config'
$env:FANCYENGINE_CONFIG_DIR = $config
$env:FANCYENGINE_TRACE = '1'
Add-Type -AssemblyName System.Windows.Forms, System.Drawing

function Save-Screen([string] $name) {
  try {
    $b = [System.Windows.Forms.Screen]::PrimaryScreen.Bounds
    $bmp = [System.Drawing.Bitmap]::new($b.Width, $b.Height)
    $g = [System.Drawing.Graphics]::FromImage($bmp)
    $g.CopyFromScreen($b.Location, [System.Drawing.Point]::Empty, $b.Size)
    $bmp.Save((Join-Path $OutDir "$name.png"))
    $g.Dispose(); $bmp.Dispose()
  } catch { Write-Host "Kein Bildschirmfoto: $_" }
}

function Test-Start([string] $name, [string[]] $arguments, [switch] $Locked) {
  Write-Host "== $name"
  $trace = Join-Path $config 'startup.txt'
  if (Test-Path $trace) { Remove-Item $trace }
  $options = @{ FilePath = $Exe; PassThru = $true }
  if ($arguments) { $options.ArgumentList = $arguments }
  $p = Start-Process @options
  $ready = $false
  $end = (Get-Date).AddSeconds($TimeoutSeconds)
  while (-not $ready -and (Get-Date) -lt $end -and -not $p.HasExited) {
    Start-Sleep -Milliseconds 500
    $ready = (Test-Path $trace) -and ((Get-Content $trace -Raw) -match 'Alles bereit')
  }
  Save-Screen "$name-bereit"
  # Noch 15 s laufen lassen: hier endet das Intro und die Nacharbeit (Registrierung, Videos, App-Liste) läuft
  if ($ready) { [void] $p.WaitForExit(15000) }
  Save-Screen "$name-danach"
  if (Test-Path $trace) { Get-Content $trace | Write-Host }
  $log = Join-Path $config 'error.log'
  if (Test-Path $log) { Write-Host '-- error.log'; Get-Content $log -TotalCount 60 | Write-Host }
  if ($p.HasExited) { throw "${name}: FancyEngine hat sich beendet (Code $($p.ExitCode))" }
  if (-not $ready) { throw "${name}: nach $TimeoutSeconds s nicht bereit" }
  $p.Refresh()
  Write-Host ("Läuft, antwortet={0}, {1:0} MB" -f $p.Responding, ($p.PrivateMemorySize64 / 1MB))
  if (-not $p.Responding) { throw "${name}: Oberfläche reagiert nicht" }

  # Der Sperrbildschirm lässt sich absichtlich nicht von außen beenden
  if ($Locked) {
    $p.Kill(); [void] $p.WaitForExit(10000)
    return
  }
  # Beenden wie der Installer
  $quit = [System.Threading.EventWaitHandle]::OpenExisting('Local\FancyEngine.Quit')
  [void] $quit.Set(); $quit.Dispose()
  if (-not $p.WaitForExit(20000)) { $p.Kill(); throw "${name}: beendet sich nicht" }
}

Test-Start 'erststart' @()
Test-Start 'nach-update' @('--no-boot') -Locked
# Aufräumen beim Beenden darf keine Ausnahme mehr werfen
$log = Join-Path $config 'error.log'
if ((Test-Path $log) -and (Select-String -Path $log -Pattern 'DesktopLayer.Detach' -Quiet)) { throw 'Aufräumen der Desktop-Fenster fehlgeschlagen' }
Write-Host 'Starttest erfolgreich.'
