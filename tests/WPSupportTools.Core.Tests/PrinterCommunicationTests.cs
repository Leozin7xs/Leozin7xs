using WPSupportTools.Core.Execution;
using WPSupportTools.Core.Modules;
using WPSupportTools.Core.Modules.Printing;
using WPSupportTools.Core.Modules.Printing.Correction;
using WPSupportTools.Core.Modules.Printing.Correction.Procedures;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Tests;

/// <summary>A comunicação entre o PC e a impressora A4: USB, rede e compartilhada por outro PC.</summary>
public sealed class PrinterCommunicationTests : IDisposable
{
    private const int Communication = 8, BringOnline = 9, TSPrintPrinter = 11;

    private readonly FakePlatform _fake = new();
    private readonly PrinterNetwork _network = new();
    private readonly FakeOnline _online;

    public PrinterCommunicationTests()
    {
        _online = new(_fake);
        BringPrinterOnlineProcedure.RefreshDelay = TimeSpan.Zero;
    }

    public void Dispose() => _fake.Dispose();

    private static InstalledPrinter Net(string name, string address, bool offline = false, bool isDefault = false) =>
        new(name, "HP Universal Printing PCL 6", "IP_" + address, offline, isDefault, PortAddress: address);

    private static InstalledPrinter Usb(string name, bool linked, bool offline = false, bool isDefault = false) =>
        new(name, "Brother DCP-T830DW series", "USB001", offline, isDefault, UsbConnected: linked);

    private static InstalledPrinter Shared(string name, string server) =>
        new($@"\\{server}\{name}", "Samsung Universal Print Driver", "USB001", false, true, ServerName: $@"\\{server}", ShareName: name);

    private PlatformServices Platform() => _fake.Build() with { Network = _network, Online = _online };

    private Task<SequenceReport> RunAsync() =>
        new SequenceRunner(isElevated: true).RunAsync(PrintingFixSequence.Create(Platform()), new DelegateRunEventSink(_ => { }));

    private async Task<string> FailureAsync()
    {
        var report = await RunAsync();
        Assert.Equal(Communication, report.FailedStepIndex);
        Assert.Equal(0, _fake.TSPrintConfigWrites);
        // A tela mostra o motivo e o que fazer, com "Testar de novo", em vez de "não foi possível concluir".
        var verdict = Verdict.From(PrintingFixSequence.Create(Platform()), report);
        Assert.NotNull(verdict);
        Assert.StartsWith(verdict.Title, report.Results[Communication].Message);
        Assert.Contains("teste de novo", verdict.Message);
        return $"{verdict.Title} {verdict.Message}";
    }

    [Fact]
    public async Task Network_printer_that_answers_is_fine()
    {
        _fake.Printers.Add(Net("HP", "192.168.0.50"));
        _network.Open.Add(("192.168.0.50", 9100));

        var report = await RunAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Contains("Respondeu: HP", report.Results[Communication].Message);
        Assert.Equal(ProcedureOutcome.NotNeeded, report.Results[BringOnline].Outcome);
    }

    [Fact]
    public async Task Network_printer_that_does_not_answer_says_so_even_if_windows_thinks_it_is_ready()
    {
        _fake.Printers.Add(Net("HP", "192.168.0.50"));
        Assert.Contains("não responde na rede", await FailureAsync());
    }

    [Fact]
    public async Task Printer_that_wakes_up_on_the_second_try_is_fine()
    {
        _fake.Printers.Add(Net("HP", "192.168.0.50"));
        _network.Open.Add(("192.168.0.50", 9100));
        _network.SleepingTries = PrinterLink.PrintPorts.Length;
        Assert.Equal(SequenceOutcome.Succeeded, (await RunAsync()).Outcome);
    }

    [Fact]
    public async Task Computer_without_network_is_not_blamed_on_the_printer()
    {
        _fake.Printers.Add(Net("HP", "192.168.0.50"));
        _network.Adapters.Clear();
        Assert.StartsWith("Este computador está sem rede", await FailureAsync());
    }

    [Fact]
    public async Task Usb_printer_without_the_device_says_off_or_loose_cable()
    {
        _fake.Printers.Add(Usb("Brother", linked: false));
        Assert.Contains("desligada ou com o cabo solto", await FailureAsync());
    }

