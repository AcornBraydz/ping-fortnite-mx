# Instala Ping Fortnite México. Se puede volver a ejecutar para actualizar o reparar.
param(
    [string]$Carpeta = (Join-Path $env:LOCALAPPDATA 'PingFortnite'),
    [switch]$SoloCompilar,  # no toca WARP ni el inicio de Windows
    [switch]$SinInicio,     # no crea accesos directos ni abre el programa
    [switch]$AceptoTerminos # ya leí y acepto los términos de Cloudflare
)
$ErrorActionPreference = 'Stop'
$repo = $PSScriptRoot

function Paso([string]$texto) { Write-Host ''; Write-Host "> $texto" -ForegroundColor Cyan }
function Bien([string]$texto) { Write-Host "  $texto" -ForegroundColor Green }
function Aviso([string]$texto) { Write-Host "  $texto" -ForegroundColor Yellow }

function Assert-JuegoCerrado {
    if (Get-Process | Where-Object { $_.Name -match '^Fortnite(Client|Launcher|Bootstrapper|Game)' }) {
        throw 'Fortnite está abierto. Ciérralo y vuelve a ejecutar el instalador.'
    }
}

function Find-Warp {
    foreach ($nombre in 'Cloudflare WARP', 'Cloudflare One Client') {
        $ruta = Join-Path $env:ProgramFiles "Cloudflare\$nombre\warp-cli.exe"
        if (Test-Path $ruta) { return $ruta }
    }
}

# Ejecuta warp-cli; deja el resultado en $script:codigo.
function Invoke-Warp {
    $ErrorActionPreference = 'Continue'
    $salida = (& $script:cli @args 2>$null) -join "`n"
    $script:codigo = $LASTEXITCODE
    return $salida
}

function Wait-Warp([string]$estado) {
    for ($i = 0; $i -lt 25; $i++) {
        if ((Invoke-Warp status) -match "update: $estado") { return $true }
        Start-Sleep 1
    }
    return $false
}

