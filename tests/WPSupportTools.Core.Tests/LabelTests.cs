using WPSupportTools.Core.Execution;
using WPSupportTools.Core.Modules;
using WPSupportTools.Core.Modules.Printing.Correction.Procedures;
using WPSupportTools.Core.Modules.Printing.Labels;
using WPSupportTools.Core.Modules.Printing.Labels.Procedures;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Tests;

public sealed class LabelTests : IDisposable
{
    private const string Zd230 = "ZDesigner ZD230-203dpi ZPL";
    private const string Gc420 = "ZDesigner GC420t (EPL)";

    private readonly FakePlatform _fake = new();
    private readonly List<RunEvent> _events = [];

    public LabelTests()
    {
        LocateLabelPrinterProcedure.ProbeWait = TimeSpan.FromMilliseconds(300);
        PrintTestLabelProcedure.DeliveryWait = TimeSpan.FromMilliseconds(100);
        PrintTestLabelProcedure.CheckInterval = TimeSpan.FromMilliseconds(10);
        BringPrinterOnlineProcedure.RefreshDelay = TimeSpan.Zero;
    }

    public void Dispose() => _fake.Dispose();

    private static InstalledPrinter Printer(string name, string driver, bool offline = false, bool isDefault = false) =>
        new(name, driver, "USB001", offline, isDefault);

    private Task<SequenceReport> RunAsync(MaintenanceSequence sequence) =>
        new SequenceRunner(isElevated: false).RunAsync(sequence, new DelegateRunEventSink(_events.Add));

    // ---------- Modelo / linguagem ----------

    [Theory]
    [InlineData("ZDesigner GC420t (EPL)", ZebraLanguage.Epl)]
    [InlineData("ZDesigner TLP 2844", ZebraLanguage.Epl)]
    [InlineData("ZDesigner ZD230-203dpi ZPL", ZebraLanguage.Zpl)]
    [InlineData("ZDesigner ZD220-203dpi ZPL", ZebraLanguage.Zpl)]
    [InlineData("ZDesigner GC420t", ZebraLanguage.Zpl)]
    [InlineData("ZDesigner TLP 2844-Z", ZebraLanguage.Zpl)]
    [InlineData("ZDesigner LP 2844", ZebraLanguage.Epl)]
    [InlineData("ZDesigner LP 2824 Plus (ZPL)", ZebraLanguage.Zpl)]
    public void Recognizes_driver_language(string driver, ZebraLanguage expected) =>
        Assert.Equal(expected, ZebraModel.LanguageOf(driver));

    [Theory]
    [InlineData("Brother DCP-T820DW Printer")]
    [InlineData("Microsoft Print To PDF")]
    public void Non_zebra_drivers_are_ignored(string driver) => Assert.Null(ZebraModel.LanguageOf(driver));

    [Fact]
    public void Commands_match_the_language()
    {
        Assert.Contains("~JC", System.Text.Encoding.ASCII.GetString(ZebraModel.CalibrationCommand(ZebraLanguage.Zpl)));
        Assert.Contains("xa", System.Text.Encoding.ASCII.GetString(ZebraModel.CalibrationCommand(ZebraLanguage.Epl)));
        Assert.StartsWith("^XA", System.Text.Encoding.ASCII.GetString(ZebraModel.TestLabel(ZebraLanguage.Zpl)));
        Assert.Contains("P1", System.Text.Encoding.ASCII.GetString(ZebraModel.TestLabel(ZebraLanguage.Epl)));
    }

    // ---------- Etiqueta de teste, pausa e offline por engano ----------

    private InstalledPrinter ReadyZebra(bool offline = false, bool paused = false, string? problem = null, bool linked = true)
    {
        var zebra = new InstalledPrinter(Zd230, Zd230, "USB001", offline, true, problem, linked, IsPaused: paused);
        _fake.Printers.Add(zebra);
        _fake.Preferences.DevModes[Zd230] = FakePreferences.NewZebraDevMode(Zd230, 508, 254, 5);
        _fake.Processes.ExistingFiles.Add(TSPrintExe);
        // Em pausa, sem etiqueta ou offline, o documento fica parado na fila.
        _fake.Raw.OnSend = name =>
        {
            if (_fake.Printers.Any(p => p.Name == name && (p.IsPaused || p.IsOffline || p.Problem is not null)))
                _fake.Jobs.Add(new PrintJobInfo(name, PrintJobStatus.None, null));
        };
        return zebra;
    }

    private Task<SequenceReport> RunAsAdminAsync(Func<PlatformServices, MaintenanceSequence> create) =>
        new SequenceRunner(isElevated: true).RunAsync(
            create(_fake.Build() with { Online = new FakeOnline(_fake) }), new DelegateRunEventSink(_events.Add));

    [Theory]
    [InlineData("sem papel", "A etiquetadora está sem etiqueta")]
    [InlineData("com a tampa aberta", "A etiquetadora está com a tampa aberta")]
    public async Task Test_label_stuck_in_the_queue_is_never_called_done(string problem, string title)
    {
        ReadyZebra(problem: problem);
        foreach (var create in new Func<PlatformServices, MaintenanceSequence>[] { LabelSequences.CreateNotPrinting, LabelSequences.CreateMisconfigured })
        {
            _fake.Jobs.Clear();
            var report = await RunAsAdminAsync(create);

            Assert.Equal(SequenceOutcome.Failed, report.Outcome);
            var verdict = Verdict.From(create(_fake.Build()), report);
            Assert.Equal(title, verdict?.Title);
            Assert.Contains("etiqueta no rolo", verdict?.Message);
        }
    }

    [Fact]
    public async Task Paused_or_falsely_offline_zebra_is_released_before_the_test_label()
    {
        foreach (var create in new Func<PlatformServices, MaintenanceSequence>[] { LabelSequences.CreateNotPrinting, LabelSequences.CreateMisconfigured })
            foreach (var paused in new[] { true, false })
            {
                _fake.Printers.Clear();
                _fake.Jobs.Clear();
                ReadyZebra(offline: !paused, paused: paused);

                var report = await RunAsAdminAsync(create);

                Assert.True(report.Outcome == SequenceOutcome.Succeeded, string.Join(" | ", report.Results.Select(r => r.Message)));
                Assert.Contains(report.Results, r => r.Message.Contains(paused ? "tirada da pausa" : "de volta para online"));
                Assert.Equal("A etiquetadora recebeu a etiqueta de teste.", report.Results[^2].Message);
            }
    }

    [Fact]
    public async Task Zebra_really_turned_off_still_says_so()
    {
        ReadyZebra(offline: true, linked: false);
        Assert.Contains("desligada ou desconectada", (await RunAsAdminAsync(LabelSequences.CreateNotPrinting)).Results[0].Message);
    }

    [Fact]
    public async Task Unknown_driver_is_told_to_support_and_not_only_in_the_steps()
    {
        ReadyZebra();
        _fake.Preferences.DevModes[Zd230] = FakePreferences.NewDevMode(Zd230, 508, 254);
        var report = await RunAsAdminAsync(LabelSequences.CreateMisconfigured);
        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Contains("Avise o suporte", Assert.Single(report.Findings, f => f.Level == FindingLevel.Attention).Advice);
    }

    private sealed class FakeOnline(FakePlatform owner) : IPrinterOnline
    {
        public bool BringOnline(InstalledPrinter printer) => Set(printer, printer with { IsOffline = false });
        public bool Resume(InstalledPrinter printer) => Set(printer, printer with { IsPaused = false });

        private bool Set(InstalledPrinter old, InstalledPrinter now)
        {
            owner.Printers[owner.Printers.IndexOf(old)] = now;
            return true;
        }
    }

    // ---------- Escolha da etiquetadora ----------

    [Fact]
    public void Picks_the_only_online_zebra_ignoring_offline_copies()
    {
        var choice = LabelPrinterSelector.Select(
        [
            Printer("Brother", "Brother DCP-T820DW Printer"),
            Printer("ZDesigner TLP 2844", "ZDesigner TLP 2844", offline: true),
            Printer("ZDesigner TLP 2844 (Copiar 2)", "ZDesigner TLP 2844"),
        ]);

        Assert.Equal("ZDesigner TLP 2844 (Copiar 2)", choice.Printer?.Name);
        Assert.Equal(ZebraLanguage.Epl, choice.Language);
    }

    [Fact]
    public void All_zebras_offline_means_disconnected() =>
        Assert.Contains("desligada ou desconectada",
            LabelPrinterSelector.Select([Printer("Z", Zd230, offline: true)]).Message);

