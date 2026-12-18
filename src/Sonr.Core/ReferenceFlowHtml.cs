using System.Reflection;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Sonr.Core;

/// <summary>Usa exactamente el visor SVG de los diagramas de referencia y solo inyecta sus datos.</summary>
public static class ReferenceFlowHtml
{
    private static readonly string[] Colors = ["#4472C4", "#E4C700", "#785E8B", "#2F7D6D", "#C0504D"];

    public static string Build(ProcedimientoDocumento procedimiento, string faviconDataUri)
    {
        using var stream = Assembly.GetExecutingAssembly().GetManifestResourceStream("FlujoProceso.html")
            ?? throw new InvalidOperationException("No está incorporada la plantilla del diagrama de proceso.");
        using var reader = new StreamReader(stream);
        var template = reader.ReadToEnd();

        var carriles = procedimiento.Nodos
            .Select(n => n.Carril)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .Where(c => c.Length > 0)
            .ToList();
        var lanes = carriles.Select((name, index) => new
        {
            id = "lane" + (index + 1),
            name = $"{index + 1} · {name}",
            kind = "solid",
            fill = Colors[index % Colors.Length],
            text = index % Colors.Length == 1 ? "#141414" : "#ffffff"
        }).ToList();
        var laneIndexByName = carriles
            .Select((name, index) => new { name, index })
            .ToDictionary(x => x.name, x => x.index, StringComparer.OrdinalIgnoreCase);

        var boxes = new List<object>();
        var phase = 1;
        var ordered = procedimiento.Nodos.OrderBy(n => n.Inicio).ThenBy(n => n.Id).ToList();
        var lastRow = 132;
        foreach (var nodo in ordered)
        {
            var laneIndex = laneIndexByName.TryGetValue(nodo.Carril, out var idx) ? idx : 0;
            var row = lastRow;
            lastRow = row + 90;
            var lines = new List<string> { Short(nodo.Titulo, 32) };
            if (!string.IsNullOrWhiteSpace(nodo.Resumen))
                lines.Add(Short(nodo.Resumen, 38));
            var box = new Dictionary<string, object?>
            {
                ["id"] = nodo.Id,
                ["lane"] = laneIndex,
                ["row"] = row,
                ["lines"] = lines,
                ["ref"] = $"Fase {phase} · {TimeText.Clock(nodo.Inicio)}–{TimeText.Clock(nodo.Fin)}",
                ["detail"] = string.IsNullOrWhiteSpace(nodo.Resumen) ? nodo.Titulo : nodo.Resumen,
                ["steps"] = nodo.Pasos?.Where(p => !string.IsNullOrWhiteSpace(p)).ToList() ?? [],
                ["actor"] = carriles.Count > laneIndex ? lanes[laneIndex].name : ""
            };
            if (procedimiento.Decisiones.Contains(nodo.Titulo, StringComparer.OrdinalIgnoreCase))
                box["shape"] = "decision";
            boxes.Add(box);
            phase++;
        }

        var arrows = new List<object>();
        for (var i = 1; i < ordered.Count; i++)
        {
            var from = ordered[i - 1];
            var to = ordered[i];
            arrows.Add(new
            {
                from = from.Id,
                to = to.Id,
                kind = from.Carril.Equals(to.Carril, StringComparison.OrdinalIgnoreCase) ? "seq" : "flow"
            });
        }

        var config = new
        {
            title = "Flujo de proceso · " + (string.IsNullOrWhiteSpace(procedimiento.Nodos.FirstOrDefault()?.Titulo) ? "Procedimiento" : procedimiento.Nodos.First().Titulo),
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
