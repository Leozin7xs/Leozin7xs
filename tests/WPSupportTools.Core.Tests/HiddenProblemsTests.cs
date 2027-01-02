using System.Text.Json.Nodes;
using WPSupportTools.Core.Execution;
using WPSupportTools.Core.Modules.Printing;
using WPSupportTools.Core.Modules.Printing.Correction;
using WPSupportTools.Core.Modules.Printing.Labels;
using WPSupportTools.Core.Modules.Unilab;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Tests;

/// <summary>Casos em que tudo parecia certo e nada imprimia (revisão da v0.9.15).</summary>
public sealed class HiddenProblemsTests : IDisposable
{
    private const string A4 = "Brother DCP-T830DW Printer";
    private const string Zebra = "ZDesigner ZD230-203dpi ZPL";
    private readonly FakePlatform _fake = new();

    public void Dispose() => _fake.Dispose();

    // ---------- Registro do UniLab ----------

    private static readonly DateTime Now = new(2026, 12, 30, 17, 40, 0);
    private const string Connected = "[2026-12-30 17:38:00.100] [info]  [tsprint] CONECTADO — monitorando impressoes em http://x (codAdm 01451, usuario y, consulta a cada 2s)";
    private const string PollFailed = "[2026-12-30 17:38:18.357] [warn]  [tsprint] poll failed TypeError: fetch failed\n    at x (y:1:2)";

    private static string Lost(int times) => $"{PollFailed}\n[2026-12-30 17:38:18.358] [warn]  [tsprint] SEM CONEXAO com o servidor de impressao ({times}a falha seguida) — continuara tentando automaticamente. Detalhe: fetch failed";

    [Fact]
    public void Unilab_log_tells_what_windows_cannot_see()
    {
        static UnilabTSPrintState Read(params string[] lines) => UnilabTSPrintLog.Read(string.Join("\r\n", lines), Now);

        Assert.Equal(UnilabTSPrintState.Unknown, UnilabTSPrintLog.Read(null, Now));
        Assert.Equal(UnilabTSPrintState.Unknown, Read("[2026-12-30 17:38:00.000] [info]  [nav] loaded https://x"));
        Assert.Equal(UnilabTSPrintState.Working, Read(Connected));
        Assert.Equal(UnilabTSPrintState.Unknown, Read(Connected, Lost(1)));        // oscilação
        Assert.Equal(UnilabTSPrintState.NoConnection, Read(Connected, Lost(3)));
        Assert.Equal(UnilabTSPrintState.Stopped, Read(Connected, PollFailed));     // recusado: o UniLab desliga e continua aberto
        Assert.Equal(UnilabTSPrintState.Working, Read(Lost(5), "[2026-12-30 17:39:00.000] [info]  [tsprint] RECONECTADO ao servidor de impressao (x) — voltou"));
        Assert.Equal(UnilabTSPrintState.Unknown, Read(PollFailed, "[2026-12-30 17:39:00.000] [info]  [app] data directory {"));   // aberto de novo

        // Ligado, ele escreve a cada 10 min; calado há 25, alguém parou.
        Assert.Equal(UnilabTSPrintState.Stopped, UnilabTSPrintLog.Read(Connected, Now.AddMinutes(30)));

        const string failed = "[2026-12-30 17:38:30.000] [warn]  [tsprint] job failed { job: { fileName: 'FULANO DE TAL.pdf' } }";
        const string done = "[2026-12-30 17:39:30.000] [info]  [tsprint] job completed {";
        Assert.Equal(UnilabTSPrintState.DocumentsFailing, Read(Connected, failed));
        Assert.Equal(UnilabTSPrintState.Working, Read(Connected, failed, done));
        Assert.Equal(UnilabTSPrintState.Working, UnilabTSPrintLog.Read(string.Join("\n", Connected, failed), Now.AddMinutes(12)));
    }

