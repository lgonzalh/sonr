# Resultados de verificación

Fecha: 15 de diciembre de 2026, America/Bogota.

## Pruebas automatizadas

- 19 pruebas superadas en la suite normal.
- La regresión real de Dayana ejecutó `llama.cpp` con Qwen2.5-3B-Instruct Q4_K_M sobre los 321 segmentos de la transcripción: generó un resumen sustantivo, hitos respaldados, puntos clave sin duplicados y un proceso con tres áreas, pasos distintos y relaciones entre áreas.
- El motor de transcripción local reconoció correctamente las tres frases de prueba en español con el runtime local.

La suite comprueba marcas de tiempo activadas y desactivadas, TXT sin metadatos, DOCX siempre presente con sus tres secciones, ausencia de HTML cuando no se solicita, HTML con diagrama cuando existe un proceso, aviso sin dibujo cuando no existe, carpeta con exclusivamente los archivos permitidos, finalización en estado Listo, ausencia de campos de aprobación, reinicio de barras, retiro de botones y contenido actualizado de “Acerca de”.

## Interfaz revisada

La verificación visual confirmó:

- Colores y controles clásicos de Windows.
- “Acerca de” completo en una pantalla, sin barras de desplazamiento, sin solapamientos y con iconos sociales visibles.
- Perfil único modelo de transcripción local.
- Casillas “Diagrama de proceso” y “Marcas de tiempo”.
- Marcas de tiempo desactivadas por defecto y ausentes del resumen mientras la casilla esté desactivada.
- Barra de subtareas en posición uno, animación indeterminada para Qwen, CPU/RAM reales y cola eliminada al reiniciar.
- Selector de GGUF externo y validación obligatoria con pesos 5+10+30+5+30+10+5+5; el inicio queda bloqueado hasta obtener el certificado.
- Únicamente “Abrir carpeta” en Resultados.
- El diagrama reutiliza la plantilla SVG de los ejemplos: áreas en columnas, cajas conectadas horizontalmente, zoom, expansión, detalle, PNG e impresión.

## Copia portable aislada

El portable ya no contiene archivos GGUF de lenguaje. Conserva el motor de transcripción local, `llama.cpp`, Python y FFmpeg; Qwen fue retirado completamente del paquete. Las comprobaciones reales de idioma requieren que el usuario aporte un GGUF externo.
