using System.IO.Compression;
using System.Text;
using System.Text.Json;

namespace Sonr.Core;

public sealed record Entregables(string Directory, string? Txt, string Docx, string? Html);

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
        ProcesoDocumento? proceso, string outputRoot, String faviconDataUri, CancellationToken token, bool useExistingFolder = false)
    {
        var root = string.IsNullOrWhiteSpace(outputRoot) ? throw new InvalidOperationException("Falta la carpeta de salida.") : outputRoot;
        Directory.CreateDirectory(root);
        // If useExistingFolder is true (called from processor flow), write directly to the provided folder.
        // Otherwise, create a timestamped subdirectory to avoid collisions.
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
            await File.WriteAllBytesAsync(docx, BuildDocx(job, resumen), token);
            string? html = null;
            if (job.Options.GenerarDiagrama && proceso is not null)
            {
                html = Path.Combine(writeDir, "diagrama_proceso.html");
                await File.WriteAllTextAsync(html, BuildHtml(proceso, faviconDataUri), new UTF8Encoding(false), token);
            }
            if (!useDirect)
            {
                if (Directory.Exists(final)) Directory.Delete(final, true);
                Directory.Move(staging!, final);
            }
            var finalDir = useDirect ? root : final;
            return new(finalDir, null, Path.Combine(finalDir, "resumen_transcripcion.docx"), 
                job.Options.GenerarDiagrama && proceso is not null ? Path.Combine(finalDir, "diagrama_proceso.html") : null);
        }
        catch
        {
            if (!useDirect && Directory.Exists(staging)) Directory.Delete(staging!, true);
            throw;
        }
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

    private static byte[] BuildDocx(JobRecord job, ResumenTranscripcion resumen)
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
            if (resumen.Hitos.Count == 0) Paragraph(body, "No se identificaron hitos con respaldo suficiente.");
            foreach (var item in resumen.Hitos) Paragraph(body, job.Options.MarcasTiempo && item.Segundo is { } s ? $"{TimeText.Clock(s)} · {item.Texto}" : item.Texto);
            Paragraph(body, "Puntos clave", true);
            if (resumen.PuntosClave.Count == 0) Paragraph(body, "No se identificaron puntos clave adicionales.");
            foreach (var item in resumen.PuntosClave) Paragraph(body, "• " + item);
            Add(archive, "word/document.xml", $"""<?xml version="1.0" encoding="UTF-8" standalone="yes"?><w:document xmlns:w="http://schemas.openxmlformats.org/wordprocessingml/2006/main"><w:body>{body}<w:sectPr><w:pgSz w:w="11906" w:h="16838"/><w:pgMar w:top="1134" w:right="1134" w:bottom="1134" w:left="1134"/></w:sectPr></w:body></w:document>""");
        }
        return memory.ToArray();
    }

    private static string BuildHtml(ProcesoDocumento process, string favicon)
    {
        var data = JsonSerializer.Serialize(process, new JsonSerializerOptions { PropertyNamingPolicy = JsonNamingPolicy.CamelCase });
        var title = E(process.Titulo);
        if (!process.EsProceso)
            return $"<!doctype html><html lang=\"es\"><head><meta charset=\"utf-8\"><meta name=\"viewport\" content=\"width=device-width,initial-scale=1\"><title>Diagrama de proceso · {title}</title><link rel=\"icon\" href=\"{favicon}\"><style>body{{font-family:Segoe UI,sans-serif;background:#f3f6fa;color:#172536;margin:0}}header{{background:#173b67;color:white;padding:28px 7%}}main{{max-width:780px;margin:38px auto;background:white;border:1px solid #cad5e1;border-radius:10px;padding:32px}}h1{{margin-top:0}}</style></head><body><header><h1>{title}</h1><p>Diagrama de proceso</p></header><main><h2>No se identificó un procedimiento</h2><p>{E(process.Motivo)}</p><p>La transcripción resume una reunión general; no se dibujaron pasos ni relaciones sin respaldo.</p></main></body></html>";
        return ReferenceFlowHtml.Build(process, favicon);
#pragma warning disable CS0162
        var template = """
            <!doctype html><html lang="es"><head><meta charset="utf-8"><meta name="viewport" content="width=device-width,initial-scale=1">
            <title>Diagrama de proceso · __TITLE__</title><link rel="icon" href="__FAVICON__">
            <style>
            :root{font-family:"Segoe UI",sans-serif;color:#172536;background:#f3f6fa}*{box-sizing:border-box}body{margin:0}
            header{background:#173b67;color:white;padding:20px 30px}h1{margin:0 0 6px;font-size:26px}header p{margin:0;opacity:.86}
            .tools{display:flex;gap:7px;padding:12px 22px;justify-content:center;flex-wrap:wrap}.tools input{width:min(390px,45vw)}
            button,input{font:inherit;padding:7px 11px;background:white;border:1px solid #aeb9c6;border-radius:5px}
            #viewport{overflow:auto;border:1px solid #c9d3de;background:#fff;margin:0 22px 22px;border-radius:5px}
            svg{display:block;margin:auto;transform-origin:top left}.node{cursor:pointer}.node:focus{outline:none}.node:hover rect,.node:hover polygon{filter:brightness(.96)}
            dialog{max-width:760px;border:0;border-radius:9px;box-shadow:0 12px 48px #0005;padding:24px}dialog::backdrop{background:#0007}.tag{font-size:12px;color:#52677d}
            @media print{header,.tools{display:none}#viewport{border:0;overflow:visible;margin:0}body{background:white}}
            </style></head><body><header><h1>__TITLE__</h1><p>Diagrama de proceso · Fuente: transcripción local</p></header>
            <div class="tools"><input id="search" aria-label="Buscar en los pasos" placeholder="Buscar en los pasos"><button id="out">−</button><button id="inn">+</button><button id="fit">Ajustar</button><button id="expand">Expandir carriles</button><button id="png">PNG</button><button id="print">Imprimir</button></div>
            <main id="viewport"></main><dialog id="detail"><span class="tag" id="dtime"></span><h2 id="dtitle"></h2><p id="dtext"></p><button onclick="detail.close()">Cerrar</button></dialog>
            <script>
            const process=__DATA__,NS='http://www.w3.org/2000/svg',viewport=document.getElementById('viewport'),detail=document.getElementById('detail');let zoom=1,expanded=false;
            const svg=(n,a,p)=>{const e=document.createElementNS(NS,n);Object.entries(a||{}).forEach(([k,v])=>e.setAttribute(k,v));if(p)p.appendChild(e);return e};
            const label=(p,x,y,t,o={})=>{const e=svg('text',{x,y,'font-family':'Segoe UI, sans-serif','font-size':o.size||16,'font-weight':o.bold?700:400,fill:o.fill||'#172536','text-anchor':o.anchor||'start'},p);e.textContent=t;return e};
            function clock(s){return new Date(s*1000).toISOString().slice(11,19)}
            function draw(){viewport.innerHTML='';const laneW=310,gap=34,left=28,top=24,byLane=process.carriles.map((_,i)=>process.pasos.filter(p=>p.Carril===i));const heights=byLane.map(a=>120+a.reduce((s,p)=>s+(expanded?120:82),0));const H=Math.max(...heights);const W=left*2+process.carriles.length*laneW+(process.carriles.length-1)*gap+20;const root=svg('svg',{width:W,height:H+70,viewBox:`0 0 ${W} ${H+70}`,role:'img','aria-label':process.titulo},viewport);const pos={};
              process.carriles.forEach((lane,i)=>{const x=left+i*(laneW+gap);svg('rect',{x,y:top,width:laneW,height:H+36,rx:8,fill:'#f7f9fc',stroke:'#d6dee8'},root);svg('rect',{x,y:top,width:laneW,height:40,rx:7,fill:lane.color||'#4472C4'},root);label(root,x+laneW/2,top+27,lane.nombre,{bold:true,fill:'#fff',anchor:'middle',size:17});let y=top+68;byLane[i].forEach(p=>{pos[p.id]={x:x+laneW/2,y:y+31};const g=svg('g',{class:'node',tabindex:0,role:'button','aria-label':p.titulo},root);if(p.tipo==='decision'){svg('polygon',{points:`${x+22},${y+31} ${x+laneW/2},${y} ${x+laneW-22},${y+31} ${x+laneW/2},${y+62}`,fill:'#fff7d6',stroke:'#c99d16','stroke-width':2},g)}else{svg('rect',{x:x+22,y,width:laneW-44,height:62,rx:8,fill:'#fff',stroke:'#8ba4bb','stroke-width':2},g)}label(g,x+laneW/2,y+27,p.titulo.length>37?p.titulo.slice(0,35)+'…':p.titulo,{bold:true,anchor:'middle',size:15});label(g,x+laneW/2,y+48,clock(p.inicio)+'–'+clock(p.fin),{anchor:'middle',size:12,fill:'#5b6f84'});const open=()=>{dtime.textContent='Evidencia '+clock(p.inicio)+'–'+clock(p.fin);dtitle.textContent=p.titulo;dtext.textContent=p.detalle;detail.showModal()};g.onclick=open;g.onkeydown=e=>{if(e.key==='Enter')open()};y+=expanded?120:82})});
              const defs=svg('defs',{},root),mark=svg('marker',{id:'arrow',viewBox:'0 0 10 10',refX:8,refY:5,markerWidth:7,markerHeight:7,orient:'auto-start-reverse'},defs);svg('path',{d:'M 0 0 L 10 5 L 0 10 z',fill:'#4e657c'},mark);process.flechas.forEach(f=>{const a=pos[f.desde],b=pos[f.hasta];if(!a||!b)return;const d=f.tipo==='flujo'?`M ${a.x} ${a.y+35} C ${a.x} ${a.y+90}, ${b.x} ${b.y-90}, ${b.x} ${b.y-35}`:`M ${a.x} ${a.y+35} L ${b.x} ${b.y-35}`;svg('path',{d,fill:'none',stroke:'#4e657c','stroke-width':2,'marker-end':'url(#arrow)'},root)})}
              draw();inn.onclick=()=>{zoom=Math.min(2,zoom+.15);viewport.querySelector('svg').style.zoom=zoom};out.onclick=()=>{zoom=Math.max(.45,zoom-.15);viewport.querySelector('svg').style.zoom=zoom};fit.onclick=()=>{zoom=1;viewport.querySelector('svg').style.zoom=1};expand.onclick=()=>{expanded=!expanded;draw();viewport.querySelector('svg').style.zoom=zoom};search.oninput=()=>{const q=search.value.toLowerCase();viewport.querySelectorAll('.node').forEach(n=>n.style.opacity=!q||n.getAttribute('aria-label').toLowerCase().includes(q)?1:.18)};print.onclick=()=>window.print();png.onclick=()=>{const source=viewport.querySelector('svg'),s=new XMLSerializer().serializeToString(source),img=new Image();img.onload=()=>{const c=document.createElement('canvas');c.width=source.viewBox.baseVal.width*2;c.height=source.viewBox.baseVal.height*2;const g=c.getContext('2d');g.scale(2,2);g.fillStyle='white';g.fillRect(0,0,c.width,c.height);g.drawImage(img,0,0);const a=document.createElement('a');a.download='diagrama-proceso.png';a.href=c.toDataURL('image/png');a.click()};img.src='data:image/svg+xml;charset=utf-8,'+encodeURIComponent(s)};
            </script></body></html>
            """;
        return template.Replace("__TITLE__", title).Replace("__FAVICON__", favicon).Replace("__DATA__", data);
#pragma warning restore CS0162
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
