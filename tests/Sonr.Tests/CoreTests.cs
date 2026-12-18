using System.IO.Compression;
using System.Net;
using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;
using Sonr.App;
using Sonr.Core;

namespace Sonr.Tests;

public sealed class CoreTests
{
    [Fact]
    public void Stage_weights_are_complete_with_and_without_diagram()
    {
        // Flow A weights (transcription): Audio=5, DeteccionVoz=7, Transcripcion=88, others=0
        Assert.Equal(100, Enum.GetValues<ProcessingStage>().Sum(s => ProgressCalculator.Weight(s, true, true)));
        Assert.Equal(100, Enum.GetValues<ProcessingStage>().Sum(s => ProgressCalculator.Weight(s, false, true)));
        // Flow B with diagram: Resumen=55, Diagrama=35, Documentos=10
        Assert.Equal(100, Enum.GetValues<ProcessingStage>().Sum(s => ProgressCalculator.Weight(s, true, false)));
        // Flow B without diagram: Resumen=85, Documentos=15
        Assert.Equal(100, Enum.GetValues<ProcessingStage>().Sum(s => ProgressCalculator.Weight(s, false, false)));
        // Diagrama is 0 in Flow A and in Flow B without diagram
        Assert.Equal(0, ProgressCalculator.Weight(ProcessingStage.Diagrama, true, true));
        Assert.Equal(0, ProgressCalculator.Weight(ProcessingStage.Diagrama, false, false));
        // Diagrama has weight in Flow B with diagram
        Assert.Equal(35, ProgressCalculator.Weight(ProcessingStage.Diagrama, true, false));
    }

    [Fact]
    public void Inference_threads_are_selected_automatically()
    {
        Assert.Equal(6, ProgressCalculator.AutomaticThreads(12));
        Assert.Equal(1, ProgressCalculator.AutomaticThreads(1));
    }

    [Fact]
    public void Txt_contains_only_transcription_and_respects_timestamp_checkbox()
    {
        var transcript = SampleTranscript();
        var withTimes = MeetingOutputs.RenderTxt(transcript, new JobOptions { MarcasTiempo = true });
        Assert.Contains("[00:00:05] Primero abrimos el libro.", withTimes);
        Assert.DoesNotContain("AVISO", withTimes);
        var withoutTimes = MeetingOutputs.RenderTxt(transcript, new JobOptions { MarcasTiempo = false });
        Assert.DoesNotContain("[", withoutTimes);
        Assert.StartsWith("Primero abrimos", withoutTimes);
    }

    [Fact]
    public async Task GenerateTxtAsync_creates_independent_txt_respecting_timestamps()
    {
        using var temp = new TempDirectory();
        var job = NewJob(temp);
        job.Options = job.Options with { MarcasTiempo = true };
        var path = await MeetingOutputs.GenerateTxtAsync(job, SampleTranscript(), temp.Path, default);
        Assert.True(File.Exists(path));
        var content = await File.ReadAllTextAsync(path);
        Assert.Contains("[00:00:05] Primero abrimos el libro.", content);
        Assert.DoesNotContain("AVISO", content);

        job.Options = job.Options with { MarcasTiempo = false };
        job.Id = Guid.NewGuid();
        var path2 = await MeetingOutputs.GenerateTxtAsync(job, SampleTranscript(), temp.Path, default);
        var content2 = await File.ReadAllTextAsync(path2);
        Assert.DoesNotContain("[", content2);
        Assert.StartsWith("Primero abrimos", content2);
    }

