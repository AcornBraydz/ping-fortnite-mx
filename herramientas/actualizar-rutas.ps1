# Regenera las listas de la carpeta "rutas" con los rangos que publican Amazon y Google.
$ErrorActionPreference = 'Stop'
[Net.ServicePointManager]::SecurityProtocol = [Net.SecurityProtocolType]::Tls12
$carpeta = Join-Path (Split-Path $PSScriptRoot) 'rutas'
$aws = (Invoke-RestMethod 'https://ip-ranges.amazonaws.com/ip-ranges.json').prefixes | Where-Object { $_.service -eq 'EC2' }
$gcp = (Invoke-RestMethod 'https://www.gstatic.com/ipranges/cloud.json').prefixes | Where-Object { $_.ipv4Prefix }

function Guardar([string]$nombre, $rangos) {
    $rangos = @($rangos | Sort-Object -Unique)
    if ($rangos.Count -eq 0) { throw "No llegaron rangos para $nombre." }
    [IO.File]::WriteAllLines((Join-Path $carpeta "$nombre.txt"), [string[]]$rangos)
    Write-Host "$nombre`: $($rangos.Count) rangos"
}

function Amazon([string]$zona) { $aws | Where-Object { $_.network_border_group -eq $zona } | ForEach-Object { $_.ip_prefix } }
function Google([string]$zona) { $gcp | Where-Object { $_.scope -eq $zona } | ForEach-Object { $_.ipv4Prefix } }

Guardar 'mx' (@(Amazon 'mx-central-1') + @(Amazon 'us-east-1-qro-1') + @(Google 'northamerica-south1'))
Guardar 'ncal' (Amazon 'us-west-1')
Guardar 'or' (Amazon 'us-west-2')
Guardar 'ia' (Google 'us-central1')