function Build-Programa {
    Paso 'Creando el programa en tu PC'
    $csc = Join-Path $env:WINDIR 'Microsoft.NET\Framework64\v4.0.30319\csc.exe'
    if (-not (Test-Path $csc)) { throw 'Falta .NET Framework 4.8. Instálalo desde Windows Update.' }
    New-Item -ItemType Directory -Force $Carpeta | Out-Null
    $src = Join-Path $repo 'src'
    $fuentes = 'PingFortnite', 'Rutas', 'RegistroJuego', 'Historial', 'Panel' | ForEach-Object { Join-Path $src "$_.cs" }
    $exe = Join-Path $Carpeta 'PingFortnite.exe'
    & $csc /nologo /utf8output /codepage:65001 /target:winexe /optimize+ /platform:x64 "/win32manifest:$src\app.manifest" "/out:$exe" `
        /r:System.Web.Extensions.dll /r:System.ServiceProcess.dll $fuentes
    if ($LASTEXITCODE -ne 0) { throw 'No se pudo crear el programa.' }
    Bien $exe
}

function Install-Warp {
    Paso 'Revisando Cloudflare WARP'
    $script:cli = Find-Warp
    if (-not $script:cli -or -not $AceptoTerminos) {
        Write-Host '  Este programa usa Cloudflare WARP (gratis). Sus condiciones:'
        Write-Host '  https://www.cloudflare.com/application/terms/'
        Write-Host '  https://www.cloudflare.com/application/privacypolicy/'
        if ((Read-Host '  ¿Las aceptas? (S/N)') -notmatch '^\s*[sS]') { throw 'Instalación cancelada. No se cambió nada.' }
    }
    if (-not $script:cli) {
        if (-not (Get-Command winget -ErrorAction SilentlyContinue)) {
            Start-Process 'https://one.one.one.one/'
            throw 'Instala WARP desde la página que se abrió y vuelve a ejecutar este instalador.'
        }
        Aviso 'Instalando WARP. Windows te pedirá permiso.'
        winget install --exact --id Cloudflare.Warp --source winget --accept-source-agreements --accept-package-agreements
        for ($i = 0; $i -lt 30 -and -not ($script:cli = Find-Warp); $i++) { Start-Sleep 2 }
        if (-not $script:cli) { throw 'WARP no quedó instalado. Instálalo desde https://one.one.one.one/ y vuelve a intentar.' }
    }
    # El servicio tarda unos segundos en responder después de instalarse.
    for ($i = 0; $i -lt 30; $i++) {
        $estado = Invoke-Warp status
        if ($estado -match 'Status update') { break }
        Start-Sleep 2
    }
    if ($estado -notmatch 'Status update') { throw 'WARP está instalado pero no responde. Reinicia la PC y vuelve a ejecutar el instalador.' }
    if ((Invoke-Warp settings) -match '\(network policy\)\s+Mode') {
        throw 'Este WARP lo administra una empresa o escuela (Zero Trust). Sal de esa organización antes de instalar.'
    }
    if ((Invoke-Warp registration show) -notmatch 'Account type') {
        Invoke-Warp --accept-tos registration new | Out-Null
        if ($script:codigo -ne 0) { throw 'No se pudo registrar WARP. Abre Cloudflare, acepta sus condiciones y vuelve a intentar.' }
        Start-Sleep 3
    }
    Invoke-Warp mode warp | Out-Null
    if ($script:codigo -ne 0) { throw 'No se pudo poner WARP en modo completo.' }
    Invoke-Warp tunnel protocol set MASQUE | Out-Null
    Bien 'WARP listo.'
}

# Mediana de 10 pings, y si la dirección sale por el túnel. El límite no baja de 1 s: Windows daría falsos perdidos.
function Measure-Servidor([string]$ip) {
    $valores = @()
    $ping = New-Object Net.NetworkInformation.Ping
    for ($i = 0; $i -lt 10; $i++) {
        try { $r = $ping.Send($ip, 1500); if ($r.Status -eq 'Success') { $valores += $r.RoundtripTime } } catch { }
        if ($i -eq 2 -and $valores.Count -eq 0) { break }
        Start-Sleep -Milliseconds 60
    }
    if ($valores.Count -lt 7) { return $null }
    return [int](@($valores | Sort-Object)[[math]::Floor($valores.Count / 2)])
}

function Test-Tunel([string]$ip) {
    return [bool](Find-NetRoute -RemoteIPAddress $ip -ErrorAction SilentlyContinue | Where-Object { $_.InterfaceAlias -match 'WARP' })
}

# WARP ayuda con unos servidores y estorba con otros, según tu proveedor. Se miden las dos rutas
# y se sacan del túnel los que llegan más rápido sin él.
function Set-Rutas {
    Paso 'Midiendo tu conexión (tarda un par de minutos)'
    $nombres = [ordered]@{ mx = 'México'; ncal = 'California'; or = 'Oregón'; ia = 'Iowa' }
    $datos = @()
    foreach ($c in $nombres.Keys) {
        try { $ip = [Net.Dns]::GetHostAddresses("ping-$c.ds.on.epicgames.com") | Where-Object { $_.AddressFamily -eq 'InterNetwork' } | Select-Object -First 1 }
        catch { $ip = $null }
        if ($ip) { $datos += [pscustomobject]@{ Codigo = $c; Ip = "$ip"; Warp = $null; Directo = $null; Tunel = $false } }
    }
    if ($datos.Count -eq 0) { throw 'No hay conexión con los servidores de Epic.' }

    Assert-JuegoCerrado
    Invoke-Warp connect | Out-Null
    if (-not (Wait-Warp 'Connected')) { throw 'WARP no se pudo conectar. Revisa tu internet y vuelve a ejecutar el instalador.' }
    Start-Sleep 3
    foreach ($d in $datos) { $d.Tunel = Test-Tunel $d.Ip; if ($d.Tunel) { $d.Warp = Measure-Servidor $d.Ip } }

    if ($datos | Where-Object { $_.Tunel }) {
        Assert-JuegoCerrado
        Invoke-Warp disconnect | Out-Null
        try {
            if (-not (Wait-Warp 'Disconnected')) { throw 'WARP no se desconectó.' }
            Start-Sleep 3
            foreach ($d in $datos) { if ($d.Tunel) { $d.Directo = Measure-Servidor $d.Ip } }
        }
        finally { Invoke-Warp connect | Out-Null }
        if (-not (Wait-Warp 'Connected')) { throw 'WARP no volvió a conectar. Ejecuta de nuevo el instalador.' }
    }

    $registro = Join-Path $Carpeta 'rutas-agregadas.txt'
    foreach ($d in $datos) {
        $nombre = $nombres[$d.Codigo]
        if (-not $d.Tunel) { Bien "$nombre ya sale directo."; continue }
        # México va directo salvo que WARP le gane claramente; los demás, solo si directo gana claramente.
        if ($d.Codigo -eq 'mx') { $sacar = ($null -eq $d.Warp) -or ($null -eq $d.Directo) -or ($d.Directo -le $d.Warp + 3) }
        else { $sacar = ($null -ne $d.Directo) -and (($null -eq $d.Warp) -or ($d.Directo + 3 -lt $d.Warp)) }
        $w = if ($null -eq $d.Warp) { 'sin respuesta' } else { "$($d.Warp) ms" }
        $x = if ($null -eq $d.Directo) { 'sin respuesta' } else { "$($d.Directo) ms" }
        if (-not $sacar) { Bien "$nombre`: directo $x, WARP $w. Se queda con WARP."; continue }
        Bien "$nombre`: directo $x, WARP $w. Saldrá directo."
        $fallas = 0
        $ya = Invoke-Warp tunnel ip list
        foreach ($rango in (Get-Content (Join-Path $repo "rutas\$($d.Codigo).txt") | Where-Object { $_ })) {
            if ($ya -match ('(?m)^\s*' + [regex]::Escape($rango) + '(\s|$)')) { continue }
            Assert-JuegoCerrado
            Invoke-Warp tunnel ip add-range $rango | Out-Null
            if ($script:codigo -ne 0) { $fallas++ } else { Add-Content $registro $rango -Encoding ASCII }
        }
        if ($fallas) { Aviso "$fallas rangos no se pudieron agregar." }
    }
    if (-not (Wait-Warp 'Connected')) { Aviso 'WARP todavía se está conectando; el programa lo revisará al abrir.' }
}

