using System.Diagnostics;
using WPSupportTools.Core.Execution;
using WPSupportTools.Core.Modules;
using WPSupportTools.Core.Modules.Computer;
using WPSupportTools.Core.Modules.Network;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Tests;

internal sealed class FakeNetwork : INetworkProbe
{
    public List<NetworkAdapter> Adapters { get; } = [new("Realtek", false, "192.168.0.1")];
    public WebCheck Web { get; set; } = WebCheck.Online;
    public bool Names { get; set; } = true;
    public bool PublicAddresses { get; set; } = true;
    public bool Site { get; set; } = true;
    public bool UnilabServer { get; set; } = true;
    public PingStats Gateway { get; set; } = new(20, 20, 1);
    public PingStats Internet { get; set; } = new(20, 20, 15);
    public double? Download { get; set; } = 48;
    public double? Upload { get; set; } = 20;

    public IReadOnlyList<NetworkAdapter> ConnectedAdapters() => Adapters;
    public Task<PingStats> PingAsync(string address, int count, CancellationToken ct) =>
        Task.FromResult(address == "192.168.0.1" ? Gateway : Internet);
    public Task<bool> ResolvesAsync(string host, CancellationToken ct) => Task.FromResult(Names);
    public Task<bool> ConnectsAsync(string host, int port, CancellationToken ct) => Task.FromResult(
        host == NetworkConstants.UnilabHost ? UnilabServer :
        NetworkConstants.PublicAddresses.Contains(host) ? PublicAddresses : Site);
    public Task<WebCheck> CheckWebAsync(CancellationToken ct) => Task.FromResult(Web);
    public Task<double?> DownloadMbpsAsync(TimeSpan duration, CancellationToken ct) => Task.FromResult(Download);
    public Task<double?> UploadMbpsAsync(TimeSpan duration, CancellationToken ct) => Task.FromResult(Upload);

    public void Down()
    {
        Web = WebCheck.Unreachable;
        Names = PublicAddresses = Site = UnilabServer = false;
    }
}

internal sealed class FakeHealth : IComputerHealth
{
    public const long GB = 1024L * 1024 * 1024;
    public TimeSpan Up { get; set; } = TimeSpan.FromDays(1);
    public bool Pending { get; set; }
    public MemoryInfo Mem { get; set; } = new(8 * GB, 4 * GB);
    public DiskSpace Space { get; set; } = new(240 * GB, 100 * GB);
    public DiskHardware Hardware { get; set; } = new(false, false);
    public LoadSample Load { get; set; } = new(10, []);

    public TimeSpan Uptime() => Up;
    public bool RestartPending() => Pending;
    public MemoryInfo Memory() => Mem;
    public DiskSpace SystemDisk() => Space;
    public Task<DiskHardware> SystemDiskHardwareAsync(CancellationToken ct) => Task.FromResult(Hardware);
    public Task<LoadSample> SampleLoadAsync(TimeSpan duration, CancellationToken ct) => Task.FromResult(Load);
}

internal sealed class FakeCleanup : ICleanupFolders
{
    public List<CleanupTarget> UserTargets { get; } = [];
    public IReadOnlyList<CleanupTarget> User() => UserTargets;
    public IReadOnlyList<CleanupTarget> Windows(bool restartPending) => [];
}

public sealed class NetworkTestTests : IDisposable
{
    private readonly FakePlatform _fake = new();
    private readonly FakeNetwork _network = new();

    public void Dispose() => _fake.Dispose();

    private async Task<(SequenceReport Report, Verdict Verdict, MaintenanceSequence Sequence)> RunAsync()
    {
        // Só as etapas de rede, que no app são o fim do "Computador lento ou travando".
        var sequence = new MaintenanceSequence("teste.rede", "Testando a internet…", NetworkSteps.All(_fake.Build() with { Network = _network }))
        {
            Diagnosis = new DiagnosisTexts(Finding.NetworkArea, "A internet está funcionando bem", "Chame o suporte."),
        };
        var report = await new SequenceRunner(isElevated: false).RunAsync(sequence, new DelegateRunEventSink(_ => { }));
        return (report, Verdict.From(sequence, report)!, sequence);
    }