    private void UnilabPc(string config)
    {
        _fake.Now = Now;
        _fake.Queue.InstalledPrinters.UnionWith([A4, Zebra]);
        _fake.RegistryPrinters.AddRange([A4, Zebra]);
        _fake.Printers.Add(new(A4, "Brother DCP-T830DW series", "USB001", false, true));
        _fake.Processes.ExistingFiles.Add(UnilabCloud.Executable);
        _fake.Processes.UnilabCloudRunning = true;
        _fake.Unilab.CloudConfig = config;
        _fake.Unilab.CloudLog = Connected;
    }

    private static string Config(string folder, string printer, bool on = true, bool maximized = true)
    {
        var json = UnilabCloud.Apply(null, "@01451exemplo01", "01451aaa", [new("root", A4, true), new(folder, printer, true)], maximize: maximized)!.Json;
        if (on)
            return json;
        var config = JsonNode.Parse(json)!;
        foreach (var rule in config["tsprint"]!["pdfRules"]!.AsArray())
        {
            rule!["print"] = false;
            rule["download"] = false;
        }
        return config.ToJsonString();
    }

    private Task<SequenceReport> RunAsync(MaintenanceSequence sequence) =>
        new SequenceRunner(isElevated: true).RunAsync(sequence, new DelegateRunEventSink(_ => { }));

    private Task<SequenceReport> FixA4Async() => RunAsync(PrintingFixSequence.Create(_fake.Build()));

    [Theory]
    [InlineData(PollFailed, "desligada dentro do UniLab")]
    [InlineData(null, "servidor de impressão")]
    public async Task Open_unilab_with_printing_off_is_not_a_success(string? log, string expected)
    {
        UnilabPc(Config("root", A4));
        _fake.Unilab.CloudLog = Connected + "\n" + (log ?? Lost(4));
        var report = await FixA4Async();
        Assert.Equal(SequenceOutcome.Failed, report.Outcome);
        Assert.Contains(expected, Assert.Single(report.Findings).Title);
        Assert.Equal(0, _fake.Unilab.CloudWrites);   // só avisa: não fecha o UniLab de ninguém
        Assert.True(_fake.Processes.UnilabCloudRunning);
    }

    [Fact]
    public async Task A_recent_failed_document_is_only_a_warning()
    {
        UnilabPc(Config("root", A4));
        _fake.Unilab.CloudLog = Connected + "\n[2026-12-30 17:38:30.000] [warn]  [tsprint] job failed { fileName: 'FULANO DE TAL.pdf' }";
        var report = await FixA4Async();
        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(FindingLevel.Attention, Assert.Single(report.Findings).Level);
        Assert.DoesNotContain("FULANO", string.Join(" ", report.Results.Select(r => r.Message + r.ErrorDetail)) + report.Findings[0].Advice);
    }

    [Fact]
    public async Task Working_unilab_is_never_closed_by_the_printer_button()
    {
        UnilabPc(Config("root", A4, maximized: false));
        var report = await FixA4Async();
        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(0, _fake.Unilab.CloudWrites);
    }

    // ---------- Pasta certa com "Imprimir" em "Não" ----------

    [Fact]
    public async Task Unilab_folder_with_printing_off_is_turned_on()
    {
        UnilabPc(Config("root", A4, on: false));
        Assert.Equal(SequenceOutcome.Succeeded, (await FixA4Async()).Outcome);
        var root = JsonNode.Parse(_fake.Unilab.CloudConfig!)!["tsprint"]!["pdfRules"]!.AsArray().Single(r => (string?)r!["folder"] == "root")!;
        Assert.True((bool)root["print"]! && (bool)root["download"]!);
        Assert.Equal(A4, (string?)root["printerName"]);
    }

