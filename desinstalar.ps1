# Quita Ping Fortnite. Cloudflare WARP se queda instalado.
param([string]$Carpeta = (Join-Path $env:LOCALAPPDATA 'PingFortnite'))
$ErrorActionPreference = 'Stop'
try {
    if (Get-Process | Where-Object { $_.Name -match '^Fortnite(Client|Launcher|Bootstrapper|Game)' }) { throw 'Cierra Fortnite antes de desinstalar.' }
    if ((Read-Host '¿Quitar Ping Fortnite y su historial? (S/N)') -notmatch '^\s*[sS]') { exit 0 }
    Get-Process PingFortnite -ErrorAction SilentlyContinue | Stop-Process -Force
    Start-Sleep 1
    foreach ($lugar in 'Startup', 'Programs') {
        Remove-Item (Join-Path ([Environment]::GetFolderPath($lugar)) 'Ping Fortnite.lnk') -ErrorAction SilentlyContinue
    }
    # Solo devuelve al túnel los rangos que agregó el instalador.
    $registro = Join-Path $Carpeta 'rutas-agregadas.txt'
    $cli = 'Cloudflare WARP', 'Cloudflare One Client' | ForEach-Object { Join-Path $env:ProgramFiles "Cloudflare\$_\warp-cli.exe" } |
        Where-Object { Test-Path $_ } | Select-Object -First 1
    if ($cli -and (Test-Path $registro)) {
        Write-Host 'Devolviendo las rutas de WARP a como estaban...'
        $ErrorActionPreference = 'Continue'
        Get-Content $registro | Where-Object { $_ } | Sort-Object -Unique | ForEach-Object { & $cli tunnel ip remove-range $_ 2>$null | Out-Null }
        & $cli disconnect 2>$null | Out-Null
        $ErrorActionPreference = 'Stop'
    }
    # Borra solo los archivos del programa, nunca la carpeta completa a ciegas.
    'PingFortnite.exe', 'ping-fortnite.json', 'historial.csv', 'partidas.csv', 'cortes.txt', 'rutas-agregadas.txt', 'desinstalar.ps1' |
        ForEach-Object { Remove-Item (Join-Path $Carpeta $_) -ErrorAction SilentlyContinue }
    if ((Test-Path $Carpeta) -and -not (Get-ChildItem $Carpeta -Force)) { Remove-Item $Carpeta }
    Write-Host 'Listo. Si ya no quieres WARP, quítalo en Configuración > Aplicaciones.' -ForegroundColor Green
}
catch { Write-Host $_.Exception.Message -ForegroundColor Red; exit 1 }