    private static string FailedStep(SequenceReport report, MaintenanceSequence sequence) => sequence.Steps[report.FailedStepIndex!.Value].Id;

    [Fact]
    public async Task Good_internet_says_so_with_the_speed()
    {
        var (report, verdict, _) = await RunAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal(FindingLevel.Info, verdict.Level);
        Assert.Equal("A internet está funcionando bem", verdict.Title);
        Assert.Contains("48 Mbps de download e 20 Mbps de envio", verdict.Message);
    }

    [Fact]
    public async Task No_cable_is_found_first_and_nothing_else_is_tested()
    {
        _network.Adapters.Clear();
        _network.Down();

        var (report, verdict, sequence) = await RunAsync();

        Assert.Equal("network.link", FailedStep(report, sequence));
        Assert.Equal("Este computador está sem rede", verdict.Title);
        Assert.Contains("cabo", verdict.Message);
        Assert.All(report.Results.Skip(1), r => Assert.Equal(ProcedureOutcome.NotNeeded, r.Outcome));
    }

    [Fact]
    public async Task No_address_from_the_router_is_reported()
    {
        _network.Adapters[0] = new("Realtek", false, null);
        var (_, verdict, _) = await RunAsync();
        Assert.Equal("O roteador não deu endereço para este computador", verdict.Title);
    }

    [Fact]
    public async Task Router_answers_but_no_internet_points_to_the_provider()
    {
        _network.Down();
        var (report, verdict, sequence) = await RunAsync();

        Assert.Equal("network.internet", FailedStep(report, sequence));
        Assert.Equal("A unidade está sem internet", verdict.Title);
        Assert.Contains("operadora", verdict.Message);
    }

    [Fact]
    public async Task Silent_router_without_internet_points_to_the_router()
    {
        _network.Down();
        _network.Gateway = new(4, 0, 0);
        var (_, verdict, _) = await RunAsync();
        Assert.Equal("O roteador não está respondendo", verdict.Title);
    }

    [Fact]
    public async Task Silent_router_with_internet_is_not_a_problem()
    {
        _network.Gateway = new(4, 0, 0);
        var (report, _, _) = await RunAsync();
        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
    }

    [Fact]
    public async Task Broken_dns_is_told_apart_from_no_internet()
    {
        _network.Web = WebCheck.Unreachable;
        _network.Names = _network.Site = false;
        var (_, verdict, _) = await RunAsync();
        Assert.Contains("DNS", verdict.Title);
    }

    [Fact]
    public async Task Blocked_windows_test_site_does_not_mean_no_internet()
    {
        _network.Web = WebCheck.Intercepted;
        var (report, _, _) = await RunAsync();
        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
    }

    [Fact]
    public async Task Login_page_of_the_network_is_reported()
    {
        _network.Web = WebCheck.Intercepted;
        _network.Site = false;
        var (_, verdict, _) = await RunAsync();
        Assert.Equal("A rede está bloqueando a internet", verdict.Title);
    }

    [Fact]
    public async Task Unilab_server_down_still_measures_the_speed()
    {
        _network.UnilabServer = false;
        var (report, verdict, sequence) = await RunAsync();

        Assert.Equal("network.unilab", FailedStep(report, sequence));
        Assert.Contains("UniLab", verdict.Title);
        Assert.Equal(ProcedureOutcome.Success, report.Results[^1].Outcome);
        Assert.Contains("48 Mbps", verdict.Message);
    }

    [Theory]
    [InlineData(3.0, 20.0, "A internet está lenta: 3,0 Mbps")]
    [InlineData(48.0, 0.5, "A internet está lenta: 0,5 Mbps de envio")]
    public async Task Slow_internet_is_reported(double download, double upload, string title)
    {
        _network.Download = download;
        _network.Upload = upload;
        var (report, verdict, sequence) = await RunAsync();

        Assert.Equal("network.speed", FailedStep(report, sequence));
        Assert.Equal(title, verdict.Title);
    }