    [Fact]
    public void Old_tsprint_folder_with_printing_off_is_turned_on_and_nothing_else_changes()
    {
        const string config = """[{"ID":1,"FOLDER":"root","PRINTERNAME":"HP","DOWNLOAD":"Sim","PRINT":"N\u00E3o"},{"ID":2,"FOLDER":"pdf","PRINTERNAME":"PDF","DOWNLOAD":"Sim","PRINT":"N\u00E3o"}]""";
        Assert.Equal("""[{"ID":1,"FOLDER":"root","PRINTERNAME":"HP","DOWNLOAD":"Sim","PRINT":"Sim"},{"ID":2,"FOLDER":"pdf","PRINTERNAME":"PDF","DOWNLOAD":"Sim","PRINT":"N\u00E3o"}]""",
            TSPrintFolderPrinter.WithPrintingOn(config, ["root"]));
        Assert.Null(TSPrintFolderPrinter.WithPrintingOn(config.Replace("N\\u00E3o", "Sim"), ["root"]));
        Assert.Null(TSPrintFolderPrinter.WithPrintingOn(config, ["etiq"]));
        Assert.Null(TSPrintFolderPrinter.WithPrintingOn("isto não é uma lista", ["root"]));
    }

    // ---------- Fila parada sem erro ----------

    private static PrintJobInfo Job(double minutes, PrintJobStatus status = PrintJobStatus.None, uint id = 1, uint? pages = null, string printer = A4) =>
        new(printer, status, Now.AddMinutes(-minutes), id, pages);

    [Fact]
    public void Document_stopped_without_an_error_counts_but_a_normal_queue_does_not()
    {
        static bool Stuck(params PrintJobInfo[] jobs) => PrintQueueAnalyzer.Waiting(jobs, [A4], Now).Count > 0;

        Assert.True(Stuck(Job(6)));
        Assert.True(Stuck(Job(2, PrintJobStatus.Deleting | PrintJobStatus.Printing)));   // "excluindo" que não some
        Assert.True(Stuck(Job(11, PrintJobStatus.Printing)));
        Assert.True(Stuck(Job(11, PrintJobStatus.Printing | PrintJobStatus.Retained, pages: 0)));   // impressora de rede que não responde

        Assert.False(Stuck(Job(3)));
        Assert.False(Stuck(Job(0.2, PrintJobStatus.Deleting)));
        Assert.False(Stuck(Job(7, PrintJobStatus.Printing)));                  // arquivo pesado
        Assert.False(Stuck(Job(30, PrintJobStatus.Printing, pages: 12)));      // está saindo
        Assert.False(Stuck(Job(30, PrintJobStatus.Printing, 1, 12), Job(20, id: 2)));   // só esperando a vez
        Assert.False(Stuck(Job(30, PrintJobStatus.Printed | PrintJobStatus.Retained)));
        Assert.False(Stuck(Job(30, PrintJobStatus.Retained)));
        Assert.False(Stuck(Job(30, PrintJobStatus.Paused)));
        Assert.False(Stuck(Job(30, printer: "Desligada")));                    // não está pronta: o problema é a impressora
        Assert.False(Stuck(Job(-180)));                                        // hora estranha
        Assert.False(Stuck(new PrintJobInfo(A4, PrintJobStatus.None, null, 1)));
    }

    [Fact]
    public async Task Stopped_document_of_the_a4_goes_through_the_cleaning_path()
    {
        UnilabPc(Config("root", A4));
        _fake.Jobs.Add(Job(20));
        var report = await FixA4Async();
        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Empty(_fake.Jobs);
        Assert.Contains("travada", report.Results[0].Message);
    }

    [Fact]
    public async Task Misconfigured_labels_also_free_the_queue_before_calibrating()
    {
        UnilabPc(Config("etiq", Zebra));
        _fake.Printers.Add(new(Zebra, Zebra, "USB002", false, false));
        _fake.Preferences.DevModes[Zebra] = FakePreferences.NewZebraDevMode(Zebra, 508, 254, interpolation: 0);
        _fake.Jobs.Add(Job(20, PrintJobStatus.Error, printer: Zebra));
        var sequence = LabelSequences.CreateMisconfigured(_fake.Build());
        var report = await RunAsync(sequence);
        Assert.Empty(_fake.Jobs);
        var ids = sequence.Steps.Select(s => s.Id).ToList();
        Assert.True(ids.IndexOf("printing.recheck-queue") < ids.IndexOf("labels.calibrate"));
        Assert.Equal(ProcedureOutcome.Success, report.Results[ids.IndexOf("printing.recheck-queue")].Outcome);
    }
}