    [Fact]
    public async Task Shared_printer_blames_the_computer_that_shares_it()
    {
        _fake.Printers.Add(Shared("Samsung", "192.168.0.107"));
        Assert.Contains("O computador que compartilha", await FailureAsync());

        _network.Open.Add(("192.168.0.107", 445));
        Assert.Equal(SequenceOutcome.Succeeded, (await RunAsync()).Outcome);
    }

    [Fact]
    public async Task Address_that_answers_but_does_not_print_only_counts_when_windows_also_complains()
    {
        _network.Pings.Add("192.168.0.50");
        _fake.Printers.Add(Net("HP", "192.168.0.50"));
        Assert.Equal(SequenceOutcome.Succeeded, (await RunAsync()).Outcome);

        _fake.Printers[0] = Net("HP", "192.168.0.50", offline: true);
        Assert.Contains("endereço dela na rede pode ter mudado", await FailureAsync());
        Assert.Empty(_online.Asked);
    }

    [Fact]
    public async Task Printer_without_a_known_address_keeps_what_windows_says()
    {
        _fake.Printers.Add(new("Brother", "Microsoft IPP Class Driver", "WSD-2bd4239d", false, true));
        var report = await RunAsync();
        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(ProcedureOutcome.NotNeeded, report.Results[Communication].Outcome);
    }

    [Fact]
    public async Task Printer_found_by_windows_only_counts_as_silent_when_windows_also_complains()
    {
        var printer = new InstalledPrinter("Samsung", "Microsoft IPP Class Driver", "WSD-14a26071", false, true, DiscoveredAddress: "192.168.1.82");
        _fake.Printers.Add(printer);
        Assert.Equal(SequenceOutcome.Succeeded, (await RunAsync()).Outcome);

        _fake.Printers[0] = printer with { IsOffline = true };
        Assert.Contains("não responde na rede", await FailureAsync());

        _network.Open.Add(("192.168.1.82", 631));
        Assert.Contains("de volta para online", (await RunAsync()).Results[BringOnline].Message);
    }

    [Theory]
    [InlineData("192.168.1.82", "http://192.168.1.82:631/ipp/print", null)]
    [InlineData("192.168.1.247", "http://[fe80::1%11]:80/WebServices/Device", "192.168.1.247")]
    [InlineData("fe80::1%11", "http://[fe80::1]:631/ipp/print", "http://[fe80::1%11]:80/WebServices/Device")]
    [InlineData("impressora.local", "http://impressora.local:631/ipp/print", null)]
    [InlineData(null, "http://[fe80::1]:631/ipp/print", "Sala da coleta")]
    public void Address_found_by_windows_prefers_ipv4(string? expected, string? first, string? second) =>
        Assert.Equal(expected, DiscoveredPrinterAddress.Best([first, second]));

