using System.Reflection;

namespace Sonr.App;

public sealed record AboutInfo(
    string Title,
    string Version,
    string Author,
    string Description,
    string Focus,
    string WhatIDo,
    string TechStack,
    string Copyright,
    string WhatsApp,
    string Email,
    string GitHub,
    string LinkedIn)
{
    public static AboutInfo Create()
    {
        var version = Assembly.GetExecutingAssembly().GetName().Version ?? new Version(0, 1, 0);
        return new(
            "Acerca de Sonr",
            $"v{version.Major}.{version.Minor}.{Math.Max(0, version.Build)} · Build {BuildInfo.GreekName}",
            "Luis Gonzalez",
            "Soy Luis Gonzalez, ingeniero de software especializado en diseñar herramientas locales que combinan automatización, privacidad y claridad para ampliar las capacidades de los equipos.",
            "Sonr convierte reuniones grabadas en documentación trazable. Todo el contenido permanece en el equipo y cada resultado se presenta de forma clara, ordenada y exportable.",
            "Documentación local de reuniones: transcripción, resumen, hitos y diagramas de proceso exportables a imagen y generados en HTML para presentación interactiva.",
            ".NET 10 · C# · Windows Forms · FFmpeg · Whisper large-v3-turbo · llama.cpp · motores nativos embebidos · HTML local",
            "© 2021–2026 Luis Gonzalez. Todos los derechos reservados.",
            "https://wa.me/573246864991",
            "mailto:lgonzalh@outlook.com",
            "https://github.com/lgonzalh",
            "https://www.linkedin.com/in/lantonium/");
    }
}
