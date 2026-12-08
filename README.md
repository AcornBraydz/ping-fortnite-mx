# Ping Fortnite México

Programa gratuito para Windows que busca la ruta con **menor ping** hacia los servidores de Fortnite. Compara tu conexión directa contra [Cloudflare WARP](https://one.one.one.one/) y deja la mejor, sin tocar tu internet mientras juegas.

![Ventana de Ping Fortnite con datos de ejemplo](docs/panel.png)

## ¿Cuánto baja el ping?

Depende de tu proveedor y de dónde vives. Esto se midió con Telmex fibra en el Estado de México, en diciembre de 2026:

| Servidor | Sin WARP | Con WARP | Lo que elige el programa |
|---|---|---|---|
| México | 8 ms | 8 ms | **8 ms**, directo |
| Texas | 77 ms | 36 ms | **36 ms**, por WARP |
| Oregón | 66 ms | 85-100 ms | **66 ms**, directo |
| Virginia | 106 ms | 64-72 ms | **64-72 ms**, por WARP |

En otra conexión la mejora puede ser mayor, menor o ninguna. Si WARP no te ayuda, el programa lo deja apagado.

## Instalación

Necesitas **Windows 10 u 11 de 64 bits**. Tarda unos 5 minutos.

1. **Cierra Fortnite.**
2. [**Descarga el programa (ZIP)**](https://github.com/AcornBraydz/ping-fortnite-mx/archive/refs/heads/main.zip).
3. Clic derecho en el ZIP → **Extraer todo**. No lo ejecutes desde adentro del ZIP.
4. Entra a la carpeta y abre **`Instalar.bat`**.
   - Si Windows dice que *protegió tu PC*, pulsa **Más información → Ejecutar de todas formas**. Aparece porque es un archivo descargado de internet.
5. Lee las condiciones de Cloudflare y escribe **S** si las aceptas. Si no tienes WARP, se instala solo y Windows te pedirá permiso.
6. Espera a que diga **Listo**. Verás un **rayo naranja** junto al reloj. El icono de la nube de Cloudflare se oculta porque no hace falta: WARP sigue funcionando.

Ya puedes borrar el ZIP y la carpeta. El programa se abre solo al encender la PC.

### En Fortnite

En **Configuración → Juego → Región de emparejamiento** elige Norteamérica.

## Cómo se usa

1. Abre **Ping Fortnite** y pulsa **Jugar Fortnite**: mide, elige la ruta y abre el juego.
2. Si prefieres abrir Fortnite desde Epic, espera un minuto después de encender la PC.
3. Al jugar no cambia nada. Las mediciones nuevas se hacen al cerrar Fortnite.

| Botón | Para qué sirve |
|---|---|
| Interruptor | Activa o desactiva el programa |
| Región | El servidor que quieres priorizar; viene en México |
| Barras | Ping a los 16 servidores de Epic, directo y con WARP |
| Reloj | A qué horas se congestiona tu internet |
| Engrane | Volver a medir, fijar una ruta, sonidos y salir |

Cuando Epic te asigna un servidor que no es México, **suena un aviso** para que puedas salir antes del autobús.

## Preguntas frecuentes

**¿Garantiza que siempre me toque México?**
No. Fortnite pide el servidor más cercano, pero Epic decide. Con pocos jugadores de tu nivel puede mandarte a Texas.

**¿Me pueden banear?**
No modifica el juego ni lee su memoria; solo cambia la ruta de internet y lee el registro que Fortnite guarda en tu PC. Aun así, WARP funciona como una VPN: revisa las reglas de cada torneo antes de competir con él activo.

**¿Puedo usarlo junto con ExitLag u otra VPN?**
No a la vez. Apaga el interruptor antes de abrir el otro programa.

**¿Envía mis datos?**
El programa no envía tus datos a nadie. El historial se queda en `%LOCALAPPDATA%\PingFortnite`. Lo que pasa por WARP se rige por la [privacidad de Cloudflare](https://www.cloudflare.com/application/privacypolicy/).

**¿Funciona con Wi-Fi?**
Sí, pero con cable el ping es más estable.

**Dice que WARP lo administra una empresa o escuela.**
Tu WARP está en una organización Zero Trust. El programa solo funciona con el WARP normal.

**Algo falló o cambié de proveedor.**
Vuelve a ejecutar `Instalar.bat`. Si cambiaste de proveedor, ejecuta antes `Desinstalar.bat` para que mida todo desde cero.

## Desinstalar

Abre **`Desinstalar.bat`**. Quita el programa y devuelve las rutas de WARP a como estaban. WARP se quita aparte, en *Configuración → Aplicaciones*.

## Para desarrolladores

Está hecho en C# sin dependencias: el instalador lo compila en tu PC con el compilador que ya trae Windows, así que no descargas ningún `.exe` de este repositorio.

| Archivo | Contenido |
|---|---|
| `src/` | Código del programa y sus pruebas |
| `rutas/` | Rangos IP por región, publicados por Amazon y Google |
| `herramientas/actualizar-rutas.ps1` | Regenera esos rangos |

Los problemas y las mejoras van en [Issues](https://github.com/AcornBraydz/ping-fortnite-mx/issues).

## Aviso

Proyecto independiente, sin relación con Epic Games ni con Cloudflare. Fortnite es marca de Epic Games; WARP, de Cloudflare. Se ofrece sin garantía, bajo la [licencia MIT](LICENSE).