function Set-Inicio {
    Paso 'Creando accesos directos'
    $exe = Join-Path $Carpeta 'PingFortnite.exe'
    $shell = New-Object -ComObject WScript.Shell
    foreach ($a in @(@('Startup', '--inicio'), @('Programs', ''))) {
        $acceso = $shell.CreateShortcut((Join-Path ([Environment]::GetFolderPath($a[0])) 'Ping Fortnite.lnk'))
        $acceso.TargetPath = $exe
        $acceso.Arguments = $a[1]
        $acceso.WorkingDirectory = $Carpeta
        $acceso.Save()
    }
    # Versiones anteriores abrían el programa con una tarea.
    Get-ScheduledTask PingFortnite -ErrorAction SilentlyContinue | Unregister-ScheduledTask -Confirm:$false -ErrorAction SilentlyContinue
    Copy-Item (Join-Path $repo 'desinstalar.ps1') $Carpeta -Force
    Bien 'Se abrirá solo cuando enciendas la PC.'
}

# La ventana de Cloudflare sobra: el túnel lo mantiene su servicio. Así queda un solo icono junto al reloj.
function Hide-VentanaWarp {
    Get-Process 'Cloudflare WARP', 'Cloudflare One Client' -ErrorAction SilentlyContinue | Stop-Process -Force -ErrorAction SilentlyContinue
    $run = Get-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Run'
    $marcas = Get-ItemProperty 'HKLM:\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run' -ErrorAction SilentlyContinue
    foreach ($p in $run.PSObject.Properties | Where-Object { "$($_.Value)" -match '\\Cloudflare (WARP|One Client)\.exe' }) {
        # Mismo interruptor que Administrador de tareas > Aplicaciones de arranque. Primer byte impar: ya está apagado.
        $marca = $marcas.($p.Name)
        if ($marca -and ($marca[0] -band 1)) { continue }
        Aviso 'Windows te pedirá permiso para que el icono de Cloudflare no se abra al encender.'
        try {
            $r = Start-Process reg.exe -Verb RunAs -WindowStyle Hidden -Wait -PassThru -ArgumentList ('add "HKLM\Software\Microsoft\Windows\CurrentVersion\Explorer\StartupApproved\Run" /v "{0}" /t REG_BINARY /d 030000000000000000000000 /f' -f $p.Name)
            if ($r.ExitCode -ne 0) { throw 'reg' }
        }
        catch { Aviso 'No se cambió. El icono de Cloudflare volverá a salir al reiniciar; no afecta tu ping.' }
    }
}

try {
    Write-Host ''
    Write-Host '  PING FORTNITE MÉXICO' -ForegroundColor DarkYellow
    if (-not [Environment]::Is64BitOperatingSystem -or [Environment]::OSVersion.Version.Major -lt 10) { throw 'Se necesita Windows 10 u 11 de 64 bits.' }
    if (-not $SoloCompilar) {
        Assert-JuegoCerrado
        Install-Warp
        Get-Process PingFortnite -ErrorAction SilentlyContinue | Stop-Process -Force
        Start-Sleep 1
    }
    Build-Programa
    if (-not $SoloCompilar) { Set-Rutas }
    if (-not $SoloCompilar -and -not $SinInicio) {
        Set-Inicio
        Hide-VentanaWarp
        Start-Process (Join-Path $Carpeta 'PingFortnite.exe')
    }
    Write-Host ''
    Bien 'Listo.'
    if (-not $SoloCompilar -and -not $SinInicio) { Write-Host '  Busca el rayo naranja junto al reloj. Espera un minuto antes de abrir Fortnite.' }
    exit 0
}
catch {
    Write-Host ''
    Write-Host "  $($_.Exception.Message)" -ForegroundColor Red
    exit 1
}
