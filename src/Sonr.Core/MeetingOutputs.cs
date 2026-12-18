using System.IO.Compression;
using System.Text;
using System.Text.Json;
using System.Xml.Linq;

namespace Sonr.Core;

public sealed record Entregables(string Directory, string? Txt, string Docx, string? Html, string? ProcedimientoJson);

public static class MeetingOutputs
{
    public static async Task<string> GenerateTxtAsync(
        JobRecord job, TranscriptDocument transcript, string outputRoot, CancellationToken token)
    {
        var root = string.IsNullOrWhiteSpace(outputRoot) ? throw new InvalidOperationException("Falta la carpeta de salida.") : outputRoot;
        Directory.CreateDirectory(root);
        var name = SafeName(Path.GetFileNameWithoutExtension(job.DisplayName));
        var final = Path.Combine(root, $"{name}-{job.Id.ToString("N")[..8]}-{DateTimeOffset.Now:yyyyMMdd-HHmmss}");
        var staging = Path.Combine(root, $".{Path.GetFileName(final)}.generando");
        if (Directory.Exists(staging)) Directory.Delete(staging, true);
        Directory.CreateDirectory(staging);
        try
        {
            var txt = Path.Combine(staging, "transcripcion.txt");
            await File.WriteAllTextAsync(txt, RenderTxt(transcript, job.Options), new UTF8Encoding(true), token);
            Directory.Move(staging, final);
            return Path.Combine(final, "transcripcion.txt");
        }
        catch
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            throw;
        }
    }

    public static async Task<Entregables> GenerateAsync(
        JobRecord job, TranscriptDocument transcript, ResumenTranscripcion resumen,
        ProcedimientoDocumento procedimiento, string outputRoot, String faviconDataUri, CancellationToken token, bool useExistingFolder = false)
    {
        var root = string.IsNullOrWhiteSpace(outputRoot) ? throw new InvalidOperationException("Falta la carpeta de salida.") : outputRoot;
        Directory.CreateDirectory(root);
        var useDirect = useExistingFolder;
        var final = useDirect ? root : Path.Combine(root, $"{SafeName(Path.GetFileNameWithoutExtension(job.DisplayName))}-{job.Id.ToString("N")[..8]}-{DateTimeOffset.Now:yyyyMMdd-HHmmss}");
        var staging = useDirect ? null : Path.Combine(root, $".{Path.GetFileName(final)}.generando");
        if (!useDirect)
        {
            if (Directory.Exists(staging)) Directory.Delete(staging, true);
            Directory.CreateDirectory(staging!);
        }
        var writeDir = useDirect ? final : staging!;
        try
        {
            var docx = Path.Combine(writeDir, "resumen_transcripcion.docx");
            await File.WriteAllBytesAsync(docx, BuildDocx(job, resumen, procedimiento), token);

            await SaveProcedimientoJsonAsync(writeDir, procedimiento, token);

            string? html = null;
            if (job.Options.GenerarDiagrama && procedimiento is not null)
            {
                html = Path.Combine(writeDir, "diagrama_proceso.html");
                await File.WriteAllTextAsync(html, BuildHtml(procedimiento, faviconDataUri), new UTF8Encoding(false), token);
            }
            if (!useDirect)
            {
                if (Directory.Exists(final)) Directory.Delete(final, true);
                Directory.Move(staging!, final);
            }
            var finalDir = useDirect ? root : final;
            return new(finalDir, null, Path.Combine(finalDir, "resumen_transcripcion.docx"),
                job.Options.GenerarDiagrama && procedimiento is not null ? Path.Combine(finalDir, "diagrama_proceso.html") : null,
                Path.Combine(finalDir, "procedimiento.json"));
        }
        catch
        {
            if (!useDirect && Directory.Exists(staging)) Directory.Delete(staging!, true);
            throw;
        }
    }

    private static async Task SaveProcedimientoJsonAsync(string writeDir, ProcedimientoDocumento procedimiento, CancellationToken token)
    {
        var path = Path.Combine(writeDir, "procedimiento.json");
        await File.WriteAllTextAsync(path, JsonSerializer.Serialize(procedimiento, new JsonSerializerOptions { WriteIndented = true }), token);
    }

    public static string RenderTxt(TranscriptDocument transcript, JobOptions options)
    {
        if (options.MarcasTiempo)
            return string.Join(Environment.NewLine, transcript.Segments.OrderBy(s => s.StartSeconds)
                .Select(s => $"[{TimeText.Clock(s.StartSeconds)}] {Clean(s.Text)}")) + Environment.NewLine;
        var paragraphs = new List<string>();
        var current = new StringBuilder();
        TranscriptSegment? previous = null;
        foreach (var segment in transcript.Segments.OrderBy(s => s.StartSeconds))
        {
            if (previous is not null && (segment.StartSeconds - previous.EndSeconds > 2.0 || current.Length > 750))
            {
                paragraphs.Add(current.ToString().Trim()); current.Clear();
            }
            current.Append(Clean(segment.Text)).Append(' ');
            previous = segment;
        }
        if (current.Length > 0) paragraphs.Add(current.ToString().Trim());
        return string.Join(Environment.NewLine + Environment.NewLine, paragraphs) + Environment.NewLine;
    }

    private static byte[] BuildDocx(JobRecord job, ResumenTranscripcion resumen, ProcedimientoDocumento procedimiento)
    {
        using var memory = new MemoryStream();
        using (var archive = new ZipArchive(memory, ZipArchiveMode.Create, true))
        {
            Add(archive, "[Content_Types].xml", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?><Types xmlns="http://schemas.openxmlformats.org/package/2006/content-types"><Default Extension="rels" ContentType="application/vnd.openxmlformats-package.relationships+xml"/><Default Extension="xml" ContentType="application/xml"/><Override PartName="/word/document.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.document.main+xml"/><Override PartName="/word/styles.xml" ContentType="application/vnd.openxmlformats-officedocument.wordprocessingml.styles+xml"/></Types>
                """);
            Add(archive, "_rels/.rels", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rId1" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/officeDocument" Target="word/document.xml"/></Relationships>
                """);
            Add(archive, "word/_rels/document.xml.rels", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?><Relationships xmlns="http://schemas.openxmlformats.org/package/2006/relationships"><Relationship Id="rIdStyles" Type="http://schemas.openxmlformats.org/officeDocument/2006/relationships/styles" Target="styles.xml"/></Relationships>
                """);
            Add(archive, "word/styles.xml", """
                <?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:styles xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:style w:type="paragraph" w:default="1" w:styleId="Normal"><w:name w:val="Normal"/><w:rPr><w:rFonts w:ascii="Segoe UI" w:hAnsi="Segoe UI"/><w:sz w:val="22"/></w:rPr></w:style><w:style w:type="paragraph" w:styleId="Heading1"><w:name w:val="heading 1"/><w:basedOn w:val="Normal"/><w:pPr><w:keepNext/><w:spacing w:before="260" w:after="100"/></w:pPr><w:rPr><w:b/><w:color w:val="173B67"/><w:sz w:val="32"/></w:rPr></w:style></w:styles>
                """);
            var body = new StringBuilder();
            Paragraph(body, Path.GetFileNameWithoutExtension(job.DisplayName), true);
            Paragraph(body, "Resumen de la transcripción", true);
            Paragraph(body, resumen.Resumen);
            Paragraph(body, "Hitos", true);
            if (procedimiento.Nodos.Count == 0) Paragraph(body, "No se identificaron hitos con respaldo suficiente.");
            foreach (var nodo in procedimiento.Nodos)
            {
                var texto = job.Options.MarcasTiempo && nodo.Inicio > 0 && nodo.Fin > nodo.Inicio
                    ? $"{TimeText.Clock(nodo.Inicio)}–{TimeText.Clock(nodo.Fin)} · {nodo.Titulo}"
                    : nodo.Titulo;
                Paragraph(body, texto);
            }
            Paragraph(body, "Puntos clave", true);
            if (procedimiento.Nodos.Count == 0 && procedimiento.Decisiones.Count == 0 && procedimiento.Pendientes.Count == 0)
                Paragraph(body, "No se identificaron puntos clave adicionales.");
            foreach (var nodo in procedimiento.Nodos)
                Paragraph(body, "• " + nodo.Titulo + ": " + nodo.Resumen);
            foreach (var decision in procedimiento.Decisiones)
                Paragraph(body, "• Decisión: " + decision);
            foreach (var pendiente in procedimiento.Pendientes)
                Paragraph(body, "• Pendiente: " + pendiente);
            Add(archive, "word/document.xml", $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>{body}<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1134" w:right="1134" w:bottom="1134" w:left="1134"/></w:sectPr></w:body></w:document>""");
        }
        return memory.ToArray();
    }

    private static string BuildHtml(ProcedimientoDocumento procedimiento, string favicon)
    {
        if (procedimiento.Nodos.Count == 0)
        {
            var title = E("Diagrama de proceso");
            return $"<!doctype html><html lang=\"es\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Diagrama de proceso · {title}</title><link rel=\"icon\" href=\"{favicon}\"><style>body{{font-family:Segoe UI,sans-serif;background:#f3f6fa;color:#172536;margin:0}}header{{background:#173b67;color:white;padding:28px 7%}}main{{max-width:780px;margin:38px auto;background:white;border:1px solid #cad5e1;border-radius:10px;padding:32px}}h1{{margin-top:0}}</style></head><body><header><h1>{title}</h1><p>Diagrama de proceso</p></header><main><h2>No se identificó un procedimiento</h2><p>La transcripción resume una reunión general; no se dibujaron pasos ni relaciones sin respaldo.</p></main></body></html>";
        }
        return ReferenceFlowHtml.Build(procedimiento, favicon);
    }

    private static void Paragraph(StringBuilder body, string text, bool heading = false)
    {
        var style = heading ? "<w:pPr><w:pStyle w:val=\"Heading1\"/></w:pPr>" : "";
        body.Append("<w:p>").Append(style).Append("<w:r><w:t xml:space=\"preserve\">").Append(E(text)).Append("</w:t></w:r></w:p>");
    }
    private static string Clean(string value) => value.Replace("\r", " ").Replace("\n", " ").Trim();
    private static string E(string value) => value.Replace("&", "&amp;").Replace("<", "&lt;").Replace(">", "&gt;").Replace("\"", "&quot;");
    private static string SafeName(string value)
    {
        var invalid = Path.GetInvalidFileNameChars();
        var clean = new string(value.Select(c => invalid.Contains(c) ? '_' : c).ToArray()).Trim().TrimEnd('.');
        return string.IsNullOrWhiteSpace(clean) ? "reunion" : clean[..Math.Min(clean.Length, 80)];
    }
    private static void Add(ZipArchive archive, string name, string text)
    {
        var entry = archive.CreateEntry(name, CompressionLevel.Optimal);
        using var writer = new StreamWriter(entry.Open(), new UTF8Encoding(false));
        writer.Write(text.Trim());
    }
}