    [Fact]
    public async Task Drops_before_the_router_point_to_the_cable()
    {
        _network.Internet = new(20, 15, 20);
        _network.Gateway = new(20, 15, 2);
        var (_, verdict, _) = await RunAsync();
        Assert.Equal("A internet está caindo (25% de perda)", verdict.Title);
        Assert.Contains("cabo de rede", verdict.Message);
    }

    [Fact]
    public async Task Drops_after_the_router_point_to_the_provider()
    {
        _network.Internet = new(20, 15, 20);
        var (_, verdict, _) = await RunAsync();
        Assert.Contains("operadora", verdict.Message);
    }

    [Fact]
    public async Task Blocked_ping_and_unavailable_speed_test_are_not_a_problem()
    {
        _network.Internet = new(20, 0, 0);
        _network.Download = _network.Upload = null;
        var (report, verdict, _) = await RunAsync();
        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Contains("não foi possível medir", verdict.Message);
    }

    [Fact]
    public void Network_test_never_asks_for_administrator() =>
        Assert.DoesNotContain(NetworkSteps.All(PlatformServices.Windows), s => s.RequiresElevation);

    [Fact]
    public void The_internet_is_tested_by_the_slow_computer_button_and_has_no_button_of_its_own()
    {
        Assert.Contains(ComputerModule.CreateSlow().Steps, s => s.Id == "network.speed");
        Assert.DoesNotContain(ModuleCatalog.All, m => m.Id == "network");
        Assert.False(SequenceCatalog.TryCreate("network.test", out _));
    }
}

public sealed class SlowComputerTests : IDisposable
{
    private readonly FakePlatform _fake = new();
    private readonly FakeNetwork _network = new();
    private readonly FakeHealth _health = new();
    private readonly FakeCleanup _cleanup = new();

    public void Dispose() => _fake.Dispose();

    private async Task<(SequenceReport Report, Verdict Verdict, MaintenanceSequence Sequence)> RunAsync(IElevatedStepRunner? elevated = null)
    {
        var sequence = ComputerModule.CreateSlow(_fake.Build() with { Network = _network, Health = _health, Cleanup = _cleanup });
        var report = await new SequenceRunner(isElevated: false, elevated).RunAsync(sequence, new DelegateRunEventSink(_ => { }));
        return (report, Verdict.From(sequence, report)!, sequence);
    }

    [Fact]
    public async Task Healthy_computer_says_nothing_is_wrong()
    {
        var (report, verdict, _) = await RunAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal("Não achei nada de errado neste computador", verdict.Title);
        Assert.False(verdict.SuggestRestart);
        Assert.Contains("48 Mbps", verdict.Message);
    }

    [Fact]
    public async Task Healthy_computer_with_slow_internet_blames_the_internet()
    {
        _network.Download = 3;
        var (_, verdict, _) = await RunAsync();

        Assert.Equal("A internet está lenta: 3,0 Mbps", verdict.Title);
        Assert.StartsWith("O computador está bem", verdict.Message);
    }

    [Theory]
    [InlineData(10, false)]
    [InlineData(1, true)]
    public async Task Many_days_on_or_a_pending_update_offers_the_restart(int days, bool pending)
    {
        _health.Up = TimeSpan.FromDays(days);
        _health.Pending = pending;
        var (report, verdict, _) = await RunAsync();

        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
        Assert.Equal("Reinicie o computador", verdict.Title);
        Assert.Equal(FindingLevel.Attention, verdict.Level);
        Assert.True(verdict.SuggestRestart);
    }

