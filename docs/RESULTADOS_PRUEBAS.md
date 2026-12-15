# Resultados de verificación

Fecha: 15 de diciembre de 2026, America/Bogota.

## Pruebas automatizadas

- 12 pruebas superadas en la suite normal.
- Una prueba real adicional ejecutó `llama.cpp` con Qwen2.5-3B-Instruct Q4_K_M: generó resumen, hitos, puntos clave y un proceso válido con pasos y relaciones respaldadas.
- Whisper large-v3-turbo reconoció correctamente las tres frases de prueba en español con el runtime local.

La suite comprueba marcas de tiempo activadas y desactivadas, TXT sin metadatos, DOCX siempre presente con sus tres secciones, ausencia de HTML cuando no se solicita, HTML con diagrama cuando existe un proceso, aviso sin dibujo cuando no existe, carpeta con exclusivamente los archivos permitidos, finalización en estado Listo, ausencia de campos de aprobación, reinicio de barras, retiro de botones y contenido actualizado de “Acerca de”.

## Interfaz revisada

La verificación visual confirmó:

- Colores y controles clásicos de Windows.
- “Acerca de” completo en una pantalla, sin barras de desplazamiento, sin solapamientos y con iconos sociales visibles.
- Perfil único Whisper large-v3-turbo.
- Casillas “Diagrama de proceso” y “Marcas de tiempo”.
- Únicamente “Abrir carpeta” en Resultados.

## Copia portable aislada

Se copió exclusivamente `sonr.exe` a una carpeta temporal vacía. El archivo final mide aproximadamente 4,15 GB. “Preparando Sonr” completó la preparación en 68 segundos, abrió la ventana principal y extrajo Whisper, Qwen, `llama.cpp`, Python y FFmpeg. La búsqueda en los recursos extraídos confirmó cero archivos de Parakeet o Sherpa-ONNX.