    [Fact]
    public void Several_online_zebras_use_the_default_one() =>
        Assert.Equal("B", LabelPrinterSelector.Select(
            [Printer("A", Zd230), Printer("B", Zd230, isDefault: true)]).Printer?.Name);

    [Fact]
    public void Several_online_zebras_without_default_are_not_guessed() =>
        Assert.Null(LabelPrinterSelector.Select([Printer("A", Zd230), Printer("B", Gc420)]).Printer);

    [Fact]
    public void Several_online_zebras_use_the_one_configured_in_tsprint_before_the_default()
    {
        var choice = LabelPrinterSelector.Select(
            [Printer("Zebra TS&", Zd230, isDefault: true), Printer("ZDesigner GC420d (EPL)", Gc420)],
            tsprintLabelPrinter: "zdesigner gc420d (epl)");

        Assert.Equal("ZDesigner GC420d (EPL)", choice.Printer?.Name);
        Assert.Equal(ZebraLanguage.Epl, choice.Language);
        Assert.Contains("configurada no TSPrint", choice.Message);
    }

    [Fact]
    public void Tsprint_printer_offline_falls_back_to_the_windows_default() =>
        Assert.Equal("B", LabelPrinterSelector.Select(
            [Printer("A", Zd230), Printer("B", Zd230, isDefault: true), Printer("C", Gc420, offline: true)],
            tsprintLabelPrinter: "C").Printer?.Name);

    [Fact]
    public void Tsprint_printer_not_among_online_ones_is_reported()
    {
        var choice = LabelPrinterSelector.Select([Printer("A", Zd230), Printer("B", Gc420)], tsprintLabelPrinter: "Outra");

        Assert.Null(choice.Printer);
        Assert.Contains("\"Outra\"", choice.Message);
    }

    [Fact]
    public async Task Windows_not_answering_the_printer_list_restarts_the_spooler_inside_the_label_flow()
    {
        _fake.PrinterListHangsUntilSpoolerRestart = true;
        _fake.Printers.Add(Printer(Zd230, Zd230));
        var previous = Modules.Printing.Labels.Procedures.LocateLabelPrinterProcedure.ListTimeout;
        Modules.Printing.Labels.Procedures.LocateLabelPrinterProcedure.ListTimeout = TimeSpan.FromMilliseconds(200);
        try
        {
            var sequence = LabelSequences.CreateNotPrinting(_fake.Build());
            var report = await new SequenceRunner(isElevated: true).RunAsync(sequence, new DelegateRunEventSink(_events.Add));

            Assert.Equal(["labels.locate", "printing.restart-spooler", "labels.locate-again"],
                sequence.Steps.Take(3).Select(s => s.Id));
            Assert.Equal(["stop Spooler", "start Spooler"], _fake.Services.Calls.Take(2));
            Assert.Contains("reiniciá-lo", report.Results[0].Message);
            Assert.Equal("Serviço de impressão reiniciado.", report.Results[1].Message);
            Assert.True(report.Results[2].IsSuccessful);
            Assert.Contains(Zd230, report.Results[2].Message);
            Assert.All(report.Results.Select(r => r.Message ?? ""), m => Assert.DoesNotContain("Impressora A4", m));
        }
        finally
        {
            Modules.Printing.Labels.Procedures.LocateLabelPrinterProcedure.ListTimeout = previous;
        }
    }

    [Fact]
    public async Task Printer_list_still_hung_after_the_restart_fails_with_guidance_instead_of_hanging()
    {
        using var hang = new ManualResetEventSlim(false);
        _fake.PrinterListBlocksUntil = hang;
        _fake.Printers.Add(Printer(Zd230, Zd230));
        var previous = Modules.Printing.Labels.Procedures.LocateLabelPrinterProcedure.ListTimeout;
        Modules.Printing.Labels.Procedures.LocateLabelPrinterProcedure.ListTimeout = TimeSpan.FromMilliseconds(200);
        try
        {
            var watch = System.Diagnostics.Stopwatch.StartNew();
            var report = await new SequenceRunner(isElevated: true).RunAsync(
                LabelSequences.CreateMisconfigured(_fake.Build()), new DelegateRunEventSink(_events.Add));

            Assert.True(watch.Elapsed < TimeSpan.FromSeconds(15));
            Assert.Equal(SequenceOutcome.Failed, report.Outcome);
            Assert.Equal(2, report.FailedStepIndex);   // a segunda busca, depois do reinício
            Assert.Equal(["stop Spooler", "start Spooler"], _fake.Services.Calls);
            Assert.Contains("Reinicie o computador", report.Results[2].Message);
            Assert.DoesNotContain("Impressora A4", report.Results[2].Message);   // não manda a unidade para outro botão
            Assert.Empty(_fake.Raw.Sent);
        }
        finally
        {
            Modules.Printing.Labels.Procedures.LocateLabelPrinterProcedure.ListTimeout = previous;
            hang.Set();
        }
    }