    [Fact]
    public async Task Little_memory_and_old_hard_drive_tell_the_support()
    {
        _health.Mem = new((long)(3.9 * FakeHealth.GB), FakeHealth.GB);
        _health.Hardware = new(true, false);
        var (_, verdict, _) = await RunAsync();

        Assert.Equal("Este computador tem pouca memória (4 GB)", verdict.Title);
        Assert.Contains("HD antigo", verdict.Message);
        Assert.Equal(FindingLevel.Attention, verdict.Level);
    }

    [Fact]
    public async Task Failing_disk_comes_before_everything_else()
    {
        _health.Up = TimeSpan.FromDays(30);
        _health.Hardware = new(true, true);
        var (report, verdict, sequence) = await RunAsync();

        Assert.Equal("computer.disk", sequence.Steps[report.FailedStepIndex!.Value].Id);
        Assert.Equal("O disco deste computador está com defeito", verdict.Title);
        Assert.Equal(FindingLevel.Problem, verdict.Level);
        Assert.All(report.Results.Skip(6), r => Assert.Equal(ProcedureOutcome.Success, r.Outcome));   // a internet é testada mesmo assim
    }

    [Theory]
    [InlineData(2, FindingLevel.Problem, "O disco está cheio")]
    [InlineData(8, FindingLevel.Attention, "O disco está quase cheio")]
    public async Task Full_disk_is_reported(int freeGB, FindingLevel level, string title)
    {
        _health.Space = new(120 * FakeHealth.GB, freeGB * FakeHealth.GB);
        var (_, verdict, _) = await RunAsync();
        Assert.Equal((level, title), (verdict.Level, verdict.Title));
    }

    [Fact]
    public async Task Unknown_disk_type_is_not_reported_as_a_problem()
    {
        _health.Hardware = new(null, null);
        var (_, verdict, _) = await RunAsync();
        Assert.Equal(FindingLevel.Info, verdict.Level);
    }

    [Fact]
    public async Task Heavy_program_is_named_and_not_closed()
    {
        _health.Load = new(60, [new("chrome", 45, FakeHealth.GB), new("outro", 2, 0)]);
        var (_, verdict, _) = await RunAsync();
        Assert.Equal("Google Chrome está pesando", verdict.Title);
        Assert.Contains("45% do processador", verdict.Message);
    }

    [Fact]
    public async Task Busy_processor_without_a_visible_culprit_is_windows_itself()
    {
        _health.Load = new(95, [new("chrome", 3, 0)]);
        var (_, verdict, _) = await RunAsync();
        Assert.Equal("O Windows está ocupado", verdict.Title);
    }

    [Fact]
    public async Task Without_the_service_the_windows_cleanup_is_skipped_and_never_asks_for_a_password()
    {
        var elevated = new CountingElevatedRunner();
        var (report, _, _) = await RunAsync(elevated);
        Assert.Equal(0, elevated.Calls);
        Assert.Equal(ProcedureOutcome.NotNeeded, report.Results[4].Outcome);
    }

    [Fact]
    public async Task With_the_service_only_the_windows_cleanup_goes_to_it()
    {
        _fake.Services.SupportService = new("WPSupportToolsSvc", "WP Support Tools", ServiceState.Running, false, []);
        var elevated = new CountingElevatedRunner();
        var (report, _, _) = await RunAsync(elevated);

        Assert.Equal([4], elevated.Steps);
        Assert.Equal(SequenceOutcome.Succeeded, report.Outcome);
    }

    [Theory]
    [InlineData(ProcedureOutcome.Failure)]
    [InlineData(ProcedureOutcome.ElevationRequired)]
    public async Task Failed_windows_cleanup_never_looks_like_everything_is_fine(ProcedureOutcome outcome)
    {
        _fake.Services.SupportService = new("WPSupportToolsSvc", "WP Support Tools", ServiceState.Running, false, []);
        var (report, verdict, _) = await RunAsync(new CountingElevatedRunner { Outcome = outcome });

        Assert.Equal(FindingLevel.Problem, verdict.Level);
        Assert.Equal("Não foi possível terminar o teste", verdict.Title);
        Assert.Equal(ProcedureOutcome.Success, report.Results[^1].Outcome);   // o resto foi testado mesmo assim
    }

