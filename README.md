# Sonr

Aplicación portable para Windows x64 que transcribe reuniones localmente y redacta un resumen con un modelo de lenguaje también local. La interfaz reproduce la ventana clásica de cuatro módulos.

## Uso

1. Ejecute `aplicacion_exe\sonr.exe`. No requiere instalación ni conexión.
2. Agregue videos o audios. El perfil único es **Máxima fidelidad (modelo de transcripción local)**. Pulse **Iniciar** para transcribir; no necesita un modelo de lenguaje validado y se genera `transcripcion.txt` automáticamente. **Marcas de tiempo** está desactivado por defecto y decide si el TXT y los hitos del DOCX muestran horas.
3. Para el resumen, descargue externamente un modelo de lenguaje `.gguf` con plantilla de instrucciones, pulse **Elegir carpeta…** y espere a que **Validación del modelo escogido** llegue al 100 %. Seleccione un video **Transcrito** o **Listo** y pulse **Generar resumen y diagrama**.
4. **Diagrama de proceso** está desactivado por defecto. Si se marca junto al botón anterior, el flujo B parte de `segmentos.jsonl`, resume la reunión por bloques y genera también el HTML; si no, genera solo el DOCX.
5. Al terminar, pulse **Abrir carpeta**. El acceso **ⓘ Acerca de** está en la barra de estado.

La cola pertenece únicamente a la sesión actual: al cerrar Sonr se eliminan los puntos de control temporales y el siguiente inicio muestra la lista vacía. Los entregables terminados permanecen en sus carpetas. CPU y RAM se obtienen del árbol real de procesos; no hay controles manuales de CPU o suspensión.

## Entregables

Cada carpeta de salida contiene únicamente:

- `transcripcion.txt`: solo texto hablado, con o sin marcas según la casilla.
- `resumen_transcripcion.docx`: “Resumen de la transcripción”, “Hitos” y “Puntos clave”.
- `diagrama_proceso.html`: solo cuando la casilla está activada. Con un procedimiento demostrado contiene fases, pasos, relaciones, detalle, búsqueda, zoom, PNG e impresión. Sin procedimiento muestra un aviso y no inventa un flujo.

No se guardan en esa carpeta archivos de análisis, hashes, revisión, bitácoras ni puntos de control. Esos datos técnicos permanecen dentro de `datos`.

## Portable

`aplicacion_exe` contiene exclusivamente `sonr.exe`. El ejecutable incorpora .NET, FFmpeg, Python, el motor de transcripción local, `llama-server.exe`, pero no incluye modelos de lenguaje. Los GGUF se descargan externamente, nunca desde Sonr, y pueden residir en cualquier carpeta local. Si el ejecutable se copia solo a otra ubicación, la primera ejecución prepara sus componentes y después permite escoger la carpeta de modelos.

La validación del modelo es necesaria para habilitar **Generar resumen y diagrama** y tiene un límite de 60 s. Comprueba el GGUF, lo carga con `llama-server.exe`, genera un resumen y un diagrama de prueba, valida su contenido y construye TXT, DOCX y HTML temporales. La barra muestra el porcentaje exacto por hitos: 5, 10, 30, 5, 30, 10, 5 y 5 por ciento. El certificado queda ligado al archivo, `llama-server.exe` y los esquemas vigentes.

## Modelos GGUF recomendados

Los archivos deben descargarse externamente y no forman parte del portable:

| Prioridad | GGUF | Uso |
|---|---|---|
| Principal | Qwen3.5-2B Instruct Q4_K_M | Equilibrio para equipos de 16 GB; razonamiento desactivado durante las solicitudes |
| Respaldo | Qwen3.5-4B Instruct Q4_K_M | Mayor fidelidad, más memoria y tiempo |
| Alternativa | Gemma 4 E2B Instruct Q4_K_M | Alternativa con buen español |

Granite 4.2 3B, LFM3 1.7B y Phi-4 mini no superaron las pruebas de tareas de Sonr y no se recomiendan para esta aplicación. Los tamaños y requisitos deben comprobarse en el archivo GGUF real descargado.

Las carpetas `runtime`, `modelos`, `herramientas` y `worker` de la raíz son recursos de construcción y desarrollo. `scripts\verificar.ps1` ejecuta las pruebas, crea el contenedor y reconstruye el sobre autocontenido. Los binarios pesados están excluidos de Git.

## Desarrollo

```powershell
dotnet test tests\Sonr.Tests\Sonr.Tests.csproj
$env:SONR_RUN_REAL_MODEL='1'
dotnet test tests\Sonr.Tests\Sonr.Tests.csproj --filter "FullyQualifiedName~Real_local_model"
```

Las pruebas reales de lenguaje son opcionales y requieren indicar un GGUF externo mediante `SONR_REAL_GGUF`. La suite normal usa archivos temporales y no carga modelos grandes.
