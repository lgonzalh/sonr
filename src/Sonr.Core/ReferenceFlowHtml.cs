using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sonr.Core;

/// <summary>Usa exactamente el visor SVG de los diagramas de referencia y solo inyecta sus datos.</summary>
public static class ReferenceFlowHtml
{
    private static readonly string[] Colors = ["#4472C4", "#E4C700", "#785E8B", "#2F7D6D", "#C0504D"];

    public static string Build(ProcesoDocumento process, string faviconDataUri)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("FlujoProceso.html")
            ?? throw new InvalidOperationException("No está incorporada la plantilla del diagrama de proceso.");
        using var reader = new StreamReader(stream);
        var template = reader.ReadToEnd();
        if (!process.EsProceso) throw new ArgumentException("El documento no representa un proceso.", nameof(process));

        var lanes = process.Carriles.Select((lane, index) => new
        {
            id = "lane" + (index + 1),
            name = $"{index + 1} · {lane.Nombre}",
            kind = "solid",
            fill = Colors[index % Colors.Length],
            text = index % Colors.Length == 1 ? "#141414" : "#ffffff"
        }).ToList();
        var laneRows = new int[lanes.Count];
        var boxes = new List<object>();
        var phaseById = process.Pasos.Select((step, index) => (step.Id, Phase: index + 1))
            .GroupBy(x => x.Id, StringComparer.Ordinal).ToDictionary(g => g.Key, g => g.First().Phase, StringComparer.Ordinal);
        var lastRow = 132;
        for (var laneIndex = 0; laneIndex < lanes.Count; laneIndex++)
        {
            var steps = process.Pasos.Where(s => s.Carril == laneIndex).OrderBy(s => s.Inicio).ToList();
            var startRow = laneIndex == 0 ? 132 : lastRow;
            for (var i = 0; i < steps.Count; i++)
            {
                var step = steps[i];
                var row = startRow + i * 90;
                lastRow = row;
                var lines = new List<string> { Short(step.Titulo, 32) };
                if (step.Lineas is { Count: > 0 } && !string.IsNullOrWhiteSpace(step.Lineas[0]))
                    lines.Add(Short(step.Lineas[0], 38));
                var phase = phaseById.TryGetValue(step.Id, out var phaseNumber) ? phaseNumber : 1;
                var box = new Dictionary<string, object?>
                {
                    ["id"] = step.Id,
                    ["lane"] = laneIndex,
                    ["row"] = row,
                    ["lines"] = lines,
                    ["ref"] = $"Fase {phase} · {TimeText.Clock(step.Inicio)}–{TimeText.Clock(step.Fin)}",
                    ["detail"] = string.IsNullOrWhiteSpace(step.Detalle) ? step.Titulo : step.Detalle,
                    ["steps"] = step.Pasos?.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() ?? [],
                    ["actor"] = lanes[laneIndex].name
                };
                if (step.Tipo.Equals("decision", StringComparison.OrdinalIgnoreCase)) box["shape"] = "decision";
                if (step.Tipo.Equals("fin", StringComparison.OrdinalIgnoreCase)) box["shape"] = "pill";
                boxes.Add(box);
            }
        }
        var byId = process.Pasos.ToDictionary(p => p.Id, StringComparer.Ordinal);
        var arrows = process.Flechas.Select(f => new
        {
            from = f.Desde,
            to = f.Hasta,
            kind = byId.TryGetValue(f.Desde, out var from) && byId.TryGetValue(f.Hasta, out var to) && from.Carril != to.Carril ? "flow" : "seq"
        }).ToList();
        var config = new
        {
            title = "Flujo de proceso · " + process.Titulo,
            subtitle = "Fuente: transcripción local · Clic en un paso para leer el resumen y las acciones agrupadas",
            pngName = "flujo-proceso.png",
            table = new { x = 36, y = 84, w = Math.Max(1100, lanes.Count * 410), headerH = 25, bottom = lastRow + 125 },
            boxWidth = 224,
            boxHeight = 62,
            lanes,
            boxes,
            arrows
        };
        var json = JsonSerializer.Serialize(config, new JsonSerializerOptions { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping });
        template = Regex.Replace(template, @"<title>.*?</title>", $"<title>{E(config.title)}</title>", RegexOptions.Singleline);
        template = Regex.Replace(template, @"(<title>.*?</title>)", $"$1{Environment.NewLine}<link rel=\"icon\" href=\"{faviconDataUri}\">", RegexOptions.Singleline);
        template = Regex.Replace(template, @"var C = \{.*?\};", "var C = " + json + ";", RegexOptions.Singleline);
        template = Regex.Replace(template, @"<title id=""svgTitle"">.*?</title>", $"<title id=\"svgTitle\">{E(config.title)}</title>", RegexOptions.Singleline);
        template = Regex.Replace(template, @"<desc id=""svgDesc"">.*?</desc>", $"<desc id=\"svgDesc\">{E(config.subtitle)}</desc>", RegexOptions.Singleline);
        return template;
    }

    private static string Short(string text, int max)
    {
        text = string.Join(" ", text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries));
        return text.Length <= max ? text : text[..(max - 1)].TrimEnd() + "…";
    }
    private static string E(string text) => System.Net.WebUtility.HtmlEncode(text);
}
