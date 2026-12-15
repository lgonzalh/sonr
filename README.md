# Sonr

Aplicación portable para Windows x64 que transcribe reuniones localmente y redacta un resumen con un modelo de lenguaje también local. La interfaz reproduce la ventana clásica de cuatro módulos.

## Uso

1. Ejecute `aplicacion_exe\sonr.exe`. No requiere instalación ni conexión.
2. Agregue videos o audios. El perfil único es **Máxima fidelidad (Whisper large-v3-turbo)**.
3. **Marcas de tiempo** está desactivado por defecto y decide si TXT y los hitos del DOCX muestran horas.
4. **Diagrama de proceso** está desactivado por defecto. Actívelo solo cuando la reunión explique un procedimiento.
5. Al terminar, pulse **Abrir carpeta**. El acceso **ⓘ Acerca de** está en la barra de estado.

La cola pertenece únicamente a la sesión actual: al cerrar Sonr se eliminan los puntos de control temporales y el siguiente inicio muestra la lista vacía. Los entregables terminados permanecen en sus carpetas. CPU y RAM se obtienen del árbol real de procesos; no hay controles manuales de CPU o suspensión.

## Entregables

Cada carpeta de salida contiene únicamente:

- `transcripcion.txt`: solo texto hablado, con o sin marcas según la casilla.
- `resumen_transcripcion.docx`: “Resumen de la transcripción”, “Hitos” y “Puntos clave”.
- `diagrama_proceso.html`: solo cuando la casilla está activada. Con un procedimiento demostrado contiene fases, pasos, relaciones, detalle, búsqueda, zoom, PNG e impresión. Sin procedimiento muestra un aviso y no inventa un flujo.

No se guardan en esa carpeta archivos de análisis, hashes, revisión, bitácoras ni puntos de control. Esos datos técnicos permanecen dentro de `datos`.

## Portable

`aplicacion_exe` contiene exclusivamente `sonr.exe`. El ejecutable incorpora .NET, FFmpeg, Python, Whisper large-v3-turbo, `llama.cpp` y Qwen2.5-3B-Instruct Q4_K_M. Si se copia solo a otra carpeta, la primera ejecución muestra “Preparando Sonr” y extrae los componentes locales; las siguientes abren directamente la ventana.

Las carpetas `runtime`, `modelos`, `herramientas` y `worker` de la raíz son recursos de construcción y desarrollo. `scripts\verificar.ps1` ejecuta las pruebas, crea el contenedor y reconstruye el sobre autocontenido. Los binarios pesados están excluidos de Git.

## Desarrollo

```powershell
dotnet test tests\Sonr.Tests\Sonr.Tests.csproj
$env:SONR_RUN_REAL_MODEL='1'
dotnet test tests\Sonr.Tests\Sonr.Tests.csproj --filter "FullyQualifiedName~Real_local_model"
```

La segunda prueba ejecuta realmente Whisper/Qwen solo cuando se habilita la variable indicada. El análisis nunca se presenta como texto generado si el modelo falla o devuelve datos inválidos.