    [Fact]
    public void The_service_accepts_only_the_windows_cleanup_step()
    {
        Assert.True(SequenceCatalog.TryCreate(ComputerModule.SlowId, out var sequence));
        var elevated = sequence.Steps.Select((s, i) => (s, i)).Where(x => x.s.RequiresElevation).ToList();

        Assert.Equal("computer.clean-windows", Assert.Single(elevated).s.Id);
        Assert.Empty(sequence.TransferableStateKeys);   // nenhum caminho de pasta vem da interface
        var none = new Dictionary<string, string>();
        Assert.True(ElevatedRequest.StepsAreValid(sequence, [4], none));
        Assert.False(ElevatedRequest.StepsAreValid(sequence, [3], none));
        Assert.False(ElevatedRequest.StepsAreValid(sequence, [4], new Dictionary<string, string> { ["folder"] = @"C:\Users" }));
    }

    [Fact]
    public void Corrections_have_no_verdict()
    {
        var sequence = new MaintenanceSequence("test.fix", "Teste", [FakeProcedure.Ok("a")]);
        Assert.Null(Verdict.From(sequence, new SequenceReport("test.fix", SequenceOutcome.Succeeded, [])));
    }

    private sealed class CountingElevatedRunner : IElevatedStepRunner
    {
        public int Calls { get; private set; }
        public List<int> Steps { get; } = [];
        public ProcedureOutcome Outcome { get; init; } = ProcedureOutcome.Success;

        public Task<IReadOnlyList<ProcedureResult>> RunAsync(MaintenanceSequence sequence, IReadOnlyList<int> stepIndices,
            IReadOnlyDictionary<string, string> state, IRunEventSink sink, CancellationToken cancellationToken)
        {
            Calls++;
            Steps.AddRange(stepIndices);
            return Task.FromResult<IReadOnlyList<ProcedureResult>>(
                stepIndices.Select(_ => new ProcedureResult(Outcome, "resultado")).ToList());
        }
    }
}

public sealed class TempCleanerTests : IDisposable
{
    private static readonly DateTime Now = DateTime.Now;
    private readonly string _root = Path.Combine(Path.GetTempPath(), "wpst-clean-" + Guid.NewGuid().ToString("N"));
    private string Temp => Path.Combine(_root, "Temp");

    public TempCleanerTests() => Directory.CreateDirectory(Temp);

    public void Dispose()
    {
        // Primeiro o atalho (só ele), depois o resto.
        var link = Path.Combine(Temp, "link");
        if (Directory.Exists(link) && File.GetAttributes(link).HasFlag(FileAttributes.ReparsePoint))
            Directory.Delete(link);
        Directory.Delete(_root, recursive: true);
    }