    [Fact]
    public async Task Silent_printer_in_tsprint_is_replaced_by_the_one_that_answers()
    {
        _fake.Printers.AddRange([Net("HP", "192.168.0.50", isDefault: true), Usb("Brother", linked: true)]);
        _fake.TSPrintPrinterConfig = """[{"ID":1,"FOLDER":"root","PRINTERNAME":"HP","DOWNLOAD":"Sim","PRINT":"Sim"}]""";
        _fake.Processes.ExistingFiles.Add(PrintingConstants.TSPrintExecutablePath!);

        var report = await RunAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Contains("Brother", report.Results[TSPrintPrinter].Message);
        Assert.Equal("Brother", TSPrintFolderPrinter.PrinterOf(_fake.TSPrintPrinterConfig, PrintingConstants.TSPrintDocumentFolders));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Printer_that_answers_but_windows_marks_offline_comes_back_online(bool usb)
    {
        _fake.Printers.Add(usb ? Usb("P", linked: true, offline: true) : Net("P", "192.168.0.50", offline: true));
        _network.Open.Add(("192.168.0.50", 9100));

        var report = await RunAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(["P"], _online.Asked);
        Assert.Contains("de volta para online", report.Results[BringOnline].Message);
    }

    [Fact]
    public async Task Offline_that_does_not_go_away_is_tried_twice_and_then_reported()
    {
        _fake.Printers.Add(Usb("P", linked: true, offline: true));
        _online.Works = false;

        var report = await RunAsync();

        Assert.Equal(BringOnline, report.FailedStepIndex);
        Assert.Equal(["P", "P"], _online.Asked);
    }

    [Fact]
    public void The_service_accepts_the_online_step_but_no_printer_name_from_the_interface()
    {
        Assert.True(SequenceCatalog.TryCreate(PrintingFixSequence.Id, out var sequence));
        Assert.Equal("printing.bring-online", sequence.Steps[BringOnline].Id);
        Assert.True(ElevatedRequest.StepsAreValid(sequence, [BringOnline], new Dictionary<string, string>()));
        Assert.False(ElevatedRequest.StepsAreValid(sequence, [Communication], new Dictionary<string, string>()));
        Assert.False(ElevatedRequest.StepsAreValid(sequence, [BringOnline],
            new Dictionary<string, string> { [PrintingState.FalseOffline] = "HP" }));
    }

    // ---------- Fila em pausa ----------

    [Fact]
    public async Task Paused_queue_is_resumed_even_though_nothing_shows_an_error()
    {
        _fake.Printers.Add(Usb("Brother", linked: true) with { IsPaused = true });
        _fake.Jobs.Add(new PrintJobInfo("Brother", PrintJobStatus.None, _fake.Now.AddMinutes(-20), 5));

        var report = await RunAsync();

        Assert.Contains("em pausa", report.Results[Communication].Message);
        Assert.Equal("Brother: tirada da pausa.", report.Results[BringOnline].Message);
        Assert.False(_fake.Printers.Single().IsPaused);
        Assert.Empty(_fake.Queue.Cancelled);   // o documento que esperava sai; não é apagado
    }

    [Fact]
    public async Task Paused_label_printer_and_shared_printer_are_left_alone_by_the_a4_button()
    {
        _fake.Printers.Add(Usb("Brother", linked: true) with { IsPaused = true });
        _fake.Printers.Add(new("Zebra", "ZDesigner ZD220-203dpi ZPL", "USB002", false, false, UsbConnected: true, IsPaused: true));
        _fake.Printers.Add(Shared("Samsung", "192.168.0.107") with { IsPaused = true });
        _network.Open.Add(("192.168.0.107", 445));

        await RunAsync();

        Assert.Equal(["Brother"], _online.Asked);
    }

    [Fact]
    public async Task Printer_that_stays_paused_is_not_reported_as_fixed()
    {
        _fake.Printers.Add(Usb("Brother", linked: true) with { IsPaused = true });
        _online.Works = false;

        var report = await RunAsync();

        Assert.Equal(BringOnline, report.FailedStepIndex);
        Assert.Contains("em pausa", report.Results[BringOnline].Message);
    }

    private sealed class FakeOnline(FakePlatform owner) : IPrinterOnline
    {
        public List<string> Asked { get; } = [];
        public bool Works { get; set; } = true;

        public bool BringOnline(InstalledPrinter printer)
        {
            Asked.Add(printer.Name);
            if (Works)
                owner.Printers[owner.Printers.IndexOf(printer)] = printer with { IsOffline = false };
            return Works;
        }

        public bool Resume(InstalledPrinter printer)
        {
            Asked.Add(printer.Name);
            if (Works)
                owner.Printers[owner.Printers.IndexOf(printer)] = printer with { IsPaused = false };
            return Works;
        }
    }

    private sealed class PrinterNetwork : INetworkProbe
    {
        private int _tries;
        public List<NetworkAdapter> Adapters { get; } = [new("Realtek", false, "192.168.0.1")];
        public HashSet<(string, int)> Open { get; } = [];
        public HashSet<string> Pings { get; } = [];
        public int SleepingTries { get; set; }

        public IReadOnlyList<NetworkAdapter> ConnectedAdapters() => Adapters;
        public Task<PingStats> PingAsync(string address, int count, CancellationToken ct) =>
            Task.FromResult(new PingStats(count, Pings.Contains(address) ? count : 0, 1));
        public Task<bool> ConnectsAsync(string host, int port, CancellationToken ct) =>
            Task.FromResult(++_tries > SleepingTries && Open.Contains((host, port)));
        public Task<bool> ResolvesAsync(string host, CancellationToken ct) => throw new NotSupportedException();
        public Task<WebCheck> CheckWebAsync(CancellationToken ct) => throw new NotSupportedException();
        public Task<double?> DownloadMbpsAsync(TimeSpan duration, CancellationToken ct) => throw new NotSupportedException();
        public Task<double?> UploadMbpsAsync(TimeSpan duration, CancellationToken ct) => throw new NotSupportedException();
    }
}
