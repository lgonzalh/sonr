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
            "Soy Luis Gonzalez, AI Engineer. Diseño herramientas que combinan inteligencia humana e inteligencia artificial para ampliar las capacidades de los equipos.",
            "Sonr convierte reuniones grabadas en documentación trazable. Todo el contenido permanece en el equipo y cada resultado se presenta de forma clara, ordenada y exportable.",
            "Documentación local de reuniones: transcripción, resumen, hitos y diagrama de proceso, exportables a TXT, DOCX e HTML interactivo.",
            ".NET 10 · C# · Windows Forms · Inferencia IA local · Motores nativos embebidos",
            "© 2021–2026 Luis Gonzalez. Todos los derechos reservados.",
            "https://wa.me/573246864991",
            "mailto:lgonzalh@outlook.com",
            "https://github.com/lgonzalh",
            "https://www.linkedin.com/in/lantonium/");
    }
}