    private string Add(string relative, int ageDays, string? root = null)
    {
        var path = Path.Combine(root ?? Temp, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllText(path, "0123456789");
        Age(new FileInfo(path), ageDays);
        return path;
    }

    private static void Age(FileSystemInfo entry, int days)
    {
        entry.CreationTime = Now.AddDays(-days);
        entry.LastWriteTime = Now.AddDays(-days);
    }

    private CleanupResult Clean(bool recursive = true, TimeSpan? budget = null) =>
        TempCleaner.Clean([new CleanupTarget(Temp, recursive, TimeSpan.FromDays(7))], Now, budget ?? TimeSpan.FromMinutes(1), CancellationToken.None);

    [Fact]
    public void Deletes_only_old_files_and_reports_the_space()
    {
        var old = Add("velho.tmp", 30);
        var recent = Add("novo.tmp", 1);

        var result = Clean();

        Assert.False(File.Exists(old));
        Assert.True(File.Exists(recent));
        Assert.Equal(10, result.FreedBytes);
        Assert.Equal(1, result.Deleted);
    }

    [Fact]
    public void File_recently_copied_stays_even_if_its_content_is_old()
    {
        var path = Add("copiado.tmp", 30);
        File.SetCreationTime(path, Now.AddDays(-1));
        Clean();
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Old_folders_go_when_empty_and_the_listed_folder_itself_stays()
    {
        Add(@"pasta\velho.tmp", 30);
        Age(new DirectoryInfo(Path.Combine(Temp, "pasta")), 30);

        Clean();

        Assert.False(Directory.Exists(Path.Combine(Temp, "pasta")));
        Assert.True(Directory.Exists(Temp));
    }

    [Fact]
    public void Non_recursive_folder_never_opens_subfolders()
    {
        var inside = Add(@"pasta\velho.tmp", 30);
        var loose = Add("solto.tmp", 30);

        Clean(recursive: false);

        Assert.True(File.Exists(inside));
        Assert.False(File.Exists(loose));
    }

    [Theory]
    [InlineData(".net")]
    [InlineData("TSPrint_cache")]
    [InlineData("UniLab")]
    public void Folders_of_the_programs_in_use_stay(string folder)
    {
        var path = Add(folder + @"\velho.tmp", 30);
        Clean();
        Assert.True(File.Exists(path));
    }

    [Fact]
    public void Never_follows_a_folder_link()
    {
        var outside = Add(@"documento.txt", 30, Path.Combine(_root, "Documentos"));
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe",
                   $"/c mklink /J \"{Path.Combine(Temp, "link")}\" \"{Path.Combine(_root, "Documentos")}\"")
               { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true }))
            mklink!.WaitForExit();
        Assert.True(Directory.Exists(Path.Combine(Temp, "link")));

        Clean();

        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void A_listed_folder_that_is_itself_a_link_is_not_touched()
    {
        var outside = Add(@"documento.txt", 30, Path.Combine(_root, "Documentos"));
        var link = Path.Combine(Temp, "link");
        using (var mklink = Process.Start(new ProcessStartInfo("cmd.exe", $"/c mklink /J \"{link}\" \"{Path.Combine(_root, "Documentos")}\"")
               { CreateNoWindow = true, UseShellExecute = false, RedirectStandardOutput = true }))
            mklink!.WaitForExit();

        TempCleaner.Clean([new CleanupTarget(link, true, TimeSpan.FromDays(7))], Now, TimeSpan.FromMinutes(1), CancellationToken.None);

        Assert.True(File.Exists(outside));
    }

    [Fact]
    public void File_in_use_stays_and_the_rest_is_cleaned()
    {
        var locked = Add("a-em-uso.tmp", 30);
        var other = Add("b-livre.tmp", 30);
        using (new FileStream(locked, FileMode.Open, FileAccess.Read, FileShare.None))
            Clean();
        Assert.True(File.Exists(locked));
        Assert.False(File.Exists(other));
    }

    [Fact]
    public void Missing_folder_and_exhausted_time_are_harmless()
    {
        Directory.Delete(Temp);
        Assert.Equal(0, Clean().Deleted);

        Directory.CreateDirectory(Temp);
        var old = Add("velho.tmp", 30);
        var result = Clean(budget: TimeSpan.Zero);
        Assert.True(result.Interrupted);
        Assert.True(File.Exists(old));
    }

    [Fact]
    public void The_real_list_has_only_temporary_folders()
    {
        var folders = new WindowsCleanupFolders();
        var windows = Environment.GetFolderPath(Environment.SpecialFolder.Windows);
        var local = Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData);

        Assert.Equal([Path.Combine(local, "Temp"), Path.Combine(local, "CrashDumps")], folders.User().Select(t => t.Path));

        var system = folders.Windows(restartPending: false);
        Assert.Equal([Path.Combine(windows, "Temp"), Path.Combine(windows, @"SoftwareDistribution\Download")], system.Select(t => t.Path));
        Assert.False(system[0].Recursive);   // qualquer usuário grava em Windows\Temp
        Assert.Single(folders.Windows(restartPending: true));
    }
}