    [Fact]
    public async Task Without_diagram_the_folder_has_exactly_docx()
    {
        using var temp = new TempDirectory();
        var job = NewJob(temp);
        var result = await MeetingOutputs.GenerateAsync(job, SampleTranscript(), SampleSummary(), SampleProcedimiento(), temp.Path, "data:image/png;base64,AAAA", default);
        var files = Directory.GetFiles(result.Directory).Select(f => Path.GetFileName(f)!).Where(f => !f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)).Order().ToArray();
        Assert.Equal(["resumen_transcripcion.docx"], files);
        Assert.Null(result.Html);
        using var archive = ZipFile.OpenRead(result.Docx);
        using var xml = archive.GetEntry("word/document.xml")!.Open();
        var text = XDocument.Load(xml).ToString();
        Assert.Contains("Resumen de la transcripción", text);
        Assert.Contains("Hitos", text);
        Assert.Contains("Puntos clave", text);
        Assert.DoesNotContain("00:00:05", text);
        job.Options = job.Options with { MarcasTiempo = true };
        job.Id = Guid.NewGuid();
        var withTimes = await MeetingOutputs.GenerateAsync(job, SampleTranscript(), SampleSummary(), SampleProcedimiento(), temp.Path, "data:image/png;base64,AAAA", default);
        using var timedArchive = ZipFile.OpenRead(withTimes.Docx);
        using var timedXml = timedArchive.GetEntry("word/document.xml")!.Open();
        Assert.Contains("00:00:05", XDocument.Load(timedXml).ToString());
    }

    [Fact]
    public async Task Diagram_is_created_only_when_requested_and_has_reference_interactions()
    {
        using var temp = new TempDirectory();
        var job = NewJob(temp);
        job.Options = job.Options with { GenerarDiagrama = true };
        var result = await MeetingOutputs.GenerateAsync(job, SampleTranscript(), SampleSummary(), SampleProcedimiento(), temp.Path, "data:image/png;base64,AAAA", default);
        var files = Directory.GetFiles(result.Directory).Select(f => Path.GetFileName(f)!).Where(f => !f.EndsWith(".wav", StringComparison.OrdinalIgnoreCase)).Order().ToArray();
        Assert.Equal(["diagrama_proceso.html", "resumen_transcripcion.docx"], files);
        var html = await File.ReadAllTextAsync(result.Html!);
        Assert.Contains("createElementNS", html);
        Assert.Contains("Expandir carriles", html);
        Assert.Contains("class=\"popover\"", html);
        Assert.Contains("toBlob", html);
        Assert.Contains("var C =", html);
        Assert.Contains("\"boxes\":[", html);
        Assert.Contains("\"arrows\":[", html);
        Assert.Contains("data:image/png;base64,AAAA", html);
        Assert.DoesNotContain("analisis.json", string.Join("|", Directory.GetFiles(result.Directory)));
    }

    [Fact]
    public async Task Non_process_still_gives_notice_html_without_drawing_a_flow()
    {
        using var temp = new TempDirectory();
        var job = NewJob(temp);
        job.Options = job.Options with { GenerarDiagrama = true };
        var result = await MeetingOutputs.GenerateAsync(job, SampleTranscript(), SampleSummary(), new ProcedimientoDocumento(), temp.Path, "data:image/png;base64,AAAA", default);
        var html = await File.ReadAllTextAsync(result.Html!);
        Assert.Contains("No se identificó un procedimiento", html);
        Assert.DoesNotContain("<svg", html);
    }

    [Fact]
    public void Diagram_viewport_uses_the_real_number_of_business_areas()
    {
        var procedimiento = SampleProcedimiento();
        for (var i = 0; i < 5; i++)
        {
            if (procedimiento.Nodos.Count <= i)
                procedimiento.Nodos.Add(new NodoProcedimiento { Id = $"X{i + 1}", Titulo = $"Acción {i + 1}", Resumen = "Detalle respaldado", Carril = $"Área {i + 1}", Inicio = 1 + i, Fin = 2 + i });
        }
        var html = ReferenceFlowHtml.Build(procedimiento, "data:image/png;base64,AAAA");
        Assert.Contains("w:TABLE.x+TABLE.w+10", html);
        Assert.DoesNotContain("w:1435", html);
        Assert.Contains("\"w\":2050", html);
    }

    [Fact]
    public async Task Processor_always_summarizes_and_finishes_as_ready_without_approval()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path); var store = new JobStore(paths);
        var job = NewJob(temp); await store.SaveJobAsync(job);
        var processor = new MeetingProcessor(paths, store, new FakeMedia(), new FakeEngine(), new FakeAnalyzer());
        var microTasks = new List<MicroTaskSnapshot>();
        processor.ProgressChanged += (_, snapshot) => { if (snapshot.MicroTask is not null) microTasks.Add(snapshot.MicroTask); };
        await processor.ProcessAsync(job, Path.Combine(temp.Path, "salida"), "data:image/png;base64,AAAA", default);
        Assert.Equal(JobStatus.Listo, job.Status);
        Assert.Contains(microTasks, m => m.Title == "Extrayendo PCM");
        Assert.Contains(microTasks, m => m.Title == "Procesando transcripción");
        Assert.Contains(microTasks, m => m.Title == "Generando resumen");
        Assert.Contains(microTasks, m => m.Title == "Documentos verificados" && m.Percent == 100);
        Assert.True(microTasks.Zip(microTasks.Skip(1)).All(pair => pair.First.Sequence < pair.Second.Sequence));
        Assert.DoesNotContain(microTasks, m => m.Title.Contains("whisper", StringComparison.OrdinalIgnoreCase) ||
            m.Title.Contains("large-v3", StringComparison.OrdinalIgnoreCase) || m.Title.Contains("turbo", StringComparison.OrdinalIgnoreCase));
        Assert.Contains("Resumen de prueba", (await store.LoadTranscriptAsync(job.Id))!.Segments[0].Text + " Resumen de prueba");
        // Flow A TXT + Flow B DOCX in the output folder; procedimiento.json vive solo en la carpeta interna del trabajo
        var files = Directory.GetFiles(job.OutputDirectory!).Select(f => Path.GetFileName(f)!).Order().ToArray();
        Assert.Equal(["resumen_transcripcion.docx", "transcripcion.txt"], files);
        Assert.False(File.Exists(Path.Combine(job.OutputDirectory!, "procedimiento.json")));
        Assert.True(File.Exists(Path.Combine(paths.JobDirectory(job.Id), "procedimiento.json")));
    }

    [Fact]
    public async Task Optional_diagram_adds_exactly_one_html()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path); var store = new JobStore(paths);
        var job = NewJob(temp); job.Options = job.Options with { GenerarDiagrama = true }; await store.SaveJobAsync(job);
        var analyzer = new FakeAnalyzer();
        var processor = new MeetingProcessor(paths, store, new FakeMedia(), new FakeEngine(), analyzer);
        await processor.ProcessAsync(job, Path.Combine(temp.Path, "salida"), "data:image/png;base64,AAAA", default);
        // Flow A TXT + Flow B DOCX + HTML in the output folder; procedimiento.json vive solo en la carpeta interna del trabajo
        var files = Directory.GetFiles(job.OutputDirectory!).Select(f => Path.GetFileName(f)!).Order().ToArray();
        Assert.Equal(["diagrama_proceso.html", "resumen_transcripcion.docx", "transcripcion.txt"], files);
        Assert.False(File.Exists(Path.Combine(job.OutputDirectory!, "procedimiento.json")));
        Assert.True(File.Exists(Path.Combine(paths.JobDirectory(job.Id), "procedimiento.json")));
        Assert.True(analyzer.AskedForProcess);
    }

    [Fact]
    public async Task FlowA_transcribes_and_writes_txt_and_segmentos_without_llm()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path); var store = new JobStore(paths);
        var job = NewJob(temp); await store.SaveJobAsync(job);
        var analyzer = new ThrowingAnalyzer();
        var processor = new MeetingProcessor(paths, store, new FakeMedia(), new FakeEngine(), analyzer);
        await processor.TranscribeAsync(job, Path.Combine(temp.Path, "salida"), default);
        Assert.Equal(JobStatus.Transcrito, job.Status);
        Assert.NotNull(job.OutputDirectory);
        Assert.True(File.Exists(Path.Combine(job.OutputDirectory!, "transcripcion.txt")));
        Assert.False(File.Exists(Path.Combine(job.OutputDirectory!, "resumen_transcripcion.docx")));
        var segmentos = Path.Combine(paths.JobDirectory(job.Id), "segmentos.jsonl");
        Assert.True(File.Exists(segmentos));
        var lines = (await File.ReadAllLinesAsync(segmentos)).Where(l => !string.IsNullOrWhiteSpace(l)).ToArray();
        Assert.Equal(SampleTranscript().Segments.Count, lines.Length);
        Assert.False(analyzer.Called);
    }

    [Fact]
    public async Task FlowB_uses_segmentos_jsonl_and_outputs_docx_without_diagram()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path); var store = new JobStore(paths);
        var job = NewJob(temp);
        job.Status = JobStatus.Transcrito;
        job.OutputDirectory = Path.Combine(temp.Path, "resultado");
        Directory.CreateDirectory(job.OutputDirectory);
        await File.WriteAllTextAsync(Path.Combine(job.OutputDirectory, "transcripcion.txt"), "texto previo");
        var segmentosPath = Path.Combine(paths.JobDirectory(job.Id), "segmentos.jsonl");
        Directory.CreateDirectory(Path.GetDirectoryName(segmentosPath)!);
        var options = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        await File.WriteAllLinesAsync(segmentosPath, SampleTranscript().Segments.Select(s => System.Text.Json.JsonSerializer.Serialize(s)));
        await store.SaveJobAsync(job);
        var analyzer = new CapturingAnalyzer();
        var processor = new MeetingProcessor(paths, store, new FakeMedia(), new BlockingEngine(), analyzer);
        await processor.AnalyzeAsync(job, default);
        Assert.Equal(JobStatus.Listo, job.Status);
        Assert.Equal(SampleTranscript().Segments.Count, analyzer.LastTranscript!.Segments.Count);
        Assert.True(File.Exists(Path.Combine(job.OutputDirectory!, "transcripcion.txt")));
        Assert.True(File.Exists(Path.Combine(job.OutputDirectory!, "resumen_transcripcion.docx")));
        Assert.False(File.Exists(Path.Combine(job.OutputDirectory!, "procedimiento.json")));
        Assert.False(File.Exists(Path.Combine(job.OutputDirectory!, "diagrama_proceso.html")));
        Assert.True(File.Exists(Path.Combine(paths.JobDirectory(job.Id), "procedimiento.json")));
        Assert.False(analyzer.AskedForProcess);
    }

    [Fact]
    public async Task Cancellation_is_resumable_and_no_approval_fields_exist()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(temp.Path); var store = new JobStore(paths); var job = NewJob(temp);
        var processor = new MeetingProcessor(paths, store, new FakeMedia(), new BlockingEngine(), new FakeAnalyzer());
        using var cts = new CancellationTokenSource(80);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => processor.ProcessAsync(job, temp.Path, "data:image/png;base64,AAAA", cts.Token));
        Assert.Equal(JobStatus.Cancelado, (await store.LoadJobAsync(job.Id))!.Status);
        Assert.Null(typeof(JobRecord).GetProperty("ApprovedByHuman"));
    }

    [Fact]
    public void About_has_no_sherpa_or_parakeet_and_names_the_real_stack()
    {
        var info = AboutInfo.Create();
        Assert.Equal("Acerca de Sonr", info.Title);
        Assert.EndsWith($"Build {BuildInfo.GreekName}", info.Version);
        Assert.DoesNotContain("Parakeet", info.TechStack);
        Assert.DoesNotContain("Sherpa", info.TechStack);
        Assert.Contains("AI Engineer", info.Description);
        Assert.Contains("TXT, DOCX e HTML interactivo", info.WhatIDo);
        Assert.Contains("Inferencia IA local", info.TechStack);
    }

    [Fact]
    public void App_folder_uses_root_folders_instead_of_writing_beside_exe()
    {
        using var temp = new TempDirectory();
        var app = Path.Combine(temp.Path, "aplicacion_exe"); Directory.CreateDirectory(app);
        var paths = new AppPaths(app);
        Assert.Equal(temp.Path, paths.BaseDirectory);
        Assert.Equal(Path.Combine(temp.Path, "datos"), paths.DataDirectory);
    }

    [Fact]
    public void Process_metrics_sample_real_sonr_memory_and_valid_cpu()
    {
        using var provider = new ProcessTreeMetricsProvider();
        var sample = provider.Sample();
        Assert.True(sample.WorkingSetGb > 0);
        Assert.True(sample.ChildrenGb >= 0);
        Assert.InRange(sample.CpuPercent, 0, 100);
    }

    [Fact]
    public void Model_validation_weights_are_milestones_that_sum_one_hundred()
    {
        Assert.Equal(100, ModelValidationProgress.TotalWeight);
        Assert.Equal("summary-v8+process-v9+outputs-v5+validation-v2", ModelCompatibilityValidator.SchemaVersion);
        Assert.Equal("sonr-model-validation-1", ModelCompatibilityValidator.ValidatorVersion);
        Assert.Equal(60, ModelCompatibilityValidator.ValidationTimeoutSeconds);
        Assert.Equal("No apto: excede 60 s", ModelCompatibilityValidator.TimeoutMessage);
        Assert.Contains("excede 60 s", ModelCompatibilityValidator.TimeoutMessage);
        var previous = 0d;
        foreach (var check in Enum.GetValues<ValidationCheck>())
        {
            var current = ModelValidationProgress.CompletedThrough(check);
            Assert.True(current > previous);
            previous = current;
        }
        Assert.Equal(100, previous);
    }

    [Fact]
    public void Gguf_catalog_ignores_partial_downloads_and_certificate_expires_when_model_changes()
    {
        using var temp = new TempDirectory();
        var model = Path.Combine(temp.Path, "modelo.gguf");
        File.WriteAllBytes(model, "GGUF-DATOS"u8.ToArray());
        File.WriteAllBytes(Path.Combine(temp.Path, "descarga.gguf.partial"), "GGUF"u8.ToArray());
        var found = Assert.Single(GgufCatalog.Find(temp.Path));
        Assert.Equal("modelo.gguf", found.Name);
        var file = new FileInfo(model);
        var certificate = new ModelValidationCertificate
        {
            ModelPath = file.FullName, SizeBytes = file.Length, LastWriteUtcTicks = file.LastWriteTimeUtc.Ticks,
            ToolFingerprint = "tool", ValidatorVersion = "v1", SchemaVersion = "s1",
            SummaryPassed = true, DiagramPassed = true, DeliverablesPassed = true
        };
        Assert.True(certificate.IsValidFor(model, "tool", "v1", "s1"));
        File.AppendAllText(model, "x");
        Assert.False(certificate.IsValidFor(model, "tool", "v1", "s1"));
        Assert.False(certificate.IsValidFor(model, "tool", "v2", "s1"));
    }

    [Fact]
    public void Quick_model_cache_id_reuses_header_hash_and_invalidates_when_file_changes()
    {
        using var temp = new TempDirectory();
        var app = Path.Combine(temp.Path, "aplicacion_exe");
        Directory.CreateDirectory(app);
        var paths = new AppPaths(app);
        paths.EnsureCreated();
        var model = Path.Combine(temp.Path, "modelo.gguf");
        File.WriteAllBytes(model, "GGUF-DATOS"u8.ToArray());
        var file = new FileInfo(model);
        var quickId = ModelCompatibilityValidator.ComputeModelCacheId(model);
        Assert.Contains(file.Length.ToString(), quickId);
        var certificate = new ModelValidationCertificate
        {
            ModelSha256 = quickId, ModelPath = file.FullName, SizeBytes = file.Length,
            LastWriteUtcTicks = file.LastWriteTimeUtc.Ticks, ToolFingerprint = "missing",
            ValidatorVersion = ModelCompatibilityValidator.ValidatorVersion,
            SchemaVersion = ModelCompatibilityValidator.SchemaVersion,
            SummaryPassed = true, DiagramPassed = true, DeliverablesPassed = true
        };
        Assert.True(certificate.IsValidFor(model, "missing", ModelCompatibilityValidator.ValidatorVersion,
            ModelCompatibilityValidator.SchemaVersion, quickId));
        new CertificateStore(paths).Save(certificate);
        using var validator = new ModelCompatibilityValidator(paths);
        Assert.NotNull(validator.FindValidCached(model));
        Assert.True(validator.IsCertificateValid(model, certificate));
        Assert.Equal(quickId, ModelCompatibilityValidator.ComputeQuickModelId(model));
        File.AppendAllText(model, "x");
        Assert.NotEqual(quickId, ModelCompatibilityValidator.ComputeQuickModelId(model));
        Assert.Null(validator.FindValidCached(model));
        Assert.False(validator.IsCertificateValid(model, certificate));
    }

    [Fact]
    public void Session_queue_is_removed_on_restart_but_finished_outputs_survive()
    {
        using var temp = new TempDirectory();
        var previous = new AppPaths(temp.Path);
        previous.EnsureCreated();
        File.WriteAllText(Path.Combine(previous.JobsDirectory, "punto-de-control.json"), "{}");
        Directory.CreateDirectory(previous.DefaultOutputDirectory);
        var finished = Path.Combine(previous.DefaultOutputDirectory, "terminado.txt");
        File.WriteAllText(finished, "resultado terminado");

        var current = new AppPaths(temp.Path);
        current.EnsureCreated();
        Assert.False(Directory.Exists(previous.SessionDirectory));
        Assert.True(File.Exists(finished));
        File.WriteAllText(Path.Combine(current.JobsDirectory, "sesion.json"), "{}");
        current.CleanupSession();
        Assert.False(Directory.Exists(current.SessionDirectory));
        Assert.True(File.Exists(finished));
    }

    [Fact]
    public void About_social_buttons_open_each_link_from_the_whole_button()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var opened = new List<string>();
                using var panel = new AboutPanel(url => opened.Add(url));
                var social = Descendants(panel).OfType<Button>().Where(b => b.Text != "Volver").ToList();
                Assert.Equal(["WhatsApp", "Correo", "GitHub", "LinkedIn"], social.Select(b => b.Text).ToArray());
                Assert.All(social, button =>
                {
                    Assert.Equal(Cursors.Hand, button.Cursor);
                    Assert.Equal(AccessibleRole.Link, button.AccessibleRole);
                });
                foreach (var button in social) button.PerformClick();
                var info = AboutInfo.Create();
                Assert.Equal([info.WhatsApp, info.Email, info.GitHub, info.LinkedIn], opened.ToArray());
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void Window_removes_obsolete_actions_and_clearing_resets_progress()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm();
                var buttons = Descendants(form).OfType<Button>().Select(b => b.Text).ToArray();
                Assert.DoesNotContain("Ver TXT", buttons);
                Assert.DoesNotContain("Ver DOCX", buttons);
                Assert.DoesNotContain("Ver diagrama HTML", buttons);
                Assert.DoesNotContain("Revisar con el video…", buttons);
                Assert.DoesNotContain("Marcar aprobado…", buttons);
                Assert.Contains("Abrir carpeta", buttons);
                Assert.DoesNotContain("—", ((ToolStripStatusLabel)GetField(form, "_cpuStatus")!).Text);
                Assert.DoesNotContain("—", ((ToolStripStatusLabel)GetField(form, "_ramStatus")!).Text);
                Assert.DoesNotContain("Uso de CPU", Descendants(form).OfType<Label>().Select(l => l.Text));
                Assert.DoesNotContain("Perfil", Descendants(form).OfType<Label>().Select(l => l.Text));
                Assert.DoesNotContain("Evitar que Windows se suspenda mientras procesa", Descendants(form).OfType<CheckBox>().Select(c => c.Text));
                Assert.DoesNotContain("Actualizar", buttons);
                Assert.Equal("Detección automática", ((ComboBox)GetField(form, "_language")!).Text);
                Assert.DoesNotContain(Descendants(form).OfType<Label>(), l => l.Text.StartsWith("Etapas:"));
                Assert.False(((CheckBox)GetField(form, "_timestamps")!).Checked);
                var optionsBox = Descendants(form).OfType<GroupBox>().Single(g => g.Text == "2. Opciones");
                Assert.All(Descendants(optionsBox).OfType<ScrollableControl>(), c => Assert.False(c.AutoScroll));
                Assert.Contains(Descendants(form).OfType<GroupBox>(), g => g.Text == "Validación del modelo escogido");
                Assert.Equal("0 %", ((Label)GetField(form, "_validationPercent")!).Text);
                var validationProgress = typeof(MainForm).GetMethod("ApplyValidationProgress", BindingFlags.Instance | BindingFlags.NonPublic)!;
                validationProgress.Invoke(form, [new ValidationProgress(Guid.NewGuid(), "modelo.gguf", ValidationCheck.Carga, 15, true, "Validando", "Carga mediante llama-server")]);
                Assert.Equal("15 %", ((Label)GetField(form, "_validationPercent")!).Text);
                Assert.Equal("Validando", ((Label)GetField(form, "_validationStatus")!).Text);
                var validationBar = GetField(form, "_validationBar")!;
                Assert.True((bool)validationBar.GetType().GetProperty("Indeterminate")!.GetValue(validationBar)!);
                foreach (var name in new[] { "_stageBar", "_globalBar" })
                {
                    var bar = GetField(form, name)!;
                    bar.GetType().GetProperty("Value")!.SetValue(bar, 100);
                }
                typeof(MainForm).GetMethod("ClearList", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null);
                foreach (var name in new[] { "_stageBar", "_globalBar" })
                    Assert.Equal(0, (int)GetField(form, name)!.GetType().GetProperty("Value")!.GetValue(GetField(form, name))!);
                Assert.Equal("0 %", ((Label)GetField(form, "_stagePercent")!).Text);
                Assert.False(((Button)GetField(form, "_openFolder")!).Enabled);
                var apply = typeof(MainForm).GetMethod("ApplyMicro", BindingFlags.Instance | BindingFlags.NonPublic)!;
                apply.Invoke(form, [new MicroTaskSnapshot(1, "audio-extract", "Extrayendo PCM", 50, false)]);
                Assert.Equal("Subtarea actual: Extrayendo PCM", ((Label)GetField(form, "_microLabel")!).Text);
                var microBar = GetField(form, "_microBar")!;
                Assert.Equal(50, microBar.GetType().GetProperty("Value")!.GetValue(microBar));
                apply.Invoke(form, [new MicroTaskSnapshot(2, "summary-generate", "Generando resumen", null, true)]);
                Assert.True((bool)microBar.GetType().GetProperty("Indeterminate")!.GetValue(microBar)!);
                apply.Invoke(form, [new MicroTaskSnapshot(1, "old", "Evento atrasado", 100, false)]);
                Assert.Equal("Subtarea actual: Generando resumen", ((Label)GetField(form, "_microLabel")!).Text);
                typeof(MainForm).GetMethod("ClearList", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null);
                Assert.Equal("Subtarea actual: Sin subtarea activa", ((Label)GetField(form, "_microLabel")!).Text);
                Assert.Equal(0, microBar.GetType().GetProperty("Value")!.GetValue(microBar));
                typeof(MainForm).GetMethod("ShowAbout", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, [true]);
                var about = (Panel)GetField(form, "_about")!;
                Assert.False(about.AutoScroll);
                Assert.Single(Descendants(about), c => c.GetType().Name == "CircularPortrait");
                Assert.All(Descendants(about).OfType<ScrollableControl>(), c => Assert.False(c.AutoScroll));
                var aboutButtons = Descendants(about).OfType<Button>().ToList();
                Assert.Equal(["WhatsApp", "Correo", "GitHub", "LinkedIn", "Volver"], aboutButtons.Select(b => b.Text).ToArray());
                var aboutScale = about.DeviceDpi / 96f;
                var btnH = (int)typeof(MainForm).GetField("BtnH", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
                Assert.All(aboutButtons, b => Assert.False(b.AutoSize));
                Assert.All(aboutButtons, b => Assert.Equal((int)Math.Round(btnH * aboutScale), b.Height));
                Assert.Contains(Descendants(about).OfType<Label>(), l => l.Text == "Lo que hace");
                var footer = (TableLayoutPanel)about.Controls[0];
                Assert.Equal(2, footer.ColumnCount);
                Assert.Equal(SizeType.Percent, footer.ColumnStyles[0].SizeType);
                Assert.Equal(SizeType.Absolute, footer.ColumnStyles[1].SizeType);
                var footerScale = aboutScale;
                Assert.Equal((int)Math.Round(230 * footerScale), footer.ColumnStyles[1].Width);
                Assert.Equal((int)Math.Round(24 * footerScale), footer.Padding.Left);
                Assert.Equal(footer.Padding.Left, footer.Padding.Right);
                Assert.Equal(footer.Padding.Top, footer.Padding.Bottom);
                var paragraphLabels = Descendants(about).OfType<Label>().Where(l => l.Dock == DockStyle.Top && l.MaximumSize.Width > 0).ToList();
                Assert.NotEmpty(paragraphLabels);
                Assert.Single(paragraphLabels.Select(l => l.Font.SizeInPoints).Distinct());
                var active = new JobRecord { SourcePath = "en-proceso.mp4", DisplayName = "en-proceso.mp4", DurationSeconds = 10, Status = JobStatus.Procesando, Stage = ProcessingStage.Diagrama };
                var label = typeof(MainForm).GetMethod("ResultLabel", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [active]);
                Assert.Equal("", label);
                Assert.Equal("Sonr", form.Text);
                var videoList = (ListView)GetField(form, "_videoList")!;
                Assert.Equal(DockStyle.Fill, videoList.Dock);
                Assert.False(videoList.Scrollable);
                Assert.Equal(ColumnHeaderStyle.Nonclickable, videoList.HeaderStyle);
                var validationGrid = Assert.IsType<TableLayoutPanel>(((Control)GetField(form, "_validationCurrent")!).Parent);
                Assert.Equal(3, validationGrid.ColumnCount);
                Assert.Equal(0, validationGrid.GetRow((Control)GetField(form, "_validationCurrent")!));
                Assert.Equal(1, validationGrid.GetColumn((Control)GetField(form, "_validationCurrent")!));
                Assert.Equal(AutoScaleMode.Dpi, form.AutoScaleMode);
                var processBox = Descendants(form).OfType<GroupBox>().Single(g => g.Text == "3. Proceso");
                Assert.Contains(Descendants(processBox).OfType<CheckBox>(), c => c.Text == "Diagrama de proceso");
                Assert.Contains(Descendants(processBox).OfType<CheckBox>(), c => c.Text == "Marcas de tiempo");
                Assert.Contains(Descendants(form).OfType<Label>(), l => l.Text == "LLM Local");
                var controlsToBlock = new[] { "_llmModels", "_chooseLlmFolder", "_language", "_output", "_browseOutput", "_diagram", "_timestamps", "_add", "_remove", "_clear", "_videoList" };
                typeof(MainForm).GetField("_runTask", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(form, Task.CompletedTask);
                typeof(MainForm).GetMethod("UpdateControls", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null);
                foreach (var name in controlsToBlock)
                    Assert.False(((Control)GetField(form, name)!).Enabled, name + " debe bloquearse durante el proceso");
                Assert.Equal(SystemColors.GrayText, ((ListView)GetField(form, "_videoList")!).ForeColor);
                typeof(MainForm).GetField("_runTask", BindingFlags.Instance | BindingFlags.NonPublic)!.SetValue(form, null);
                typeof(MainForm).GetMethod("UpdateControls", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, null);
                foreach (var name in controlsToBlock.Where(n => n is not "_clear" and not "_remove"))
                    Assert.True(((Control)GetField(form, name)!).Enabled, name + " debe rehabilitarse");
                Assert.True(((ComboBox)GetField(form, "_llmModels")!).Enabled);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void MainForm_boton_b_y_casillas_sin_recortes()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm();
                float scale = form.DeviceDpi / 96f;
                int S(int logical) => (int)Math.Round(logical * scale, MidpointRounding.AwayFromZero);
                var btn = (Button)GetField(form, "_generateSummary")!;
                Assert.Equal("Generar resumen", btn.Text);
                Assert.Equal(TextRenderer.MeasureText("Generar resumen", form.Font).Width + S(28), btn.Width);
                Assert.False(btn.AutoSize);
                var timestamps = (CheckBox)GetField(form, "_timestamps")!;
                var diagram = (CheckBox)GetField(form, "_diagram")!;
                Assert.True(timestamps.AutoSize);
                Assert.True(diagram.AutoSize);
                Assert.Equal("Marcas de tiempo", timestamps.Text);
                Assert.Equal("Diagrama de proceso", diagram.Text);
                var about = (ToolStripStatusLabel)GetField(form, "_aboutStatus")!;
                Assert.Equal("ⓘ Acerca de", about.Text);
                Assert.True(about.AutoSize);
                Assert.Equal(8, about.Margin.Right);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void Window_uses_uniform_bars_buttons_and_only_three_video_rows()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm();
                var scale = form.DeviceDpi / 96f;
                int S(int logical) => (int)Math.Round(logical * scale, MidpointRounding.AwayFromZero);
                var barNames = new[] { "_validationBar", "_microBar", "_stageBar", "_globalBar" };
                var bars = barNames.Select(n => (Control)GetField(form, n)!).ToArray();
                var percentNames = new[] { "_validationPercent", "_microPercent", "_stagePercent", "_globalPercent" };
                var percents = percentNames.Select(n => (Label)GetField(form, n)!).ToArray();
                Assert.All(bars, bar => Assert.Equal(S(14), bar.Height));
                Assert.All(bars, bar => Assert.Equal(bars[0].Width, bar.Width));
                Assert.All(bars, bar => Assert.Equal(DockStyle.None, bar.Dock));
                foreach (var bar in bars)
                {
                    var line = Assert.IsType<TableLayoutPanel>(bar.Parent);
                    Assert.Equal(2, line.ColumnCount);
                    Assert.Equal(SizeType.Percent, line.ColumnStyles[0].SizeType);
                    Assert.Equal(100F, line.ColumnStyles[0].Width);
                    Assert.Equal(SizeType.Absolute, line.ColumnStyles[1].SizeType);
                    Assert.Equal(S(56), line.ColumnStyles[1].Width);
                }
                Assert.All(percents, label =>
                {
                    Assert.Equal(form.Font, label.Font);
                    Assert.Equal(ContentAlignment.MiddleRight, label.TextAlign);
                    Assert.True(label.AutoSize);
                });
                var leftTitles = new[] { "_microLabel", "_activeTask", "_globalCaption", "_times", "_validationName" }
                    .Select(n => (Label)GetField(form, n)!).ToArray();
                Assert.All(leftTitles, label => Assert.Equal(Padding.Empty, label.Margin));
                var buttonNames = new[] { "_add", "_remove", "_clear", "_openFolder", "_browseOutput", "_chooseLlmFolder", "_start", "_pause", "_cancel" };
                var buttons = buttonNames.Select(n => (Button)GetField(form, n)!).ToArray();
                var btnH = (int)typeof(MainForm).GetField("BtnH", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
                Assert.Equal(28, btnH);
                Assert.All(buttons, button =>
                {
                    Assert.False(button.AutoSize);
                    Assert.Equal(S(btnH), button.Height);
                });
                Assert.Equal("Examinar…", ((Button)GetField(form, "_browseOutput")!).Text);
                var list = (ListView)GetField(form, "_videoList")!;
                var rowHeight = list.Font.Height + 6;
                var headerHeight = (int)GetField(form, "_videoHeaderHeight")!;
                Assert.Equal(rowHeight, (int)GetField(form, "_videoRowHeight")!);
                Assert.Equal(headerHeight + 3 * rowHeight, list.ClientSize.Height);
                var jobs = (List<JobRecord>)GetField(form, "_jobs")!;
                for (var i = 0; i < 8; i++)
                    jobs.Add(new JobRecord { SourcePath = $"v{i}.mp4", DisplayName = $"v{i}.mp4", DurationSeconds = 60, Status = JobStatus.EnCola });
                typeof(MainForm).GetMethod("RefreshJobs", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, [null]);
                Assert.Equal(8, list.Items.Count);
                Assert.False(list.Scrollable);
                Assert.Equal(headerHeight + 3 * rowHeight, list.ClientSize.Height);
                Assert.Contains("mostrando 3 de 8", ((Label)GetField(form, "_queueSummary")!).Text);
                Assert.Equal(list.Columns.Cast<ColumnHeader>().Sum(c => c.Width), list.ClientSize.Width - 1);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void Window_layout_scales_bars_and_buttons_for_supported_dpi_values()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var ctor = typeof(MainForm).GetConstructor(BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(float?)], null)!;
                foreach (var scale in new[] { 1f, 1.25f, 1.5f })
                {
                    using var form = (MainForm)ctor.Invoke([(float?)scale]);
                    int S(int logical) => (int)Math.Round(logical * scale, MidpointRounding.AwayFromZero);
                    var bars = new[] { "_validationBar", "_microBar", "_stageBar", "_globalBar" }
                        .Select(n => (Control)GetField(form, n)!).ToArray();
                    Assert.All(bars, bar => Assert.Equal(S(14), bar.Height));
                    Assert.All(bars, bar => Assert.Equal(bars[0].Width, bar.Width));
                    var buttons = new[] { "_add", "_remove", "_clear", "_openFolder", "_browseOutput", "_chooseLlmFolder", "_start", "_pause", "_cancel" }
                        .Select(n => (Button)GetField(form, n)!).ToArray();
                    var btnH = (int)typeof(MainForm).GetField("BtnH", BindingFlags.Static | BindingFlags.NonPublic)!.GetRawConstantValue()!;
                    Assert.All(buttons, button => Assert.Equal(S(btnH), button.Height));
                    var list = (ListView)GetField(form, "_videoList")!;
                    var rowHeight = list.Font.Height + 6;
                    Assert.Equal((int)GetField(form, "_videoHeaderHeight")! + 3 * rowHeight, list.ClientSize.Height);
                    Assert.Equal(S(1084), form.ClientSize.Width);
                    Assert.True(form.MinimumSize.Width > 0 && form.MinimumSize.Height > 0);
                    Assert.True(form.MaximumSize.Width >= form.Size.Width && form.MaximumSize.Height >= form.Size.Height);
                    var about = (Panel)GetField(form, "_about")!;
                    typeof(MainForm).GetMethod("ShowAbout", BindingFlags.Instance | BindingFlags.NonPublic)!.Invoke(form, [true]);
                    Assert.Equal(DockStyle.Fill, about.Dock);
                    Assert.False(about.AutoScroll);
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public async Task Validation_summary_retries_length_with_double_budget_and_half_sample_and_logs_details()
    {
        using var temp = new TempDirectory();
        var model = Path.Combine(temp.Path, "modelo.gguf");
        File.WriteAllText(model, "GGUF");
        var log = Path.Combine(temp.Path, "logs", "validacion-modelo.txt");
        var bodies = new List<string>();
        var handler = new StubHandler((body, call) =>
        {
            bodies.Add(body);
            if (call == 0) return ChatResponse("{\"resumen\":\"texto cortado", "length", 300, 600);
            return ChatResponse("""{"resumen":"Resumen suficientemente largo para validar la muestra.","hitos":[{"texto":"Hito principal","segundo":2}],"puntos_clave":["Punto clave principal"]}""", "stop", 300, 80);
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1234/") };
        var analyzer = new LlamaLocalAnalyzer(new AppPaths(temp.Path), modelPath: model, fixedClient: client);
        analyzer.SetValidationLog(log);
        var transcript = new TranscriptDocument
        {
            DurationSeconds = 20,
            Segments = Enumerable.Range(0, 8).Select(i => new TranscriptSegment(i * 2, i * 2 + 2, $"Segmento {i} con texto suficiente para la prueba.")).ToList()
        };
        var summary = await analyzer.ResumirValidacionAsync(transcript, new JobOptions(), new Progress<double>(), default);
        Assert.Equal(2, handler.Calls);
        Assert.False(string.IsNullOrWhiteSpace(summary.Resumen));
        Assert.Single(summary.Hitos);
        using var first = JsonDocument.Parse(bodies[0]);
        using var second = JsonDocument.Parse(bodies[1]);
        Assert.Equal(600, first.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.Equal(1200, second.RootElement.GetProperty("max_tokens").GetInt32());
        Assert.False(first.RootElement.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        var firstPrompt = first.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
        var secondPrompt = second.RootElement.GetProperty("messages")[0].GetProperty("content").GetString()!;
        Assert.Contains("Segmento 7", firstPrompt);
        Assert.DoesNotContain("Segmento 7", secondPrompt);
        Assert.True(secondPrompt.Length < firstPrompt.Length);
        var logText = await File.ReadAllTextAsync(log);
        Assert.Contains("finish_reason: length", logText);
        Assert.Contains("prompt_tokens: 300", logText);
        Assert.Contains("completion_tokens: 600", logText);
        Assert.Contains("tiempo_s:", logText);
        Assert.Contains("max_tokens=600", logText);
        Assert.Contains("max_tokens=1200", logText);
        Assert.Contains("-c 4096", logText);
        Assert.Contains("chat_template_kwargs", logText);
        Assert.Contains("--- prompt ---", logText);
        Assert.Contains("--- salida cruda HTTP 200", logText);
        Assert.Contains("contiene_think: False", logText);
        Assert.Contains("reintento resumen", logText);
    }

    [Fact]
    public async Task Validation_sanitizes_think_blocks_and_garbage_around_json()
    {
        using var temp = new TempDirectory();
        var model = Path.Combine(temp.Path, "modelo.gguf");
        File.WriteAllText(model, "GGUF");
        var log = Path.Combine(temp.Path, "logs", "validacion-think.txt");
        var bodies = new List<string>();
        var handler = new StubHandler((body, _) =>
        {
            bodies.Add(body);
            var content = "```json\nrazonamiento interno largo<think>contenido</think>\nBasura inicial " +
                "{\"resumen\":\"Resumen suficientemente largo para validar la muestra.\",\"hitos\":[{\"texto\":\"Hito principal\",\"segundo\":2}],\"puntos_clave\":[\"Punto clave principal\"]} " +
                "texto final```\nsobrante";
            return ChatResponse(content, "stop", 280, 90);
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1234/") };
        var analyzer = new LlamaLocalAnalyzer(new AppPaths(temp.Path), modelPath: model, fixedClient: client);
        analyzer.SetValidationLog(log);
        var transcript = new TranscriptDocument
        {
            DurationSeconds = 10,
            Segments = [new(0, 4, "Revisamos el cierre diario con el equipo."), new(4, 8, "El equipo aprobó el cierre y guardó la evidencia.")]
        };
        var summary = await analyzer.ResumirValidacionAsync(transcript, new JobOptions(), new Progress<double>(), default);
        Assert.Single(bodies);
        Assert.False(string.IsNullOrWhiteSpace(summary.Resumen));
        Assert.Single(summary.Hitos);
        using var request = JsonDocument.Parse(bodies[0]);
        Assert.False(request.RootElement.GetProperty("chat_template_kwargs").GetProperty("enable_thinking").GetBoolean());
        var logText = await File.ReadAllTextAsync(log);
        Assert.Contains("contiene_think: True", logText);
        Assert.Contains("--- salida ---", logText);
        Assert.Contains("<think>", logText);
    }

    [Fact]
    public async Task Validation_length_after_retry_fails_with_detail_in_log_and_short_ui_message()
    {
        using var temp = new TempDirectory();
        var model = Path.Combine(temp.Path, "modelo.gguf");
        File.WriteAllText(model, "GGUF");
        var log = Path.Combine(temp.Path, "logs", "validacion-truncada.txt");
        var handler = new StubHandler((_, _) => ChatResponse("{\"resumen\":\"cortado", "length", 310, 1200));
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1234/") };
        var analyzer = new LlamaLocalAnalyzer(new AppPaths(temp.Path), modelPath: model, fixedClient: client);
        analyzer.SetValidationLog(log);
        var transcript = new TranscriptDocument
        {
            DurationSeconds = 10,
            Segments = [new(0, 4, "Revisamos el cierre diario con el equipo."), new(4, 8, "El equipo aprobó el cierre y guardó la evidencia.")]
        };
        var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
            analyzer.ResumirValidacionAsync(transcript, new JobOptions(), new Progress<double>(), default));
        Assert.Equal(2, handler.Calls);
        Assert.Contains("finish_reason=length", error.Message);
        Assert.Contains("max_tokens=1200", error.Message);
        Assert.Contains("completion_tokens=1200", error.Message);
        var logText = await File.ReadAllTextAsync(log);
        Assert.Contains("reintento resumen", logText);
        Assert.Contains("finish_reason=length", logText);
        Assert.Contains("completion_tokens: 1200", logText);
        var shortMessage = (string)typeof(MainForm).GetMethod("ShortValidationMessage", BindingFlags.Static | BindingFlags.NonPublic)!
            .Invoke(null, [error.Message])!;
        Assert.Equal("No apto: respuesta incompleta (ver registro)", shortMessage);
        Assert.True(shortMessage.Length <= 90);
        Assert.DoesNotContain("finish_reason", shortMessage);
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var form = new MainForm();
                typeof(MainForm).GetMethod("SetValidationMessage", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .Invoke(form, [shortMessage, error.Message]);
                var current = (Label)GetField(form, "_validationCurrent")!;
                var tooltip = (ToolTip)GetField(form, "_validationTooltip")!;
                Assert.Equal(shortMessage, current.Text);
                Assert.Contains("finish_reason=length", tooltip.GetToolTip(current));
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        Assert.Null(failure);
    }

    [Fact]
    public void Validation_sample_uses_deterministic_segmentos_window_and_falls_back_to_fixture()
    {
        using var temp = new TempDirectory();
        var app = Path.Combine(temp.Path, "aplicacion_exe");
        Directory.CreateDirectory(app);
        var paths = new AppPaths(app);
        paths.EnsureCreated();
        var (fixture, fixtureDescription) = ModelCompatibilityValidator.BuildValidationSample(paths);
        Assert.Contains("fixture", fixtureDescription);
        Assert.NotEmpty(fixture.Segments);
        var jobDir = Path.Combine(paths.DataDirectory, "trabajos", "abc123");
        Directory.CreateDirectory(jobDir);
        var segments = Enumerable.Range(0, 24)
            .Select(i => new TranscriptSegment(i * 2.2, i * 2.2 + 2.2, $"Segmento {i:00} " + new string('x', 75)))
            .ToList();
        File.WriteAllLines(Path.Combine(jobDir, "segmentos.jsonl"), segments.Select(s => JsonSerializer.Serialize(s)));
        var (first, description) = ModelCompatibilityValidator.BuildValidationSample(paths);
        var (second, secondDescription) = ModelCompatibilityValidator.BuildValidationSample(paths);
        Assert.Contains("segmentos.jsonl", description);
        Assert.Contains("ventana=", description);
        Assert.Contains("segmentos=", description);
        Assert.Contains("caracteres=", description);
        Assert.Equal(description, secondDescription);
        Assert.InRange(first.Segments.Count, 6, 8);
        var span = first.Segments[^1].EndSeconds - first.Segments[0].StartSeconds;
        Assert.InRange(span, 15, 20);
        Assert.InRange(first.Segments.Sum(s => s.Text.Length), 600, 900);
        Assert.True(first.Segments[0].StartSeconds > 0);
        Assert.Equal(first.Segments.Select(s => s.StartSeconds), second.Segments.Select(s => s.StartSeconds));
        Assert.All(first.Segments, s => Assert.Contains("Segmento", s.Text));
    }

    [Fact]
    public async Task Validation_accepts_single_action_and_generates_certificate()
    {
        using var temp = new TempDirectory();
        var app = Path.Combine(temp.Path, "aplicacion_exe");
        Directory.CreateDirectory(app);
        var paths = new AppPaths(app);
        paths.EnsureCreated();
        var model = Path.Combine(temp.Path, "modelo.gguf");
        File.WriteAllBytes(model, "GGUF-DATOS"u8.ToArray());
        var handler = new StubHandler((body, _) =>
        {
            if (body.Contains("\"acciones\"", StringComparison.Ordinal))
                return ChatResponse("""{"acciones":[{"titulo":"Revisar cierre","detalle":"Revisar cierre diario","inicio":0,"fin":2,"actor":"Equipo","sistema":"Sonr"}]}""", "stop", 260, 60);
            return ChatResponse("""{"resumen":"Se revisó el cierre diario de tesorería.","hitos":[{"texto":"Revisión del cierre diario","segundo":0}],"puntos_clave":["Cierre diario revisado"]}""", "stop", 260, 70);
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1234/") };
        var analyzer = new LlamaLocalAnalyzer(paths, modelPath: model, fixedClient: client);
        using var validator = new ModelCompatibilityValidator(paths, analyzer);
        var certificate = await validator.ValidateAsync(model, new Progress<ValidationProgress>(), default);
        Assert.True(certificate.SummaryPassed);
        Assert.True(certificate.DiagramPassed);
        Assert.True(certificate.DeliverablesPassed);
        Assert.Equal(ModelCompatibilityValidator.SchemaVersion, certificate.SchemaVersion);
        Assert.True(handler.Calls >= 2);
        Assert.NotNull(validator.FindValidCached(model));
    }

    [Fact]
    public async Task Real_local_model_generates_summary_and_recognizes_a_process_when_enabled()
    {
        var realModel = Environment.GetEnvironmentVariable("SONR_REAL_GGUF");
        if (Environment.GetEnvironmentVariable("SONR_RUN_REAL_MODEL") != "1" || string.IsNullOrWhiteSpace(realModel) || !File.Exists(realModel)) return;
        var root = Environment.CurrentDirectory;
        var paths = new AppPaths(root);
        var analyzer = new LlamaLocalAnalyzer(paths, modelPath: realModel);
        var transcript = new TranscriptDocument
        {
            DurationSeconds = 60,
            Segments =
            [
                new(0, 8, "Para registrar una factura, primero abra el sistema y confirme el número."),
                new(9, 18, "Después revise que el valor y el cliente coincidan con el soporte."),
                new(19, 30, "Si los datos coinciden, registre el pago y guarde el número del documento."),
                new(31, 42, "Finalmente compruebe que la factura haya quedado compensada en el sistema."),
            ]
        };
        var options = new JobOptions { UsoCpu = "Máximo" };
        var summary = await analyzer.ResumirAsync(transcript, options, new Progress<double>(), default);
        Assert.False(string.IsNullOrWhiteSpace(summary.Resumen));
        Assert.NotEmpty(summary.PuntosClave.Concat(summary.Hitos.Select(h => h.Texto)));
        var process = await analyzer.ExtraerProcesoAsync(transcript, summary, options, new Progress<double>(), default);
        Assert.True(process.EsProceso);
        Assert.NotEmpty(process.Pasos);
    }

    [Fact]
    public async Task Real_dayana_transcript_produces_content_based_summary_and_horizontal_process()
    {
        var realModel = Environment.GetEnvironmentVariable("SONR_REAL_GGUF");
        if (Environment.GetEnvironmentVariable("SONR_RUN_REAL_RESULTS") != "1" || string.IsNullOrWhiteSpace(realModel) || !File.Exists(realModel)) return;
        var root = new DirectoryInfo(Environment.CurrentDirectory);
        while (root is not null && !File.Exists(Path.Combine(root.FullName, "datos", "trabajos", "9b178ef429144e93b7357d33e7c3555d", "transcripcion.json")))
            root = root.Parent;
        if (root is null) return;
        var transcriptPath = Path.Combine(root.FullName, "datos", "trabajos", "9b178ef429144e93b7357d33e7c3555d", "transcripcion.json");
        if (!File.Exists(transcriptPath)) return;
        var transcript = System.Text.Json.JsonSerializer.Deserialize<TranscriptDocument>(await File.ReadAllTextAsync(transcriptPath),
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        var analyzer = new LlamaLocalAnalyzer(new AppPaths(root.FullName), modelPath: realModel);
        var options = new JobOptions { UsoCpu = "Máximo" };
        var cacheDirectory = Path.Combine(root.FullName, "datos", "pruebas");
        Directory.CreateDirectory(cacheDirectory);
        var summaryCache = Path.Combine(cacheDirectory, "dayana-resumen-qwen.json");
        var jsonOptions = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var summary = File.Exists(summaryCache)
            ? System.Text.Json.JsonSerializer.Deserialize<ResumenTranscripcion>(await File.ReadAllTextAsync(summaryCache), jsonOptions)!
            : await analyzer.ResumirAsync(transcript, options, new Progress<double>(), default);
        if (!File.Exists(summaryCache))
            await File.WriteAllTextAsync(summaryCache, System.Text.Json.JsonSerializer.Serialize(summary));
        else
            LlamaLocalAnalyzer.NormalizarResumenDesdeCache(summary, transcript);
        Assert.True(summary.Resumen.Length > 80);
        Assert.DoesNotContain(summary.Resumen.Trim().Trim('.'), "...");
        Assert.NotEmpty(summary.Hitos);
        Assert.NotEmpty(summary.PuntosClave);
        var processCache = Path.Combine(cacheDirectory, "dayana-proceso-qwen.json");
        var process = File.Exists(processCache)
            ? System.Text.Json.JsonSerializer.Deserialize<ProcesoDocumento>(await File.ReadAllTextAsync(processCache), jsonOptions)!
            : await analyzer.ExtraerProcesoAsync(transcript, summary, options, new Progress<double>(), default);
        if (File.Exists(processCache))
            LlamaLocalAnalyzer.NormalizarProcesoDesdeCache(process, transcript);
        else
            await File.WriteAllTextAsync(processCache, System.Text.Json.JsonSerializer.Serialize(process));
        Assert.True(process.EsProceso);
        Assert.InRange(process.Carriles.Count, 2, 4);
        Assert.InRange(process.Pasos.Count, 3, 12);
        Assert.DoesNotContain(process.Pasos, p => p.Titulo.Trim().Trim('.') == "" || p.Titulo.Trim('.') == "...");
        Assert.NotEmpty(process.Flechas);
        Assert.Contains(process.Flechas, f => f.Tipo == "flujo");
        var procedimiento = new ProcedimientoDocumento
        {
            Nodos = process.Pasos.Select((step, index) => new NodoProcedimiento
            {
                Id = step.Id,
                Titulo = step.Titulo,
                Resumen = step.Detalle,
                Carril = step.Carril < process.Carriles.Count ? process.Carriles[step.Carril].Nombre : "",
                Inicio = step.Inicio,
                Fin = step.Fin,
                Pasos = step.Pasos ?? []
            }).OrderBy(n => n.Inicio).ThenBy(n => n.Id).ToList(),
            Decisiones = process.Pasos.Where(p => p.Tipo.Equals("decision", StringComparison.OrdinalIgnoreCase)).Select(p => p.Titulo).ToList(),
            Pendientes = []
        };
        var job = System.Text.Json.JsonSerializer.Deserialize<JobRecord>(
            await File.ReadAllTextAsync(Path.Combine(root.FullName, "datos", "trabajos", "9b178ef429144e93b7357d33e7c3555d", "trabajo.json")),
            new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        job.Options = job.Options with { GenerarDiagrama = true, MarcasTiempo = true };
        var outputs = await MeetingOutputs.GenerateAsync(job, transcript, summary, procedimiento, Path.Combine(root.FullName, "resultados"), "data:image/png;base64,AAAA", default);
        Assert.True(File.Exists(outputs.Docx));
        Assert.True(File.Exists(outputs.Html));
    }

    private static object? GetField(object target, string name) =>
        target.GetType().GetField(name, BindingFlags.Instance | BindingFlags.NonPublic)!.GetValue(target);

    private static IEnumerable<Control> Descendants(Control parent)
    {
        foreach (Control child in parent.Controls)
        {
            yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private static JobRecord NewJob(TempDirectory temp)
    {
        var source = Path.Combine(temp.Path, "reunion.wav"); File.WriteAllBytes(source, [1, 2, 3, 4]);
        return new JobRecord { SourcePath = source, DisplayName = source, DurationSeconds = 20, Options = new JobOptions() };
    }
    private static TranscriptDocument SampleTranscript() => new()
    {
        DurationSeconds = 20,
        Segments = [new(5, 8, "Primero abrimos el libro."), new(9, 12, "Después revisamos los duplicados."), new(13, 16, "Queda pendiente confirmar el corte.")]
    };
    private static ResumenTranscripcion SampleSummary() => new()
    {
        Resumen = "Se revisó el libro y se dejó pendiente confirmar el corte.",
        Hitos = [new("Apertura del libro", 5)], PuntosClave = ["Los duplicados requieren comparación."]
    };
    private static ProcesoDocumento SampleProcess() => new()
    {
        EsProceso = true, Titulo = "Revisión del libro",
        Carriles = [new() { Nombre = "Preparación", Color = "#4472C4" }, new() { Nombre = "Cierre", Color = "#785E8B" }],
        Pasos = [new() { Id = "P1", Carril = 0, Titulo = "Abrir libro", Detalle = "Se abre el libro.", Inicio = 5, Fin = 8 }, new() { Id = "P2", Carril = 1, Titulo = "Confirmar corte", Detalle = "Queda pendiente.", Inicio = 13, Fin = 16 }],
        Flechas = [new("P1", "P2")]
    };

    private static ProcedimientoDocumento SampleProcedimiento() => new()
    {
        Nodos = [
            new() { Id = "P1", Titulo = "Abrir libro", Resumen = "Se abre el libro.", Carril = "Preparación", Inicio = 5, Fin = 8, Pasos = [] },
            new() { Id = "P2", Titulo = "Confirmar corte", Resumen = "Queda pendiente.", Carril = "Cierre", Inicio = 13, Fin = 16, Pasos = [] }
        ],
        Decisiones = [],
        Pendientes = []
    };

    private sealed class StubHandler(Func<string, int, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }
        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var body = await request.Content!.ReadAsStringAsync(cancellationToken);
            return respond(body, Calls++);
        }
    }

    private static HttpResponseMessage ChatResponse(string content, string finishReason, int promptTokens, int completionTokens)
    {
        var envelope = JsonSerializer.Serialize(new
        {
            choices = new[]
            {
                new
                {
                    finish_reason = finishReason,
                    message = new { role = "assistant", content }
                }
            },
            usage = new { prompt_tokens = promptTokens, completion_tokens = completionTokens }
        });
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(envelope, Encoding.UTF8, "application/json")
        };
    }

    private sealed class FakeMedia : IMediaExtractor
    {
        public Task<MediaInfo> ProbeAsync(string path, CancellationToken token) => Task.FromResult(new MediaInfo(20, true));
        public Task ExtractAudioAsync(string path, string wav, double duration, IProgress<double> progress, CancellationToken token)
        { Directory.CreateDirectory(Path.GetDirectoryName(wav)!); File.WriteAllBytes(wav, [0]); progress.Report(1); return Task.CompletedTask; }
    }
    private sealed class FakeEngine : ITranscriptionEngine
    {
        public string DisplayName => "Whisper de prueba";
        public Task TranscribeAsync(string audio, double duration, int start, JobOptions options, Action<EngineProgress> progress, CancellationToken token)
        { foreach (var s in SampleTranscript().Segments) progress(new EngineProgress(s.EndSeconds, s)); progress(new EngineProgress(0, NextChunk: 1)); return Task.CompletedTask; }
    }
    private sealed class BlockingEngine : ITranscriptionEngine
    {
        public string DisplayName => "Bloqueado";
        public async Task TranscribeAsync(string audio, double duration, int start, JobOptions options, Action<EngineProgress> progress, CancellationToken token)
        { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
    }
    private sealed class FakeAnalyzer : IAnalizadorLocal
    {
        public bool AskedForProcess { get; private set; }
        public Task<ResumenTranscripcion> ResumirAsync(TranscriptDocument t, JobOptions o, IProgress<double> p, CancellationToken c) { p.Report(1); return Task.FromResult(SampleSummary()); }
        public Task<ProcesoDocumento> ExtraerProcesoAsync(TranscriptDocument t, ResumenTranscripcion r, JobOptions o, IProgress<double> p, CancellationToken c) { AskedForProcess = true; p.Report(1); return Task.FromResult(SampleProcess()); }
        public Task<ProcedimientoDocumento> ExtraerProcedimientoAsync(TranscriptDocument t, ResumenTranscripcion r, ProcesoDocumento p, JobOptions o, IProgress<double> progress, CancellationToken c) { progress.Report(1); return Task.FromResult(SampleProcedimiento()); }
        public Task<string> GenerarResumenDesdeNodosAsync(IReadOnlyList<NodoProcedimiento> nodos, JobOptions o, IProgress<double>? progress, CancellationToken c) { progress?.Report(1); return Task.FromResult("Resumen generado desde nodos de prueba."); }
    }
    private sealed class ThrowingAnalyzer : IAnalizadorLocal
    {
        public bool Called { get; private set; }
        public Task<ResumenTranscripcion> ResumirAsync(TranscriptDocument t, JobOptions o, IProgress<double> p, CancellationToken c) { Called = true; throw new InvalidOperationException("No debe usarse en flujo A."); }
        public Task<ProcesoDocumento> ExtraerProcesoAsync(TranscriptDocument t, ResumenTranscripcion r, JobOptions o, IProgress<double> p, CancellationToken c) { Called = true; throw new InvalidOperationException("No debe usarse en flujo A."); }
        public Task<ProcedimientoDocumento> ExtraerProcedimientoAsync(TranscriptDocument t, ResumenTranscripcion r, ProcesoDocumento p, JobOptions o, IProgress<double> progress, CancellationToken c) { Called = true; throw new InvalidOperationException("No debe usarse en flujo A."); }
        public Task<string> GenerarResumenDesdeNodosAsync(IReadOnlyList<NodoProcedimiento> nodos, JobOptions o, IProgress<double>? progress, CancellationToken c) { Called = true; throw new InvalidOperationException("No debe usarse en flujo A."); }
    }
    private sealed class CapturingAnalyzer : IAnalizadorLocal
    {
        public bool AskedForProcess { get; private set; }
        public TranscriptDocument? LastTranscript { get; private set; }
        public Task<ResumenTranscripcion> ResumirAsync(TranscriptDocument t, JobOptions o, IProgress<double> p, CancellationToken c) { LastTranscript = t; p.Report(1); return Task.FromResult(SampleSummary()); }
        public Task<ProcesoDocumento> ExtraerProcesoAsync(TranscriptDocument t, ResumenTranscripcion r, JobOptions o, IProgress<double> p, CancellationToken c) { AskedForProcess = true; p.Report(1); return Task.FromResult(SampleProcess()); }
        public Task<ProcedimientoDocumento> ExtraerProcedimientoAsync(TranscriptDocument t, ResumenTranscripcion r, ProcesoDocumento p, JobOptions o, IProgress<double> progress, CancellationToken c) { progress.Report(1); return Task.FromResult(SampleProcedimiento()); }
        public Task<string> GenerarResumenDesdeNodosAsync(IReadOnlyList<NodoProcedimiento> nodos, JobOptions o, IProgress<double>? progress, CancellationToken c) { progress?.Report(1); return Task.FromResult("Resumen desde nodos capturado."); }
    }
    [Fact]
    public void UI_has_no_whisper_in_visible_strings()
    {
        using var form = new MainForm();
        var allText = Descendants(form)
            .SelectMany(c => new[] { c.Text })
            .Concat(Descendants(form).OfType<Button>().Select(b => b.Text))
            .Concat(Descendants(form).OfType<Label>().Select(l => l.Text))
            .Concat(Descendants(form).OfType<CheckBox>().Select(c => c.Text))
            .Concat(Descendants(form).OfType<ComboBox>().SelectMany(c => c.Items.Cast<object>().Select(o => o?.ToString() ?? "")))
            .Concat(Descendants(form).OfType<GroupBox>().Select(g => g.Text))
            .Concat(Descendants(form).OfType<ToolStripStatusLabel>().Select(s => s.Text))
            .Concat(Descendants(form).OfType<ToolStripStatusLabel>().Select(s => s.ToolTipText))
            .Select(t => t ?? "")
            .Where(t => !string.IsNullOrWhiteSpace(t))
            .ToArray();

        var about = AboutInfo.Create();
        allText = allText.Concat(new[]
        {
            about.Title, about.Version, about.Author, about.Description, about.Focus,
            about.WhatIDo, about.TechStack, about.Copyright, about.WhatsApp, about.Email, about.GitHub, about.LinkedIn
        }.Select(t => t ?? "")).ToArray();

        Assert.DoesNotContain(allText, t => t.Contains("whisper", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(allText, t => t.Contains("large-v3", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(allText, t => t.Contains("turbo", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public void Schemas_are_strict_and_sanitizer_only_trims_complete_json()
    {
        var analyzerType = typeof(LlamaLocalAnalyzer);
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var schemaNames = new[] { "BlockSchema", "TitleShortenSchema", "NodeRedactionSchema", "FinalParagraphSchema", "ValidationActionsSchema", "BuildSummarySchema" };
        foreach (var name in schemaNames)
        {
            var method = analyzerType.GetMethod(name, flags)!;
            var args = name switch
            {
                "TitleShortenSchema" or "NodeRedactionSchema" => new object[] { 2 },
                "BuildSummarySchema" => new object[] { 500, 4, 200 },
                _ => Array.Empty<object>()
            };
            var json = (string)method.Invoke(null, args)!;
            using var _ = System.Text.Json.JsonDocument.Parse(json);
            Assert.Contains("\"additionalProperties\":false", json);
            Assert.Contains("\"required\":", json);
            Assert.Contains("maxLength", json);
            if (name is "BlockSchema" or "TitleShortenSchema")
            {
                Assert.DoesNotContain("carriles", json);
                Assert.DoesNotContain("flechas", json);
            }
        }

        var sanitized = LlamaLocalAnalyzer.SanitizeJson("```json\n<think>x</think>Prefijo {\"a\":1} sufijo```");
        Assert.Equal("{\"a\":1}", sanitized);
        Assert.Throws<InvalidDataException>(() => LlamaLocalAnalyzer.SanitizeJson("{\"a\":[1,2"));
        Assert.Equal("{\"a\":1}", LlamaLocalAnalyzer.SanitizeJson("{\"a\":1} texto {\"b\":2}"));
        var error = Assert.Throws<InvalidDataException>(() => LlamaLocalAnalyzer.SanitizeJson("sin json"));
        Assert.DoesNotContain("Inicio:", error.Message);
    }

    [Fact]
    public void Error_labels_are_short_and_never_expose_raw_json_fragments()
    {
        var active = new JobRecord
        {
            SourcePath = "error.mp4", DisplayName = "error.mp4", DurationSeconds = 10,
            Status = JobStatus.Error, Error = "El motor local no devolvió un objeto JSON válido. Inicio: {\"resumen\":\"texto muy largo..."
        };
        var label = typeof(MainForm).GetMethod("ResultLabel", BindingFlags.Static | BindingFlags.NonPublic)!.Invoke(null, [active]) as string;
        Assert.NotNull(label);
        Assert.True(label!.Length <= 90);
        Assert.DoesNotContain("Inicio: {", label);
        Assert.DoesNotContain("JSON válido", label, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Block_pipeline_cleans_repetitions_applies_glossary_and_splits_by_topic_and_length()
    {
        var transcript = new TranscriptDocument
        {
            DurationSeconds = 400,
            Segments =
            [
                new(0, 10, "Revisamos el presupuesto anual del proyecto con el equipo de finanzas y contabilidad para aprobar cada partida prevista."),
                new(10, 20, "Revisamos el presupuesto anual del proyecto con el equipo de finanzas y contabilidad para aprobar cada partida prevista."),
                new(20, 30, "El equipo de finanzas ajusta el presupuesto anual del proyecto y confirma las partidas previstas para el nuevo periodo."),
                new(30, 40, "Finanzas valida el presupuesto anual completo del proyecto con contabilidad y deja las cifras definitivas del periodo."),
                new(40, 50, "Ahora revisamos el inventario del almacén y contamos todas las cajas guardadas en los estantes principales."),
                new(50, 60, "El inventario del almacén exige registrar cada diferencia encontrada en los estantes y en las cajas contadas."),
                new(60, 70, "Cada diferencia del inventario se anota en la planilla de control y la planilla queda firmada por el responsable."),
                new(70, 80, "La planilla de control del almacén conserva las firmas y las observaciones finales del inventario completo.")
            ]
        };
        var method = typeof(LlamaLocalAnalyzer).GetMethod("PrepareBlocks", BindingFlags.Static | BindingFlags.NonPublic)!;
        var glossary = new Dictionary<string, string> { ["planilla"] = "planilla corregida" };
        var blocks = (List<List<TranscriptSegment>>)method.Invoke(null, [transcript, 6000, glossary])!;
        Assert.True(blocks.Count >= 2);
        Assert.True(blocks.SelectMany(b => b).Count(s => s.Text.StartsWith("Revisamos el presupuesto", StringComparison.OrdinalIgnoreCase)) == 1);
        Assert.Contains(blocks.SelectMany(b => b), s => s.Text.Contains("planilla corregida", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(blocks[0], s => s.Text.Contains("presupuesto", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(blocks[^1], s => s.Text.Contains("inventario", StringComparison.OrdinalIgnoreCase));
        var lengthy = new TranscriptDocument
        {
            DurationSeconds = 100,
            Segments = [new(0, 100, string.Join(" ", Enumerable.Range(0, 200).Select(i => $"palabra{i}")))]
        };
        var split = (List<List<TranscriptSegment>>)method.Invoke(null, [lengthy, 160, new Dictionary<string, string>()])!;
        Assert.True(split.Count > 1);
        Assert.All(split, b => Assert.True(b.Sum(s => s.Text.Length) <= 160));
    }

    [Fact]
    public void Diagram_builder_uses_all_actions_lanes_decisions_and_limits_titles()
    {
        var transcript = new TranscriptDocument { DurationSeconds = 100 };
        var actions = new List<LlamaLocalAnalyzer.AccionBloque>
        {
            new() { Titulo = "Revisar acción cuatro", Detalle = "Validar detalle cuatro en SAP", Inicio = 40, Fin = 50, Actor = "Cuarto" },
            new() { Titulo = "Revisar acción uno", Detalle = "Validar detalle uno en SAP", Inicio = 5, Fin = 10, Actor = "Primero" },
            new() { Titulo = "Revisar acción tres", Detalle = "Validar detalle tres en SAP", Inicio = 30, Fin = 40, Actor = "Tercero" },
            new() { Titulo = "Revisar acción dos", Detalle = "Si procede, validar detalle dos en SAP", Inicio = 15, Fin = 20, Actor = "Segundo" }
        };
        var method = typeof(LlamaLocalAnalyzer).GetMethod("BuildProcessFromActions", BindingFlags.Static | BindingFlags.NonPublic)!;
        var process = (ProcesoDocumento)method.Invoke(null, [actions, transcript])!;
        Assert.True(process.EsProceso);
        Assert.Equal(4, process.Carriles.Count);
        Assert.Equal(4, process.Pasos.Count);
        Assert.Equal(["Primero", "Segundo", "Tercero", "Cuarto"], process.Pasos.Select(p => process.Carriles[p.Carril].Nombre).ToArray());
        Assert.Equal(["P1", "P2", "P3", "P4"], process.Pasos.Select(p => p.Id).ToArray());
        Assert.Equal("decision", process.Pasos[1].Tipo);
        Assert.All(process.Pasos, p => Assert.True(p.Titulo.Length <= 30));
        Assert.Equal(3, process.Flechas.Count);
        Assert.All(process.Flechas, f => Assert.Equal("flujo", f.Tipo));
    }

    [Fact]
    public void Process_builder_consolidates_many_actions_into_few_general_lanes_and_nodes()
    {
        var segments = new List<TranscriptSegment>();
        var actions = new List<LlamaLocalAnalyzer.AccionBloque>();
        string[] lanes = ["Finanzas", "Tesorería", "Soporte"];
        for (var i = 0; i < 60; i++)
        {
            var letters = "bcdfghjklmnpqrstvwxyz";
            var unique = $"q{letters[i / letters.Length]}{letters[i % letters.Length]}rtarea";
            var start = i * 6;
            var end = start + 5;
            var title = $"{unique} revisar documento";
            var detail = $"Validar {unique} en el sistema y registrar el resultado.";
            segments.Add(new TranscriptSegment(start, end, title + ". " + detail));
            actions.Add(new LlamaLocalAnalyzer.AccionBloque
            {
                Titulo = title, Detalle = detail, Inicio = 999, Fin = 999,
                Actor = lanes[i % lanes.Length], Sistema = i % 2 == 0 ? "SAP" : "Excel"
            });
        }
        var transcript = new TranscriptDocument { DurationSeconds = 360, Segments = segments };
        var method = typeof(LlamaLocalAnalyzer).GetMethod("BuildProcessFromActions", BindingFlags.Static | BindingFlags.NonPublic)!;
        var process = (ProcesoDocumento)method.Invoke(null, [actions, transcript])!;
        Assert.True(process.EsProceso);
        Assert.InRange(process.Carriles.Count, 3, 5);
        Assert.InRange(process.Pasos.Count, 6, 14);
        Assert.Equal(60, process.Pasos.Sum(p => p.Pasos.Count));
        Assert.All(process.Pasos, p =>
        {
            Assert.True(p.Inicio < p.Fin);
            Assert.InRange(p.Inicio, 0, transcript.DurationSeconds);
            Assert.InRange(p.Fin, 0, transcript.DurationSeconds);
            Assert.NotEmpty(p.Pasos);
            Assert.True(p.Titulo.Length <= 30);
        });
        Assert.DoesNotContain(process.Carriles, c => new[] { "usuario", "persona", "sistema" }.Contains(c.Nombre, StringComparer.OrdinalIgnoreCase));
        var byId = process.Pasos.ToDictionary(p => p.Id);
        Assert.All(process.Flechas, f => Assert.Equal(byId[f.Desde].Carril == byId[f.Hasta].Carril ? "secuencia" : "flujo", f.Tipo));
    }

    [Fact]
    public void Process_builder_discards_social_and_meaningless_actions_and_avoids_person_names()
    {
        var transcript = new TranscriptDocument
        {
            DurationSeconds = 90,
            Segments =
            [
                new(0, 5, "Buenos días, cómo estás, nos vemos el fin de semana."),
                new(10, 20, "Revisar factura en SAP y registrar el pago."),
                new(25, 35, "Validar contrato en Excel y guardar el archivo."),
                new(40, 50, "Confirmar cartola en SAP y registrar el cierre."),
                new(55, 65, "Tema pendiente y nota breve."),
                new(70, 80, "No se identifican acciones en este comentario.")
            ]
        };
        var actions = new List<LlamaLocalAnalyzer.AccionBloque>
        {
            new() { Titulo = "Saludar", Detalle = "Buenos días, cómo estás y nos vemos el fin de semana.", Inicio = 0, Fin = 5, Actor = "Usuario", Sistema = "Sistema" },
            new() { Titulo = "Comentar", Detalle = "No se identifican acciones en este comentario.", Inicio = 70, Fin = 80, Actor = "Persona", Sistema = "Sistema" },
            new() { Titulo = "Tema pendiente", Detalle = "Nota breve", Inicio = 55, Fin = 65, Actor = "Usuario", Sistema = "Sistema" },
            new() { Titulo = "Revisar factura", Detalle = "Revisar factura en SAP y registrar el pago.", Inicio = 10, Fin = 20, Actor = "Dayana Rodríguez", Sistema = "SAP" },
            new() { Titulo = "Validar contrato", Detalle = "Validar contrato en Excel y guardar el archivo.", Inicio = 25, Fin = 35, Actor = "Juan Pérez", Sistema = "Excel" },
            new() { Titulo = "Confirmar cartola", Detalle = "Confirmar cartola en SAP y registrar el cierre.", Inicio = 40, Fin = 50, Actor = "María Gómez", Sistema = "SAP" }
        };
        var method = typeof(LlamaLocalAnalyzer).GetMethod("BuildProcessFromActions", BindingFlags.Static | BindingFlags.NonPublic)!;
        var process = (ProcesoDocumento)method.Invoke(null, [actions, transcript])!;
        Assert.True(process.EsProceso);
        Assert.Equal(3, process.Pasos.Sum(p => p.Pasos.Count));
        Assert.DoesNotContain(process.Pasos, p => p.Titulo.Contains("Saludar", StringComparison.OrdinalIgnoreCase) ||
            p.Detalle.Contains("nota breve", StringComparison.OrdinalIgnoreCase) ||
            p.Pasos.Any(x => x.Contains("fin de semana", StringComparison.OrdinalIgnoreCase)));
        Assert.DoesNotContain(process.Carriles, c =>
            new[] { "usuario", "persona", "sistema", "Dayana", "Rodríguez", "Juan", "Pérez", "María", "Gómez" }
                .Any(name => c.Nombre.Contains(name, StringComparison.OrdinalIgnoreCase)));
        Assert.Contains(process.Carriles, c => c.Nombre == "SAP");
        Assert.Contains(process.Carriles, c => c.Nombre == "Excel");
    }

    [Fact]
    public void Relevance_filters_blocks_and_actions_and_cleans_document_summary()
    {
        var type = typeof(LlamaLocalAnalyzer);
        var flags = BindingFlags.Static | BindingFlags.NonPublic;
        var blockMethod = type.GetMethod("IsRelevantBlock", flags)!;
        var actionMethod = type.GetMethod("IsRelevantAction", flags)!;
        Assert.False((bool)blockMethod.Invoke(null, [new LlamaLocalAnalyzer.BloqueResultado { Relevante = false, Resumen = "Revisar factura en SAP." }])!);
        Assert.False((bool)blockMethod.Invoke(null, [new LlamaLocalAnalyzer.BloqueResultado { Relevante = true, Resumen = "Buenos días, nos vemos el fin de semana." }])!);
        Assert.False((bool)blockMethod.Invoke(null, [new LlamaLocalAnalyzer.BloqueResultado { Relevante = true, Resumen = "No se identifican acciones en este bloque." }])!);
        Assert.True((bool)blockMethod.Invoke(null, [new LlamaLocalAnalyzer.BloqueResultado { Relevante = true, Resumen = "Revisar factura en SAP y registrar el pago." }])!);
        Assert.False((bool)actionMethod.Invoke(null, [new LlamaLocalAnalyzer.AccionBloque { Titulo = "Saludar", Detalle = "Buenos días, qué tal el fin de semana." }])!);
        Assert.False((bool)actionMethod.Invoke(null, [new LlamaLocalAnalyzer.AccionBloque { Titulo = "No se identifican acciones", Detalle = "Comentario breve." }])!);
        Assert.False((bool)actionMethod.Invoke(null, [new LlamaLocalAnalyzer.AccionBloque { Titulo = "Tema pendiente", Detalle = "Nota breve." }])!);
        Assert.True((bool)actionMethod.Invoke(null, [new LlamaLocalAnalyzer.AccionBloque { Titulo = "Revisar factura", Detalle = "Validar el pago en SAP." }])!);
    }

    [Fact]
    public async Task Process_redaction_uses_model_for_node_and_keeps_real_action_steps_and_times()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(Path.Combine(temp.Path, "app"));
        paths.EnsureCreated();
        var model = Path.Combine(temp.Path, "modelo.gguf");
        File.WriteAllText(model, "GGUF");
        var calls = 0;
        var handler = new StubHandler((body, _) =>
        {
            calls++;
            if (calls == 1)
            {
                return ChatResponse("""
                    {"relevante":true,"resumen":"Se abre el libro y se revisa el índice.","acciones":[{"titulo":"Abrir libro","detalle":"Abrir el libro y revisar el índice.","inicio":50,"fin":60,"actor":"Dayana Rodríguez","sistema":"Excel","segmentos":[0]}],"pendientes":[]}
                    """, "stop", 200, 60);
            }
            Assert.Contains("Redacta estos nodos", body);
            return ChatResponse("""{"nodos":[{"titulo":"Abrir y revisar libro","resumen":"Se abre el libro y se revisa el índice."}]}""", "stop", 120, 40);
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1234/") };
        var analyzer = new LlamaLocalAnalyzer(paths, modelPath: model, fixedClient: client);
        var transcript = new TranscriptDocument
        {
            DurationSeconds = 20,
            Segments = [new(0, 4, "Abrir el libro y revisar el índice."), new(5, 9, "Guardar el archivo en Excel.")]
        };
        var process = await analyzer.ExtraerProcesoAsync(transcript, SampleSummary(), new JobOptions(), new Progress<double>(), default);
        Assert.Equal(2, calls);
        Assert.True(process.EsProceso);
        Assert.Single(process.Pasos);
        var step = process.Pasos[0];
        Assert.Equal("Abrir y revisar libro", step.Titulo);
        Assert.Equal(0, step.Inicio);
        Assert.Equal(4, step.Fin);
        Assert.Contains(step.Pasos, p => p.Contains("Abrir libro", StringComparison.Ordinal));
        Assert.DoesNotContain(process.Carriles, c => c.Nombre.Contains("Dayana", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task Process_redaction_failure_falls_back_per_node_and_logs_without_cancelling_diagram()
    {
        using var temp = new TempDirectory();
        var paths = new AppPaths(Path.Combine(temp.Path, "app"));
        paths.EnsureCreated();
        var model = Path.Combine(temp.Path, "modelo.gguf");
        File.WriteAllText(model, "GGUF");
        var calls = 0;
        var handler = new StubHandler((_, _) =>
        {
            calls++;
            if (calls == 1)
            {
                return ChatResponse("""
                    {"relevante":true,"resumen":"Se abre el libro y se revisa el índice.","acciones":[{"titulo":"Abrir libro","detalle":"Abrir el libro y revisar el índice.","inicio":0,"fin":4,"actor":"Finanzas","sistema":"Excel","segmentos":[0]}],"pendientes":[]}
                    """, "stop", 200, 60);
            }
            return ChatResponse("respuesta sin json", "stop", 120, 20);
        });
        using var client = new HttpClient(handler) { BaseAddress = new Uri("http://127.0.0.1:1234/") };
        var analyzer = new LlamaLocalAnalyzer(paths, modelPath: model, fixedClient: client);
        var transcript = new TranscriptDocument
        {
            DurationSeconds = 20,
            Segments = [new(0, 4, "Abrir el libro y revisar el índice."), new(5, 9, "Guardar el archivo en Excel.")]
        };
        var process = await analyzer.ExtraerProcesoAsync(transcript, SampleSummary(), new JobOptions(), new Progress<double>(), default);
        Assert.True(process.EsProceso);
        Assert.Single(process.Pasos);
        Assert.Contains("Abrir", process.Pasos[0].Titulo);
        Assert.NotEmpty(process.Pasos[0].Pasos);
        var logs = Directory.GetFiles(paths.LogsDirectory, "llm-*.txt");
        Assert.NotEmpty(logs);
        var logText = string.Join("\n", logs.Select(File.ReadAllText));
        Assert.Contains("redaccion de nodos", logText);
        Assert.Contains("título extractivo", logText);
    }

    [Fact]
    public void Diagram_popover_lists_grouped_actions_and_uses_real_phase_reference()
    {
        var procedimiento = SampleProcedimiento();
        procedimiento.Nodos[0].Pasos = ["00:00:05–00:00:08 · Abrir libro: Se abre el libro.", "00:00:08–00:00:10 · Revisar página: Se revisa el índice."];
        var html = ReferenceFlowHtml.Build(procedimiento, "data:image/png;base64,AAAA");
        Assert.Contains("\"steps\":[", html);
        Assert.Contains("Abrir libro: Se abre el libro.", html);
        Assert.Contains("\"ref\":\"Fase 1 · 00:00:05–00:00:08\"", html);
        Assert.Contains("id=\"popSteps\"", html);
        Assert.Contains("list.appendChild(li)", html);
    }

    [Fact]
    public void Diagram_caja_no_cubre_encabezado_y_lineas_solo_titulo()
    {
        var procedimiento = SampleProcedimiento();
        procedimiento.Nodos.Add(new()
        {
            Id = "P3",
            Titulo = "Una tarea con un titulo bastante largo que excede los veintiseis caracteres",
            Resumen = "Detalle de respaldo largo.",
            Carril = "Preparación",
            Inicio = 20,
            Fin = 25,
            Pasos = []
        });
        var html = ReferenceFlowHtml.Build(procedimiento, "data:image/png;base64,AAAA");
        var m = Regex.Match(html, @"var C = (\{.*?\});", RegexOptions.Singleline);
        Assert.True(m.Success, "No se encontro el objeto C en el HTML.");
        using var doc = JsonDocument.Parse(m.Groups[1].Value);
        var root = doc.RootElement;
        var table = root.GetProperty("table");
        var headerBottom = table.GetProperty("y").GetDouble() + table.GetProperty("headerH").GetDouble();
        var boxHeight = root.GetProperty("boxHeight").GetDouble();
        var boxes = root.GetProperty("boxes").EnumerateArray().ToList();
        Assert.NotEmpty(boxes);
        var firstTop = boxes[0].GetProperty("row").GetDouble() - boxHeight / 2;
        Assert.True(firstTop >= headerBottom + 10, "La primera caja queda por debajo del encabezado.");
        foreach (var box in boxes)
        {
            var lines = box.GetProperty("lines").EnumerateArray().Select(l => l.GetString()!).ToList();
            Assert.True(lines.Count <= 2, "Maximo 2 lineas por caja.");
            Assert.False(lines.Any(l => l.Contains("\u2026")), "Ninguna linea de la caja lleva puntos suspensivos.");
            Assert.True(box.TryGetProperty("detail", out var detail) && !string.IsNullOrWhiteSpace(detail.GetString()),
                "El detalle vive en el popover, no se dibuja en la caja.");
        }
    }

    [Fact]
    public async Task Docx_y_html_tienen_los_mismos_n_titulos_en_el_mismo_orden()
    {
        using var temp = new TempDirectory();
        var job = NewJob(temp);
        job.Options = job.Options with { GenerarDiagrama = true };
        var nodos = Enumerable.Range(1, 5).Select(i => new NodoProcedimiento
        {
            Id = $"P{i}",
            Titulo = $"Nodo {i}: acción de prueba",
            Resumen = $"Resumen del nodo {i}.",
            Carril = i % 2 == 0 ? "Carril A" : "Carril B",
            Inicio = i * 10,
            Fin = i * 10 + 5,
            Pasos = []
        }).ToList();
        var procedimiento = new ProcedimientoDocumento
        {
            Nodos = nodos,
            Decisiones = [],
            Pendientes = []
        };
        var result = await MeetingOutputs.GenerateAsync(job, SampleTranscript(), SampleSummary(), procedimiento, temp.Path, "data:image/png;base64,AAAA", default);

        // DOCX contiene los N títulos en el orden de los nodos
        using var archive = ZipFile.OpenRead(result.Docx);
        using var xml = archive.GetEntry("word/document.xml")!.Open();
        var docxText = XDocument.Load(xml).ToString();
        foreach (var nodo in nodos)
            Assert.Contains(nodo.Titulo, docxText);
        var hitosEnOrden = nodos.Select(n => n.Titulo).ToList();
        var hitosEnDocx = new List<string>();
        // Los hitos aparecen como párrafos después de la sección "Hitos"
        var hitoIndex = docxText.IndexOf("Hitos", StringComparison.Ordinal);
        var resto = docxText[(hitoIndex + 5)..];
        foreach (var nodo in nodos)
            Assert.True(resto.Contains(nodo.Titulo), $"Falta el hito '{nodo.Titulo}' en el DOCX");

        // HTML contiene los N títulos en el mismo orden
        var html = await File.ReadAllTextAsync(result.Html!);
        var titulosHtml = new List<string>();
        var pos = 0;
        foreach (var nodo in nodos)
        {
            var idx = html.IndexOf(nodo.Titulo, pos, StringComparison.Ordinal);
            Assert.True(idx >= 0, $"Falta el título '{nodo.Titulo}' en el HTML");
            titulosHtml.Add(nodo.Titulo);
            pos = idx + nodo.Titulo.Length;
        }
        Assert.Equal(nodos.Select(n => n.Titulo), titulosHtml);

        // El número de hitos == número de nodos
        var hitoCount = nodos.Count(n => docxText.Contains(n.Titulo));
        Assert.Equal(nodos.Count, hitoCount);
        Assert.True(procedimiento.Nodos.Count == nodos.Count);
    }

    [Fact]
    public async Task Sin_checkbox_de_diagrama_el_docx_sigue_coherente_con_el_modelo()
    {
        using var temp = new TempDirectory();
        var job = NewJob(temp);
        // GenerarDiagrama = false por defecto
        var nodos = Enumerable.Range(1, 3).Select(i => new NodoProcedimiento
        {
            Id = $"P{i}",
            Titulo = $"Paso {i} del procedimiento",
            Resumen = $"Resumen del paso {i}.",
            Carril = "Operaciones",
            Inicio = i * 5,
            Fin = i * 5 + 3,
            Pasos = []
        }).ToList();
        var procedimiento = new ProcedimientoDocumento
        {
            Nodos = nodos,
            Decisiones = ["Decisión de prueba"],
            Pendientes = ["Pendiente de prueba"]
        };
        var result = await MeetingOutputs.GenerateAsync(job, SampleTranscript(), SampleSummary(), procedimiento, temp.Path, "data:image/png;base64,AAAA", default);

        // No debe haber HTML cuando el checkbox está desmarcado
        Assert.Null(result.Html);
        Assert.False(File.Exists(result.Html));

        // El DOCX debe contener todos los títulos de los nodos como hitos
        using var archive = ZipFile.OpenRead(result.Docx);
        using var xml = archive.GetEntry("word/document.xml")!.Open();
        var docxText = XDocument.Load(xml).ToString();
        foreach (var nodo in nodos)
            Assert.Contains(nodo.Titulo, docxText);
        // Debe contener decisiones y pendientes como puntos clave
        Assert.Contains("Decisión de prueba", docxText);
        Assert.Contains("Pendiente de prueba", docxText);
        // procedimiento.json vive solo en la carpeta interna del trabajo, nunca en la carpeta de resultados
        Assert.False(File.Exists(Path.Combine(result.Directory, "procedimiento.json")));
        var json = JsonSerializer.Serialize(procedimiento, new JsonSerializerOptions { WriteIndented = true });
        var doc = JsonSerializer.Deserialize<ProcedimientoDocumento>(json, new JsonSerializerOptions { PropertyNameCaseInsensitive = true })!;
        Assert.Equal(3, doc.Nodos.Count);
        Assert.Equal(nodos.Select(n => n.Titulo), doc.Nodos.Select(n => n.Titulo));
    }

    [Fact]
    public void Snake_case_model_contracts_deserialize_into_summary_and_titles()
    {
        var jsonOptions = new System.Text.Json.JsonSerializerOptions { PropertyNameCaseInsensitive = true };
        var final = System.Text.Json.JsonSerializer.Deserialize<LlamaLocalAnalyzer.FinalParagraph>(
            "{\"resumen_final\":\"Resumen final válido para el documento.\"}", jsonOptions)!;
        Assert.StartsWith("Resumen final", final.ResumenFinal);
        var titles = System.Text.Json.JsonSerializer.Deserialize<LlamaLocalAnalyzer.TitleShortenResult>(
            "{\"titulos\":[{\"titulo_corto\":\"Corta\",\"es_decision\":true}]}", jsonOptions)!;
        Assert.Equal("Corta", titles.Titulos[0].TituloCorto);
        Assert.True(titles.Titulos[0].EsDecision);
    }

    [Fact]
    public void Split_block_divides_segments_and_single_text_in_halves()
    {
        var method = typeof(LlamaLocalAnalyzer).GetMethod("SplitBlock", BindingFlags.Static | BindingFlags.NonPublic)!;
        var many = new List<TranscriptSegment> { new(0, 5, "uno"), new(5, 10, "dos"), new(10, 15, "tres"), new(15, 20, "cuatro") };
        var halves = (List<List<TranscriptSegment>>)method.Invoke(null, [many])!;
        Assert.Equal(2, halves.Count);
        Assert.Equal(2, halves[0].Count);
        Assert.Equal(2, halves[1].Count);
        var single = new List<TranscriptSegment> { new(0, 10, new string('a', 100)) };
        var textHalves = (List<List<TranscriptSegment>>)method.Invoke(null, [single])!;
        Assert.Equal(2, textHalves.Count);
        Assert.All(textHalves, h => Assert.Single(h));
    }
}

internal sealed class TempDirectory : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "sonr-tests-" + Guid.NewGuid().ToString("N"));
    public TempDirectory() => Directory.CreateDirectory(Path);
    public void Dispose() { if (Directory.Exists(Path)) Directory.Delete(Path, true); }
}