    [Fact]
    public async Task Printer_list_answering_never_restarts_the_spooler()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));
        var report = await new SequenceRunner(isElevated: true).RunAsync(
            LabelSequences.CreateMisconfigured(_fake.Build()), new DelegateRunEventSink(_events.Add));

        Assert.Equal(ProcedureOutcome.NotNeeded, report.Results[1].Outcome);
        Assert.Equal(ProcedureOutcome.NotNeeded, report.Results[2].Outcome);
        Assert.DoesNotContain("stop Spooler", _fake.Services.Calls);
    }

    [Fact]
    public void Zebra_installed_on_a_parallel_port_does_not_compete_with_the_real_one()
    {
        // Endocrimeta Nilo: uma ZD220 "fantasma" na LPT1 (status Erro) e a compartilhada pelo outro PC.
        var shared = @"\\192.168.10.191\ZDesigner ZD220-203dpi ZPL";
        var choice = LabelPrinterSelector.Select(
        [
            new InstalledPrinter("ZDesigner ZD220-203dpi ZPL", "ZDesigner ZD220-203dpi ZPL", "LPT1:", false, false),
            new InstalledPrinter(shared, "ZDesigner ZD220-203dpi ZPL", "USB001", false, false,
                ServerName: @"\\192.168.10.191", ShareName: "ZDesigner ZD220-203dpi ZPL"),
        ]);

        Assert.Equal(shared, choice.Printer?.Name);
        Assert.Contains("LPT/COM", choice.Message);
    }

    [Fact]
    public void Zebra_on_a_parallel_port_is_still_used_when_it_is_the_only_one_or_the_tsprint_one()
    {
        var lpt = new InstalledPrinter("ZDesigner ZD220-203dpi ZPL", "ZDesigner ZD220-203dpi ZPL", "LPT1:", false, false);
        Assert.Equal(lpt.Name, LabelPrinterSelector.Select([lpt]).Printer?.Name);

        var other = new InstalledPrinter(@"\\pc2\Zebra", "ZDesigner ZD220-203dpi ZPL", "USB001", false, false,
            ServerName: @"\\pc2", ShareName: "Zebra");
        Assert.Equal(lpt.Name, LabelPrinterSelector.Select([lpt, other], tsprintLabelPrinter: lpt.Name).Printer?.Name);
    }

    // ---------- Arquivo do TSPrint (print_doc_cnf.data) ----------

    private const string TSPrintConfig =
        "﻿[{\"ID\":1,\"FOLDER\":\"root\",\"PRINTERNAME\":\"SEC30CDA7FFC122\",\"DOWNLOAD\":\"Sim\",\"PRINT\":\"Sim\"}," +
        "{\"ID\":2,\"FOLDER\":\"pdf\",\"PRINTERNAME\":\"Microsoft Print to PDF\",\"DOWNLOAD\":\"Sim\",\"PRINT\":\"N\\u00E3o\"}," +
        "{\"ID\":3,\"FOLDER\":\"etiq\",\"PRINTERNAME\":\"ZDesigner TLP 2844 (Copiar 5)\",\"DOWNLOAD\":\"Sim\",\"PRINT\":\"Sim\"}]";

    [Fact]
    public void Reads_the_label_printer_from_tsprint_config() =>
        Assert.Equal("ZDesigner TLP 2844 (Copiar 5)", TSPrintLabelPrinter.From(TSPrintConfig));

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("lixo")]
    [InlineData("{\"FOLDER\":\"etiq\",\"PRINTERNAME\":\"X\"}")]
    [InlineData("[{\"ID\":1,\"FOLDER\":\"root\",\"PRINTERNAME\":\"X\"}]")]
    [InlineData("[{\"ID\":3,\"FOLDER\":\"etiq\",\"PRINTERNAME\":\"\"}]")]
    public void Unrecognized_tsprint_config_gives_no_printer(string? config) =>
        Assert.Null(TSPrintLabelPrinter.From(config));

    [Fact]
    public async Task Two_online_zebras_are_resolved_by_the_tsprint_config()
    {
        // Caso real: "Zebra TS&" e "ZDesigner GC420d (EPL)" ligadas, nenhuma padrão do Windows.
        const string gc420d = "ZDesigner GC420d (EPL)";
        _fake.Printers.Add(Printer("Zebra TS&", Zd230));
        _fake.Printers.Add(Printer(gc420d, gc420d));
        _fake.Preferences.DevModes[gc420d] = FakePreferences.NewDevMode(gc420d, 508, 254);
        _fake.TSPrintPrinterConfig = TSPrintConfig.Replace("ZDesigner TLP 2844 (Copiar 5)", gc420d);

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.All(_fake.Raw.Sent, s => Assert.Equal(gc420d, s.Printer));
    }

    [Fact]
    public void Tsprint_printer_wins_even_over_the_one_connected_by_usb_and_the_default()
    {
        var choice = LabelPrinterSelector.Select(
        [
            new InstalledPrinter("A", Zd230, "USB001", false, true, UsbConnected: true),
            new InstalledPrinter("B", Zd230, "IP_1", false, false),
            new InstalledPrinter("C", Gc420, "USB002", false, false, UsbConnected: true),
        ], tsprintLabelPrinter: "B");

        Assert.Equal("B", choice.Printer?.Name);
        Assert.Contains("configurada no TSPrint", choice.Message);
    }

    [Fact]
    public async Task Unilab_cloud_label_printer_decides_among_several_online_zebras()
    {
        // Caso real (Gravataí Centro, UniLab novo): três Zebras ligadas; antes o app só lia o TSPrint antigo.
        const string copy1 = "ZDesigner ZD220-203dpi ZPL (Copiar 1)";
        _fake.Printers.Add(Printer("Zebra TS&", Zd230));
        _fake.Printers.Add(Printer("ZDesigner ZD220-203dpi ZPL (Copiar 2)", Zd230));
        _fake.Printers.Add(Printer(copy1, Zd230));
        _fake.Processes.ExistingFiles.Add(Modules.Unilab.UnilabCloud.Executable);
        _fake.Unilab.CloudConfig = Modules.Unilab.UnilabCloud.Apply(null, "@01451exemplo01", null, [new("etiq", copy1, true)])!.Json;

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.True(report.Results[0].IsSuccessful, report.Results[0].Message);
        Assert.Contains(copy1, report.Results[0].Message);
    }

    [Fact]
    public async Task Pc_with_both_tsprints_gets_the_label_printer_in_both()
    {
        const string copy1 = "ZDesigner ZD220-203dpi ZPL (Copiar 1)";
        _fake.Printers.Add(Printer("ZDesigner ZD220-203dpi ZPL (Copiar 2)", Zd230));
        _fake.Printers.Add(Printer(copy1, Zd230));
        _fake.Processes.ExistingFiles.Add(Modules.Unilab.UnilabCloud.Executable);
        _fake.Unilab.CloudConfig = Modules.Unilab.UnilabCloud.Apply(null, "@01451exemplo01", null, [new("etiq", copy1, true)])!.Json;
        // O TSPrint antigo existe e já está conectado ao servidor.
        _fake.TSPrintGeneralConfig =
            """{"servidor":1,"maxthreads":20,"url":"http://imp.unilab.app.br/tsprint","codigo_adm":"01451","rdp_user":"01451exemplo01","porta":3080,"intervalo":2,"token":"0A1B2C3D4E5F6071"}""";
        _fake.TSPrintPrinterConfig = TSPrintConfig;   // etiq do antigo em "ZDesigner TLP 2844 (Copiar 5)"
        _fake.Preferences.DevModes[copy1] = FakePreferences.NewZebraDevMode(copy1, 508, 254, interpolation: 5);
        _fake.Processes.ExistingFiles.Add(Modules.Printing.PrintingConstants.TSPrintExecutablePath!);   // reabre o antigo

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.True(report.FailedStepIndex is null,
            $"etapa {report.FailedStepIndex}: {report.Results[report.FailedStepIndex ?? 0].Message}");
        var step = Step(report, LabelSequences.CreateMisconfigured(_fake.Build()), "labels.tsprint-printer");
        Assert.True(step.IsSuccessful, step.Message);
        Assert.Contains("TSPrint antigo:", step.Message);
        Assert.Equal(copy1, TSPrintLabelPrinter.From(_fake.TSPrintPrinterConfig));
        Assert.Equal(copy1, Modules.Unilab.UnilabCloud.PrinterOf(_fake.Unilab.CloudConfig, ["etiq"]));
        Assert.True(_fake.Processes.TSPrintRunning);   // o antigo estava aberto: foi reaberto
    }

    // Caso real (Widal Hbcs): o UniLab aponta para "(Copiar 1)" numa porta USB sem aparelho (e ela virou a padrão do
    // Windows); sobram duas Zebras de rede ligadas.
    private static InstalledPrinter[] HbcsPrinters(string? address1 = null, string? address2 = null) =>
    [
        new("ZDesigner ZD230-203dpi ZPL (Copiar 1)", Zd230, "USB001", false, true, UsbConnected: false),
        new("ZDesigner ZD230-203dpi ZPL (1)", Zd230, "LAN_ZDesigner_ZD230-203dpi_ZPL", false, false, PortAddress: address1),
        new("ZDesigner ZD230-203dpi ZPL", Zd230, "LAN_ZDesigner_ZD230-203dpi_ZPL(2)", false, false, PortAddress: address2),
    ];

    [Fact]
    public void Dead_tsprint_printer_falls_back_to_the_last_one_that_worked()
    {
        var choice = LabelPrinterSelector.Select(HbcsPrinters(), "ZDesigner ZD230-203dpi ZPL (Copiar 1)",
            lastWorking: "ZDesigner ZD230-203dpi ZPL");

        Assert.Equal("ZDesigner ZD230-203dpi ZPL", choice.Printer?.Name);
        Assert.Contains("última que funcionou", choice.Message);
    }

    [Fact]
    public void Copies_on_the_same_network_address_are_the_same_zebra()
    {
        var choice = LabelPrinterSelector.Select(HbcsPrinters("192.168.0.80", "192.168.0.80"),
            "ZDesigner ZD230-203dpi ZPL (Copiar 1)");

        Assert.Equal("ZDesigner ZD230-203dpi ZPL", choice.Printer?.Name);
        Assert.Contains("mesma etiquetadora", choice.Message);
    }

    [Fact]
    public void Different_network_zebras_without_history_are_not_guessed()
    {
        var choice = LabelPrinterSelector.Select(HbcsPrinters("192.168.0.80", "192.168.0.81"),
            "ZDesigner ZD230-203dpi ZPL (Copiar 1)");

        Assert.Null(choice.Printer);
        Assert.Contains("desligada ou desconectada", choice.Message);
    }

    [Fact]
    public async Task Funcionou_remembers_the_zebra_and_the_next_run_uses_it_and_fixes_tsprint()
    {
        foreach (var p in HbcsPrinters())
            _fake.Printers.Add(p);
        const string good = "ZDesigner ZD230-203dpi ZPL";
        _fake.Preferences.DevModes[good] = FakePreferences.NewZebraDevMode(good, 508, 254, interpolation: 5);
        _fake.Processes.ExistingFiles.Add(Modules.Unilab.UnilabCloud.Executable);
        _fake.Unilab.CloudConfig = Modules.Unilab.UnilabCloud.Apply(null, "@01451exemplo01", null, [new("etiq", good, true)])!.Json;

        // 1º atendimento: o UniLab aponta para a que funciona; a funcionária responde "Funcionou".
        Assert.Equal(SequenceOutcome.Succeeded, (await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()))).Outcome);
        _fake.LabelMemory.Confirm();

        // Depois alguém troca no UniLab para a "(Copiar 1)", que não está conectada.
        _fake.Unilab.CloudConfig = Modules.Unilab.UnilabCloud.Apply(_fake.Unilab.CloudConfig, null, null,
            [new("etiq", "ZDesigner ZD230-203dpi ZPL (Copiar 1)", true)])!.Json;
        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Contains("última que funcionou", _events.OfType<LogEvent>().Last(e => e.Message.StartsWith("Etiquetadora:")).Message);
        Assert.Equal(good, Modules.Unilab.UnilabCloud.PrinterOf(_fake.Unilab.CloudConfig, ["etiq"]));   // UniLab corrigido
    }

    [Fact]
    public void Several_online_zebras_prefer_the_one_connected_by_usb_over_tsprint_and_default()
    {
        // Caso real (Endocrimeta): Zebra trocada; o Windows criou "(Copiar 1)" na porta nova e as antigas ficaram.
        var choice = LabelPrinterSelector.Select(
        [
            new InstalledPrinter("ZDesigner TLP 2844", "ZDesigner TLP 2844", "USB001", false, true, UsbConnected: false),
            new InstalledPrinter("ZDesigner TLP 2844 (Copiar 1)", "ZDesigner TLP 2844", "USB002", false, false, UsbConnected: true),
            new InstalledPrinter("ZDesigner ZD220-203dpi ZPL (Copiar 2)", Zd230, "USB003", false, false, UsbConnected: false),
        ], tsprintLabelPrinter: "ZDesigner ZD220-203dpi ZPL (Copiar 2)");

        Assert.Equal("ZDesigner TLP 2844 (Copiar 1)", choice.Printer?.Name);
        Assert.Contains("USB", choice.Message);
    }

    [Fact]
    public void Old_copies_on_usb_ports_without_device_are_left_out()
    {
        var choice = LabelPrinterSelector.Select(
        [
            new InstalledPrinter("Zebra antiga", Zd230, "USB001", false, true, UsbConnected: false),
            new InstalledPrinter("Zebra rede", Zd230, "IP_192.168.0.50", false, false),
        ]);

        Assert.Equal("Zebra rede", choice.Printer?.Name);
    }

    [Fact]
    public void Two_zebras_connected_by_usb_fall_back_to_tsprint()
    {
        var choice = LabelPrinterSelector.Select(
        [
            new InstalledPrinter("A", Zd230, "USB001", false, false, UsbConnected: true),
            new InstalledPrinter("B", Gc420, "USB002", false, false, UsbConnected: true),
            new InstalledPrinter("C", Zd230, "IP_1", false, false),
        ], tsprintLabelPrinter: "B");

        Assert.Equal("B", choice.Printer?.Name);
    }

    [Fact]
    public async Task Misconfigured_flow_moves_tsprint_to_the_zebra_connected_by_usb()
    {
        const string usbZebra = "ZDesigner TLP 2844 (Copiar 1)";
        _fake.Printers.Add(new InstalledPrinter("ZDesigner ZD220-203dpi ZPL (Copiar 2)", Zd230, "USB003", false, false, UsbConnected: false));
        _fake.Printers.Add(new InstalledPrinter(usbZebra, "ZDesigner TLP 2844", "USB002", false, false, UsbConnected: true));
        _fake.Preferences.DevModes[usbZebra] = FakePreferences.NewDevMode(usbZebra, 1040, 508);
        _fake.TSPrintPrinterConfig = TSPrintConfig.Replace("ZDesigner TLP 2844 (Copiar 5)", "ZDesigner ZD220-203dpi ZPL (Copiar 2)");
        _fake.Processes.ExistingFiles.Add(TSPrintExe);

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.True(report.Outcome == SequenceOutcome.Succeeded, string.Join(" | ", report.Results.Select(r => r.Message)));
        Assert.Equal(usbZebra, TSPrintLabelPrinter.From(_fake.TSPrintPrinterConfig));
        Assert.True(CheckLabelSizeProcedure.IsStandardSize(new DevMode(_fake.Preferences.DevModes[usbZebra])));
        Assert.All(_fake.Raw.Sent, s => Assert.Equal(usbZebra, s.Printer));
    }

    // ---------- Várias Zebras e nenhuma regra decide (caso real: Pontão) ----------

    private const string PontaoCopy = "ZDesigner GC420t (EPL) (Copiar 1)";
    private const string PontaoOriginal = "ZDesigner GC420t (EPL)";

    private void PontaoPc()
    {
        _fake.Printers.Add(new InstalledPrinter(PontaoCopy, Gc420, "USB002", false, false, UsbConnected: false));
        _fake.Printers.Add(new InstalledPrinter(PontaoOriginal, Gc420, "USB001", false, false, UsbConnected: false));
        foreach (var name in new[] { PontaoCopy, PontaoOriginal })
            _fake.Preferences.DevModes[name] = FakePreferences.NewDevMode(name, 1040, 508);
        _fake.TSPrintPrinterConfig = TSPrintConfig.Replace(OldTSPrintPrinter, PontaoCopy);
        _fake.Processes.ExistingFiles.Add(TSPrintExe);
    }

    /// <summary>A Zebra conectada entrega o documento; a cópia sem aparelho deixa ele parado na fila.</summary>
    private void OnlyThisOneIsConnected(string connected) =>
        _fake.Raw.OnSend = printer =>
        {
            if (printer != connected)
                _fake.Jobs.Add(new PrintJobInfo(printer, PrintJobStatus.Error, null));
        };

    [Fact]
    public async Task Several_zebras_the_one_that_answers_is_used_and_tsprint_follows_it()
    {
        PontaoPc();
        OnlyThisOneIsConnected(PontaoOriginal);

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.True(report.Outcome == SequenceOutcome.Succeeded, string.Join(" | ", report.Results.Select(r => r.Message)));
        Assert.Contains("a única que respondeu", report.Results[0].Message);
        Assert.Equal(PontaoOriginal, TSPrintLabelPrinter.From(_fake.TSPrintPrinterConfig));
        Assert.True(CheckLabelSizeProcedure.IsStandardSize(new DevMode(_fake.Preferences.DevModes[PontaoOriginal])));
        // Fora o comando de teste (não imprime), calibração e etiqueta só na que respondeu.
        Assert.All(_fake.Raw.Sent.Where(s => !s.Document.Contains("teste de conexão")), s => Assert.Equal(PontaoOriginal, s.Printer));
        Assert.Equal("\r\nN\r\n", _fake.Raw.Sent.First(s => s.Printer == PontaoOriginal).Text);
    }

    [Fact]
    public async Task Not_printing_flow_with_several_zebras_uses_the_one_that_answers()
    {
        PontaoPc();
        OnlyThisOneIsConnected(PontaoOriginal);

        var report = await RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()));

        Assert.True(report.Outcome == SequenceOutcome.Succeeded, string.Join(" | ", report.Results.Select(r => r.Message)));
        Assert.Equal(PontaoOriginal, TSPrintLabelPrinter.From(_fake.TSPrintPrinterConfig));
        Assert.Contains(_fake.Raw.Sent, s => s.Printer == PontaoOriginal && s.Document.Contains("etiqueta de teste"));
    }

    [Fact]
    public async Task Several_zebras_and_none_answers_adjusts_all_of_them()
    {
        PontaoPc();
        OnlyThisOneIsConnected("nenhuma");

        _fake.Queue.InstalledPrinters.UnionWith([PontaoCopy, PontaoOriginal]);
        var report = await RunAsAdminAsync(LabelSequences.CreateMisconfigured);

        // Ajusta todas, mas não diz que deu certo: a etiqueta de teste não saiu de nenhuma.
        Assert.Equal(report.Results.Count - 2, report.FailedStepIndex);
        Assert.Contains("Todas serão ajustadas", report.Results[0].Message);
        foreach (var name in new[] { PontaoCopy, PontaoOriginal })
        {
            Assert.True(CheckLabelSizeProcedure.IsStandardSize(new DevMode(_fake.Preferences.DevModes[name])));
            Assert.Contains(_fake.Raw.Sent, s => s.Printer == name && s.Document.Contains("calibração"));
            Assert.Contains(_fake.Raw.Sent, s => s.Printer == name && s.Document.Contains("etiqueta de teste"));
        }
        Assert.Equal(PontaoCopy, TSPrintLabelPrinter.From(_fake.TSPrintPrinterConfig));   // continua a do TSPrint
        Assert.Null(_fake.LabelMemory.Pending);   // não dá para lembrar qual funcionou
    }

    [Fact]
    public async Task Two_online_zebras_without_tsprint_config_are_both_adjusted()
    {
        _fake.Printers.Add(Printer("A", Zd230));
        _fake.Printers.Add(Printer("B", Gc420));
        _fake.Preferences.DevModes["A"] = FakePreferences.NewDevMode("A", 1040, 508);
        _fake.Preferences.DevModes["B"] = FakePreferences.NewDevMode("B", 1040, 508);

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.True(report.Outcome == SequenceOutcome.Succeeded, string.Join(" | ", report.Results.Select(r => r.Message)));
        Assert.Contains(_fake.Raw.Sent, s => s.Printer == "A" && s.Text == "~JC\r\n");          // cada uma na sua linguagem
        Assert.Contains(_fake.Raw.Sent, s => s.Printer == "B" && s.Text == "\r\nxa\r\n");
    }

    // ---------- Selecionar a etiquetadora no TSPrint ----------

    private const string OldTSPrintPrinter = "ZDesigner TLP 2844 (Copiar 5)";
    private static string TSPrintExe => Modules.Printing.PrintingConstants.TSPrintExecutablePath!;

    [Fact]
    public void Changing_the_tsprint_label_printer_keeps_the_rest_of_the_file_identical()
    {
        var updated = TSPrintLabelPrinter.WithPrinter(TSPrintConfig, Zd230);

        Assert.Equal(TSPrintConfig.TrimStart('﻿').Replace(OldTSPrintPrinter, Zd230), updated);
        Assert.Equal(Zd230, TSPrintLabelPrinter.From(updated));
    }

    [Fact]
    public void Folder_named_etiqueta_is_also_the_label_folder()
    {
        var config = TSPrintConfig.Replace("\"etiq\"", "\"Etiqueta\"");

        Assert.Equal(OldTSPrintPrinter, TSPrintLabelPrinter.From(config));
        Assert.Equal(Zd230, TSPrintLabelPrinter.From(TSPrintLabelPrinter.WithPrinter(config, Zd230)));
    }

    [Fact]
    public void Printer_names_with_accents_are_written_like_tsprint_writes_them()
    {
        var updated = TSPrintLabelPrinter.WithPrinter(TSPrintConfig, "Zebra Recepção \"2\"");

        Assert.Contains("""
            "PRINTERNAME":"Zebra Recep\u00E7\u00E3o \"2\""
            """, updated);
        Assert.Equal("Zebra Recepção \"2\"", TSPrintLabelPrinter.From(updated));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("lixo")]
    [InlineData("[{\"ID\":1,\"FOLDER\":\"root\",\"PRINTERNAME\":\"X\"}]")]
    [InlineData("[{\"ID\":3,\"FOLDER\":\"etiq\"}]")]
    public void Tsprint_config_without_label_folder_is_not_changed(string? config) =>
        Assert.Null(TSPrintLabelPrinter.WithPrinter(config, Zd230));

    private void TSPrintPointsToARemovedPrinter()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));          // a única Zebra ligada
        _fake.TSPrintPrinterConfig = TSPrintConfig;        // TSPrint ainda aponta para a "(Copiar 5)", que não existe mais
        _fake.Processes.ExistingFiles.Add(TSPrintExe);
    }

    [Fact]
    public async Task Tsprint_pointing_to_another_printer_is_switched_to_the_zebra_and_reopened()
    {
        TSPrintPointsToARemovedPrinter();

        var report = await RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(Zd230, TSPrintLabelPrinter.From(_fake.TSPrintPrinterConfig));
        Assert.Contains("agora vão para", report.Results[12].Message);
        Assert.Single(_fake.Processes.Closed);
        Assert.Equal([TSPrintExe], _fake.Processes.Started);
        Assert.True(_fake.Processes.TSPrintRunning);
        Assert.Single(_fake.Raw.Sent);   // etiqueta de teste
    }

    [Fact]
    public async Task Tsprint_already_on_the_zebra_is_left_untouched()
    {
        TSPrintPointsToARemovedPrinter();
        _fake.TSPrintPrinterConfig = TSPrintConfig.Replace(OldTSPrintPrinter, Zd230);

        var report = await RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Contains("já imprime", report.Results[12].Message);
        Assert.Equal(0, _fake.TSPrintConfigWrites);
        Assert.Empty(_fake.Processes.Closed);
        Assert.Empty(_fake.Processes.Started);
    }

    [Fact]
    public async Task Closed_tsprint_gets_the_zebra_and_is_opened_once()
    {
        TSPrintPointsToARemovedPrinter();
        _fake.Processes.TSPrintRunning = false;

        var report = await RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(Zd230, TSPrintLabelPrinter.From(_fake.TSPrintPrinterConfig));
        Assert.Empty(_fake.Processes.Closed);
        Assert.Equal([TSPrintExe], _fake.Processes.Started);   // aberto pela etapa "Abrindo o TSPrint"
    }

    [Fact]
    public async Task Misconfigured_flow_also_switches_the_tsprint_label_printer()
    {
        TSPrintPointsToARemovedPrinter();
        _fake.Preferences.DevModes[Zd230] = FakePreferences.NewDevMode(Zd230, 508, 254);

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(Zd230, TSPrintLabelPrinter.From(_fake.TSPrintPrinterConfig));
    }

    [Fact]
    public async Task Tsprint_that_does_not_close_is_not_changed()
    {
        TSPrintPointsToARemovedPrinter();
        _fake.Processes.ClosesSuccessfully = false;

        var report = await RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()));

        Assert.Equal(SequenceOutcome.Failed, report.Outcome);
        Assert.Equal(12, report.FailedStepIndex);
        Assert.Contains("Feche o TSPrint", report.Results[12].Message);
        Assert.Equal(0, _fake.TSPrintConfigWrites);
        Assert.Empty(_fake.Raw.Sent);
    }

    [Fact]
    public async Task Tsprint_config_that_cannot_be_written_fails_and_reopens_tsprint()
    {
        TSPrintPointsToARemovedPrinter();
        _fake.TSPrintConfigReadOnly = true;

        var report = await RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()));

        Assert.Equal(SequenceOutcome.Failed, report.Outcome);
        Assert.Contains("Nada foi alterado", report.Results[12].Message);
        Assert.Equal(TSPrintConfig, _fake.TSPrintPrinterConfig);
        Assert.True(_fake.Processes.TSPrintRunning);
    }

    [Fact]
    public async Task Tsprint_without_label_folder_gets_the_etiq_folder_created()
    {
        TSPrintPointsToARemovedPrinter();
        _fake.TSPrintPrinterConfig = "[{\"ID\":1,\"FOLDER\":\"root\",\"PRINTERNAME\":\"SEC30CDA7FFC122\",\"DOWNLOAD\":\"Sim\",\"PRINT\":\"Sim\"}]";

        var report = await RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(
            "[{\"ID\":1,\"FOLDER\":\"root\",\"PRINTERNAME\":\"SEC30CDA7FFC122\",\"DOWNLOAD\":\"Sim\",\"PRINT\":\"Sim\"}," +
            $"{{\"ID\":2,\"FOLDER\":\"etiq\",\"PRINTERNAME\":\"{Zd230}\",\"DOWNLOAD\":\"Sim\",\"PRINT\":\"Sim\"}}]",
            _fake.TSPrintPrinterConfig);
    }

    // ---------- DEVMODE ----------

    [Fact]
    public void Changing_paper_preserves_driver_private_data()
    {
        var original = FakePreferences.NewDevMode(Zd230, 1040, 508, orientation: 2);
        var changed = new DevMode(original).WithPaper(508, 254, DevMode.OrientationPortrait);

        Assert.Equal(508, changed.PaperWidth);
        Assert.Equal(254, changed.PaperLength);
        Assert.Equal(DevMode.OrientationPortrait, changed.Orientation);
        Assert.Equal(Zd230, changed.DeviceName);
        Assert.Equal(original[220..], changed.ToArray()[220..]);
    }

    [Fact]
    public void Zebra_graphics_go_to_clipart_direct_print_and_zip_keeping_the_rest()
    {
        var foto = FakePreferences.NewZebraDevMode(Zd230, 508, 254, interpolation: 0, transfer: 1, graphicsType: 11);
        Assert.True(ZebraGraphics.IsKnownLayout(foto));
        Assert.False(ZebraGraphics.IsStandard(foto));

        var fixedMode = ZebraGraphics.WithStandard(foto);

        Assert.True(ZebraGraphics.IsStandard(fixedMode));
        Assert.Equal(5u, BitConverter.ToUInt32(fixedMode, 1888));   // Clipart
        Assert.Equal(0u, BitConverter.ToUInt32(fixedMode, 2136));   // impressão direta
        Assert.Equal(2u, BitConverter.ToUInt32(fixedMode, 1872));   // ZIP
        Assert.Equal(0x5A, fixedMode[3000]);
        Assert.Equal(foto.Length, fixedMode.Length);
    }

    [Fact]
    public void Zd220_zpl_factory_settings_go_to_darkness_26_and_direct_thermal_like_the_screen()
    {
        var factory = TlpDevMode("zd220-zpl-padrao-de-fabrica.devmode");
        var screen = TlpDevMode("zd220-zpl-escuridao-26-termico-direto-na-tela.devmode");
        Assert.True(ZebraGraphics.IsKnownLayout(factory));
        Assert.False(ZebraGraphics.IsStandard(factory));
        Assert.StartsWith("escuridão 15, transferência térmica, interpolação Foto", ZebraGraphics.Describe(factory));
        Assert.StartsWith("escuridão 26, térmico direto", ZebraGraphics.Describe(screen));

        var fixedMode = ZebraGraphics.WithStandard(factory);

        Assert.True(ZebraGraphics.IsStandard(fixedMode));
        // Mesmos valores que a tela do driver grava ao escolher 26 e "Térmico direto".
        Assert.Equal(BitConverter.ToUInt32(screen, 3006), BitConverter.ToUInt32(fixedMode, 3006));
        Assert.Equal(BitConverter.ToUInt32(screen, 1836), BitConverter.ToUInt32(fixedMode, 1836));
        Assert.Equal(5u, BitConverter.ToUInt32(fixedMode, 1888));   // Clipart
        var changed = Enumerable.Range(0, factory.Length).Where(i => factory[i] != fixedMode[i]).ToArray();
        Assert.Equal([1836, 1888, 3006, 3007], changed);
    }

    [Fact]
    public void Zpl_darkness_already_26_keeps_the_driver_value()
    {
        var almost = FakePreferences.NewZebraDevMode(Zd230, 508, 254, interpolation: 5, darkness: 867);
        Assert.True(ZebraGraphics.IsStandard(almost));
        Assert.Equal(867u, BitConverter.ToUInt32(ZebraGraphics.WithStandard(almost), 3006));

        var light = FakePreferences.NewZebraDevMode(Zd230, 508, 254, interpolation: 5, darkness: 500, printMode: 0);
        Assert.False(ZebraGraphics.IsStandard(light));
        Assert.Equal(866u, BitConverter.ToUInt32(ZebraGraphics.WithStandard(light), 3006));
        Assert.Equal(1u, BitConverter.ToUInt32(ZebraGraphics.WithStandard(light), 1836));
    }

    [Fact]
    public void Unknown_driver_layout_is_never_touched()
    {
        var other = FakePreferences.NewDevMode(Zd230, 508, 254);   // outro driver: bloco privado diferente
        Assert.False(ZebraGraphics.IsKnownLayout(other));
        Assert.True(ZebraGraphics.IsStandard(other));
        Assert.Equal(other, ZebraGraphics.WithStandard(other));

        var strange = FakePreferences.NewZebraDevMode(Zd230, 508, 254, interpolation: 9);   // fora do esperado
        Assert.False(ZebraGraphics.IsKnownLayout(strange));
        Assert.Equal(strange, ZebraGraphics.WithStandard(strange));
    }

    private const string Tlp2844 = "ZDesigner TLP 2844";

    private static byte[] TlpDevMode(string file) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Data", file));

    [Fact]
    public void Tlp2844_goes_to_darkness_13_dithering_none_and_rotation_with_the_crc_the_driver_accepts()
    {
        var factory = TlpDevMode("tlp2844-padrao-de-fabrica.devmode");
        Assert.True(ZebraGraphics.IsKnownLayout(factory));
        Assert.False(ZebraGraphics.IsStandard(factory));
        Assert.Equal("darkness 7, dithering Smooth, térmico direto, sem rotação 180°", ZebraGraphics.Describe(factory));

        var fixedMode = ZebraGraphics.WithStandard(factory);

        Assert.True(ZebraGraphics.IsStandard(fixedMode));
        Assert.Equal(13u, BitConverter.ToUInt32(fixedMode, 1252));
        Assert.Equal(3u, BitConverter.ToUInt32(fixedMode, 1488));
        Assert.Equal(1, fixedMode[230]);
        // CRC conferido no driver real: com este valor a tela mostrou Darkness 13, None e rotate 180°.
        Assert.Equal(0xC42Cu, BitConverter.ToUInt32(fixedMode, 898));
        var changed = Enumerable.Range(0, factory.Length).Where(i => factory[i] != fixedMode[i]).ToArray();
        Assert.Equal([230, 898, 899, 1252, 1488], changed);
    }

    [Fact]
    public void Tlp2844_already_adjusted_on_screen_is_left_as_is()
    {
        var adjusted = TlpDevMode("tlp2844-ajustada-na-tela.devmode");

        Assert.True(ZebraGraphics.IsStandard(adjusted));
        Assert.Equal(adjusted, ZebraGraphics.WithStandard(adjusted));
        Assert.Equal("darkness 13, dithering None, térmico direto, rotação 180°", ZebraGraphics.Describe(adjusted));
    }

    [Fact]
    public void Crc_matches_the_ccitt_reference_value() =>
        Assert.Equal(0x31C3, ZebraGraphics.Crc16Ccitt("123456789"u8));   // CRC-16/XMODEM

    /// <summary>Lidos dos drivers reais e conferidos na tela deles: todo modelo de Zebra vai para None e térmico direto.</summary>
    [Theory]
    [InlineData("gc420t-epl-padrao-de-fabrica.devmode", 13, 0, 1, 101)]
    [InlineData("gc420t-zpl-padrao-de-fabrica.devmode", 26, 1, 0, 4)]
    [InlineData("zd220-epl-padrao-de-fabrica.devmode", 13, 0, 1, 100)]
    [InlineData("zd230-epl-padrao-de-fabrica.devmode", 13, 0, 1, 150)]
    [InlineData("tlp2844-padrao-de-fabrica.devmode", 13, 0, 1, 83)]
    public void Every_classic_zebra_driver_goes_to_the_wp_standard(string file, int darkness, int media, int rotate, int speed)
    {
        var factory = TlpDevMode(file);
        Assert.True(ZebraGraphics.IsKnownLayout(factory));
        Assert.False(ZebraGraphics.IsStandard(factory));
        Assert.False(ZebraGraphics.IsGraphicsNone(factory));

        var fixedMode = ZebraGraphics.WithStandard(factory);

        Assert.True(ZebraGraphics.IsStandard(fixedMode));
        Assert.Equal(3u, BitConverter.ToUInt32(fixedMode, 1488));
        Assert.Equal((uint)darkness, BitConverter.ToUInt32(fixedMode, 1252));
        Assert.Equal((uint)media, BitConverter.ToUInt32(fixedMode, 1364));
        Assert.Equal((uint)speed, BitConverter.ToUInt32(fixedMode, 1256));
        Assert.Equal(rotate, fixedMode[230]);
    }

    [Fact]
    public void New_zd230_zpl_driver_is_known_too()
    {
        var factory = TlpDevMode("zd230-zpl-padrao-de-fabrica.devmode");
        Assert.True(ZebraGraphics.IsKnownLayout(factory));
        Assert.True(ZebraGraphics.IsStandard(ZebraGraphics.WithStandard(factory)));
    }

    [Theory]
    [InlineData("zd230-zpl-8.6.4-padrao-de-fabrica.devmode")]
    [InlineData("zd220-zpl-8.6.4-padrao-de-fabrica.devmode")]
    public void Driver_8_6_4_gets_the_same_standard_as_the_new_one(string file)
    {
        // Lido do driver oficial 8.6.4.23832 (catálogo da Microsoft); posições vistas mudando cada opção na tela dele.
        var factory = TlpDevMode(file);
        Assert.StartsWith("escuridão 15, transferência térmica, interpolação Foto, impressão direta, gráfico ZIP", ZebraGraphics.Describe(factory));

        var fixedMode = ZebraGraphics.WithStandard(factory);

        Assert.True(ZebraGraphics.IsStandard(fixedMode));
        Assert.StartsWith("escuridão 26, térmico direto, interpolação Clipart, impressão direta, gráfico ZIP", ZebraGraphics.Describe(fixedMode));
        Assert.Equal(0x362u, BitConverter.ToUInt32(fixedMode, 2485));   // o que a tela grava para 26
        Assert.Equal([1526, 1578, 2485, 2486], Enumerable.Range(0, factory.Length).Where(i => factory[i] != fixedMode[i]));
    }

    [Fact]
    public void Keeper_puts_every_zebra_in_none_and_touches_only_the_graphics()
    {
        _fake.Printers.Add(Printer("Zebra A", Gc420));
        _fake.Printers.Add(Printer("Zebra B", Zd230));
        _fake.Printers.Add(Printer("Laser", "HP LaserJet P1005"));
        _fake.Preferences.DevModes["Zebra A"] = TlpDevMode("gc420t-epl-padrao-de-fabrica.devmode");
        _fake.Preferences.DevModes["Zebra B"] = TlpDevMode("zd230-zpl-padrao-de-fabrica.devmode");
        var platform = _fake.Build();

        var changed = ZebraGraphicsKeeper.Apply(platform.Printers, platform.Preferences, new NullLog());

        Assert.Equal(["Zebra A", "Zebra B"], changed);
        var a = _fake.Preferences.DevModes["Zebra A"];
        Assert.Equal(3u, BitConverter.ToUInt32(a, 1488));
        Assert.Equal(7u, BitConverter.ToUInt32(a, 1252));   // escuridão fica como estava
        Assert.Equal(762, new DevMode(a).PaperWidth);       // tamanho também
        Assert.Equal(5u, BitConverter.ToUInt32(_fake.Preferences.DevModes["Zebra B"], 1888));
        Assert.Empty(ZebraGraphicsKeeper.Apply(platform.Printers, platform.Preferences, new NullLog()));   // nada a fazer de novo
    }

    private sealed class NullLog : WPSupportTools.Core.Logging.IAppLog
    {
        public string LogDirectory => "";
        public void Write(WPSupportTools.Core.Logging.LogLevel level, string message) { }
    }

    [Fact]
    public async Task Unknown_driver_is_reported_instead_of_saying_the_graphics_are_fine()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));
        _fake.Preferences.DevModes[Zd230] = FakePreferences.NewDevMode(Zd230, 508, 254);

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.Contains(report.Results, r => r.Message?.Contains("Gráficos não conferidos") == true);
    }

    [Fact]
    public void Other_maker_with_the_same_driver_family_is_not_touched()
    {
        var other = TlpDevMode("tlp2844-padrao-de-fabrica.devmode");
        System.Text.Encoding.ASCII.GetBytes("Outra marca 2824\0\0\0").CopyTo(other, 1700);

        Assert.False(ZebraGraphics.IsKnownLayout(other));
        Assert.Equal(other, ZebraGraphics.WithStandard(other));
    }

    private static ProcedureResult Step(SequenceReport report, MaintenanceSequence sequence, string id) =>
        report.Results[sequence.Steps.ToList().FindIndex(s => s.Id == id)];

    [Fact]
    public async Task Misconfigured_tlp2844_gets_size_and_wp_options()
    {
        _fake.Printers.Add(Printer(Tlp2844, Tlp2844));
        _fake.Preferences.DevModes[Tlp2844] = TlpDevMode("tlp2844-padrao-de-fabrica.devmode");   // 76,2 × 50,8 mm

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        var saved = _fake.Preferences.DevModes[Tlp2844];
        Assert.True(CheckLabelSizeProcedure.IsStandard(saved));
        Assert.Contains("darkness 13, dithering None, térmico direto, rotação 180°", Step(report, LabelSequences.CreateMisconfigured(_fake.Build()), "labels.fix-size").Message);
    }

    [Fact]
    public async Task Misconfigured_graphics_are_fixed_even_with_the_right_size()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));
        _fake.Preferences.DevModes[Zd230] = FakePreferences.NewZebraDevMode(Zd230, 508, 254, interpolation: 0);

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal([Zd230], _fake.Preferences.Writes);
        Assert.True(ZebraGraphics.IsStandard(_fake.Preferences.DevModes[Zd230]));
        Assert.Contains("Clipart", Step(report, LabelSequences.CreateMisconfigured(_fake.Build()), "labels.fix-size").Message);
    }

    // ---------- "Sai desconfigurada" ----------

    [Fact]
    public async Task Misconfigured_size_is_fixed_then_printer_is_calibrated_and_tested()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));
        _fake.Preferences.DevModes[Zd230] = FakePreferences.NewDevMode(Zd230, 1040, 508);   // 104 × 50,8 mm

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal([Zd230], _fake.Preferences.Writes);
        var fixedMode = new DevMode(_fake.Preferences.DevModes[Zd230]);
        Assert.Equal((508, 254), ((int)fixedMode.PaperWidth, (int)fixedMode.PaperLength));
        Assert.Equal(["~JC", "^XA"], _fake.Raw.Sent.Select(s => s.Text.Trim()[..3]));
    }

    [Fact]
    public async Task Standard_size_is_left_untouched()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));
        _fake.Preferences.DevModes[Zd230] = FakePreferences.NewDevMode(Zd230, 508, 254);

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Empty(_fake.Preferences.Writes);
        Assert.Equal(ProcedureOutcome.NotNeeded, report.Results[2].Outcome);
        Assert.Equal(2, _fake.Raw.Sent.Count);
    }

    [Fact]
    public async Task Driver_refusing_the_size_fails_before_calibrating()
    {
        _fake.Printers.Add(Printer(Gc420, Gc420));
        _fake.Preferences.DevModes[Gc420] = FakePreferences.NewDevMode(Gc420, 1040, 508);
        _fake.Preferences.DriverIgnoresSize = true;

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.Equal(SequenceOutcome.Failed, report.Outcome);
        Assert.Equal(ProcedureOutcome.Failure, Step(report, LabelSequences.CreateMisconfigured(_fake.Build()), "labels.fix-size").Outcome);
        Assert.Empty(_fake.Raw.Sent);
    }

    [Fact]
    public async Task Offline_label_printer_stops_without_sending_anything()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230, offline: true));

        var report = await RunAsync(LabelSequences.CreateMisconfigured(_fake.Build()));

        Assert.Equal(SequenceOutcome.Failed, report.Outcome);
        Assert.Equal(0, report.FailedStepIndex);
        Assert.Contains("desligada ou desconectada", report.Results[0].Message);
        Assert.Empty(_fake.Raw.Sent);
        Assert.Empty(_fake.Preferences.Writes);
    }

    // ---------- "Não sai nada" ----------

    [Fact]
    public async Task Not_printing_ignores_stuck_jobs_of_other_printers()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));
        _fake.Jobs.Add(new PrintJobInfo("Brother DCP-T820DW", PrintJobStatus.Error, _fake.Now));

        var report = await RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(ProcedureOutcome.NotNeeded, report.Results[2].Outcome);   // não cancela nada
        Assert.Empty(_fake.Services.Calls);
        Assert.Single(_fake.Raw.Sent);                                          // etiqueta de teste
    }

    [Fact]
    public async Task Not_printing_with_stuck_label_job_asks_admin_only_for_queue_steps()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));
        _fake.Queue.InstalledPrinters.Add(Zd230);
        _fake.Jobs.Add(new PrintJobInfo(Zd230, PrintJobStatus.Error, _fake.Now));
        var elevated = new RecordingElevatedRunner();

        var report = await new SequenceRunner(isElevated: false, elevated)
            .RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()), new DelegateRunEventSink(_events.Add));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal([[4, 5, 6, 7, 8]], elevated.Requests);
        Assert.Equal([Zd230], _fake.Queue.Cancelled);
        Assert.Single(_fake.Raw.Sent);
    }

    [Fact]
    public async Task Not_printing_treats_any_waiting_label_job_as_stuck_and_touches_only_the_label_printer()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));
        _fake.Queue.InstalledPrinters.UnionWith([Zd230, "Brother DCP-T820DW"]);
        _fake.Jobs.Add(new PrintJobInfo(Zd230, PrintJobStatus.None, _fake.Now));                  // parado, sem erro
        _fake.Jobs.Add(new PrintJobInfo("Brother DCP-T820DW", PrintJobStatus.Error, _fake.Now));  // outra impressora
        var elevated = new RecordingElevatedRunner();

        var report = await new SequenceRunner(isElevated: false, elevated)
            .RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()), new DelegateRunEventSink(_events.Add));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal([Zd230], _fake.Queue.Cancelled.Distinct());
        Assert.Single(_fake.Jobs, j => j.PrinterName == "Brother DCP-T820DW");
    }

    [Fact]
    public async Task Not_printing_reports_failure_when_label_queue_is_not_cleared()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));
        _fake.Queue.InstalledPrinters.Add(Zd230);
        _fake.Queue.JobsSurviveCancel = true;
        _fake.Jobs.Add(new PrintJobInfo(Zd230, PrintJobStatus.Error, _fake.Now));

        var report = await new SequenceRunner(isElevated: false, new RecordingElevatedRunner())
            .RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()), new DelegateRunEventSink(_events.Add));

        Assert.Equal(SequenceOutcome.Failed, report.Outcome);
        Assert.Equal(10, report.FailedStepIndex);
        Assert.Contains("não foi limpa", report.Results[10].Message);
        Assert.Equal(ServiceState.Running, _fake.Services.Spooler!.State);
        Assert.Empty(_fake.Raw.Sent);   // não manda etiqueta de teste para fila travada
    }

    [Fact]
    public async Task Not_printing_clears_tsprint_job_whose_spool_file_does_not_show_the_printer()
    {
        // Caso da Assis Brasil: documento do TSPrint preso em "Excluindo, Imprimindo". O .SHD dele tem o nome de
        // mais de uma impressora; antes ele ficava na pasta e voltava ao religar o serviço.
        const string brother = "Brother DCP-T820DW";
        _fake.Printers.Add(Printer(Zd230, Zd230));
        _fake.Queue.InstalledPrinters.UnionWith([Zd230, brother]);
        _fake.Queue.CancelledJobsLiveInSpoolFiles = true;
        _fake.Jobs.Add(new PrintJobInfo(Zd230, PrintJobStatus.Error | PrintJobStatus.Printing | PrintJobStatus.Retained, _fake.Now, 12));
        _fake.AddSpoolFile(12, Zd230, brother);
        _fake.Jobs.Add(new PrintJobInfo(brother, PrintJobStatus.Spooling, _fake.Now, 13));
        _fake.AddSpoolFile(13, brother);

        var report = await new SequenceRunner(isElevated: false, new RecordingElevatedRunner())
            .RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()), new DelegateRunEventSink(_events.Add));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(["FP00013.SHD", "FP00013.SPL"], _fake.SpoolFiles());          // documento da Brother fica
        Assert.Equal(["stop Spooler", "start Spooler"], _fake.Services.Calls);     // resolveu já no primeiro reinício
        Assert.Single(_fake.Jobs, j => j.PrinterName == brother);
        Assert.Contains(_events.OfType<LogEvent>(), e => e.Message.Contains("1 reconhecido(s) pelo número do documento"));
    }

    // ---------- Etiquetadora compartilhada por outro computador ----------

    private const string SharedTlp = @"\\192.168.0.107\ZDesigner TLP 2844";

    private void AddSharedTlpWithStuckQueue()
    {
        _fake.Printers.Add(new InstalledPrinter(SharedTlp, Tlp2844, "IP_192.168.0.107", false, true,
            ServerName: @"\\192.168.0.107", ShareName: "ZDesigner TLP 2844"));
        _fake.Queue.InstalledPrinters.Add(SharedTlp);
        _fake.Queue.JobsSurviveCancel = true;   // cancelar e reiniciar o serviço daqui não limpa
        _fake.Jobs.Add(new PrintJobInfo(SharedTlp, PrintJobStatus.Error, _fake.Now, 4));
        _fake.Preferences.DevModes[SharedTlp] = TlpDevMode("tlp2844-padrao-de-fabrica.devmode");
    }

    private Task<SequenceReport> RunNotPrintingAsync() =>
        new SequenceRunner(isElevated: false, new RecordingElevatedRunner())
            .RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()), new DelegateRunEventSink(_events.Add));

    [Fact]
    public async Task Shared_label_printer_whose_queue_does_not_clear_is_removed_and_connected_again()
    {
        AddSharedTlpWithStuckQueue();
        _fake.Connections.Reachable.Add(@"\\192.168.0.107|ZDesigner TLP 2844");

        var report = await RunNotPrintingAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(["remove " + SharedTlp, "add " + SharedTlp, "default " + SharedTlp], _fake.Connections.Calls);
        Assert.Empty(_fake.Jobs);
        Assert.Contains("Reconectada", report.Results[9].Message);
        // as preferências do usuário somem com a conexão: a etiquetadora volta para o padrão WP
        Assert.True(CheckLabelSizeProcedure.IsStandard(_fake.Preferences.DevModes[SharedTlp]));
    }

    [Fact]
    public async Task Shared_printer_is_not_removed_when_the_computer_sharing_it_does_not_answer()
    {
        AddSharedTlpWithStuckQueue();

        var report = await RunNotPrintingAsync();

        Assert.Equal(SequenceOutcome.Failed, report.Outcome);
        Assert.Equal(9, report.FailedStepIndex);
        Assert.Contains("não foi removida", report.Results[9].Message);
        Assert.Empty(_fake.Connections.Calls);
        Assert.Contains(_fake.Printers, p => p.Name == SharedTlp);
    }

    [Fact]
    public async Task Failure_to_connect_again_says_where_to_connect_by_hand()
    {
        AddSharedTlpWithStuckQueue();
        _fake.Connections.Reachable.Add(@"\\192.168.0.107|ZDesigner TLP 2844");
        _fake.Connections.AddFails = true;

        var report = await RunNotPrintingAsync();

        Assert.Equal(SequenceOutcome.Failed, report.Outcome);
        Assert.Equal(9, report.FailedStepIndex);
        Assert.Equal(["remove " + SharedTlp, "add " + SharedTlp, "add " + SharedTlp], _fake.Connections.Calls);
        Assert.Contains(SharedTlp, report.Results[9].ErrorDetail);
    }

    [Fact]
    public async Task Local_printer_queue_that_does_not_clear_is_never_reconnected()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));
        _fake.Queue.InstalledPrinters.Add(Zd230);
        _fake.Queue.JobsSurviveCancel = true;
        _fake.Jobs.Add(new PrintJobInfo(Zd230, PrintJobStatus.Error, _fake.Now));

        var report = await RunNotPrintingAsync();

        Assert.Equal(ProcedureOutcome.NotNeeded, report.Results[9].Outcome);
        Assert.Equal(10, report.FailedStepIndex);
        Assert.Empty(_fake.Connections.Calls);
    }

    [Fact]
    public void Spool_file_number_is_read_from_both_windows_name_formats()
    {
        Assert.Equal(12u, ClearSpoolFilesProcedure.JobIdOf(new FileInfo("FP00012.SHD")));
        Assert.Equal(7u, ClearSpoolFilesProcedure.JobIdOf(new FileInfo("00007.SHD")));
        Assert.Null(ClearSpoolFilesProcedure.JobIdOf(new FileInfo("FPabc.SHD")));
        Assert.Null(ClearSpoolFilesProcedure.JobIdOf(new FileInfo("FP.SHD")));
    }

    [Fact]
    public async Task Not_printing_with_broken_queue_clears_only_the_label_printer_files()
    {
        _fake.Printers.Add(Printer(Zd230, Zd230));
        _fake.Queue.Unreadable = true;
        _fake.QueueFollowsSpoolFolder = true;
        _fake.AddSpoolJob(Zd230, 3);
        _fake.AddSpoolJob("Brother DCP-T820DW Printer", 4);
        File.WriteAllText(_fake.SpoolPath("00005.SPL"), "resto sem .SHD");

        var report = await new SequenceRunner(isElevated: false, new RecordingElevatedRunner())
            .RunAsync(LabelSequences.CreateNotPrinting(_fake.Build()), new DelegateRunEventSink(_events.Add));

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);              // a fila da Zebra ficou vazia
        Assert.Equal(["00004.SHD", "00004.SPL"], _fake.SpoolFiles());         // documento da Brother não foi tocado
        Assert.Equal(ProcedureOutcome.Success, report.Results[4].Outcome);    // arquivos apagados
        Assert.Single(_fake.Raw.Sent);                                        // etiqueta de teste
    }

    [Fact]
    public void Label_sequences_are_registered_and_offered_as_choices()
    {
        Assert.True(SequenceCatalog.TryCreate(LabelSequences.NotPrintingId, out _));
        Assert.True(SequenceCatalog.TryCreate(LabelSequences.MisconfiguredId, out _));

        var labels = ModuleCatalog.All.SelectMany(m => m.Actions).Single(a => a.Choices is not null);
        Assert.Equal([LabelSequences.NotPrintingId, LabelSequences.MisconfiguredId],
            labels.Choices!.Select(c => c.SequenceId));
    }

    [Theory]
    [InlineData(new[] { 1 }, true)]
    [InlineData(new[] { 4, 5, 6, 7, 8 }, true)]
    [InlineData(new[] { 0 }, false)]
    [InlineData(new[] { 9 }, false)]
    [InlineData(new[] { 12 }, false)]
    public void Elevated_process_accepts_only_queue_steps_of_label_sequence(int[] steps, bool expected)
    {
        Assert.True(SequenceCatalog.TryCreate(LabelSequences.NotPrintingId, out var sequence));
        Assert.Equal(expected,
            new WorkerArguments(LabelSequences.NotPrintingId, steps, "WPSupportTools-00000000000000000000000000000000", 1)
                .StepsAreValidFor(sequence));
    }

    private sealed class RecordingElevatedRunner : IElevatedStepRunner
    {
        public List<int[]> Requests { get; } = [];

        public async Task<IReadOnlyList<ProcedureResult>> RunAsync(
            MaintenanceSequence sequence, IReadOnlyList<int> stepIndices, IReadOnlyDictionary<string, string> state,
            IRunEventSink sink, CancellationToken ct)
        {
            Requests.Add([.. stepIndices]);
            return await new SequenceRunner(isElevated: true).RunStepsAsync(sequence, stepIndices, sink, ct, state);
        }
    }
}
