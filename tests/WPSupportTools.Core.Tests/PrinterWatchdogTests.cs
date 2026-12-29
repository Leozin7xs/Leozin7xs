using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Modules.Printing.Watch;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Tests;

public sealed class PrinterWatchdogTests : IDisposable
{
    private readonly FakePlatform _fake = new();
    private readonly ListLog _log = new();
    private readonly FakeOnline _online = new();
    private readonly PrinterWatchdog _watchdog;

    public PrinterWatchdogTests()
    {
        _fake.Printers.Add(new InstalledPrinter("Zebra", "ZDesigner ZD220", "USB001", false, false, UsbConnected: true));
        _fake.Printers.Add(new InstalledPrinter("Laser", "HP", "IP_1", false, true));
        _watchdog = new PrinterWatchdog(_fake.Build() with { Online = _online }, _log);
    }

    public void Dispose() => _fake.Dispose();

    private void Minutes(int count)
    {
        for (var i = 0; i < count; i++)
        {
            _watchdog.Check();
            _fake.Now = _fake.Now.AddMinutes(1);
        }
    }

    private void Job(string printer, uint id, PrintJobStatus status, uint pages = 0)
    {
        _fake.Jobs.RemoveAll(j => j.PrinterName == printer && j.JobId == id);
        _fake.Jobs.Add(new PrintJobInfo(printer, status, _fake.Now, id, pages));
    }

    private int Restarts => _fake.Services.Calls.Count(c => c == "stop Spooler");

    [Fact]
    public void Stuck_job_restarts_the_spooler_once_and_keeps_the_document()
    {
        Job("Zebra", 7, PrintJobStatus.Error | PrintJobStatus.Printing);

        Minutes(60);

        Assert.Equal(["stop Spooler", "start Spooler"], _fake.Services.Calls);
        Assert.Equal(7u, Assert.Single(_fake.Jobs).JobId);
        Assert.Empty(_fake.Queue.Cancelled);
        Assert.Contains("sem apagar a fila", Assert.Single(_log.Lines));
    }

    [Fact]
    public void Queue_that_looks_empty_right_after_the_restart_does_not_cause_another_one()
    {
        Job("Zebra", 7, PrintJobStatus.Error);
        Minutes(4);
        Assert.Equal(1, Restarts);

        _fake.Jobs.Clear();
        Minutes(1);
        Job("Zebra", 7, PrintJobStatus.Error);
        Minutes(60);

        Assert.Equal(1, Restarts);
    }

    [Fact]
    public void Job_that_is_advancing_is_never_interrupted()
    {
        for (uint page = 0; page < 40; page++)
        {
            Job("Zebra", 7, PrintJobStatus.Printing, page);
            Minutes(1);
        }
        Assert.Equal(0, Restarts);
    }

    [Fact]
    public void Silent_printing_job_waits_longer_than_one_with_error()
    {
        Job("Zebra", 7, PrintJobStatus.Printing);
        Minutes(9);
        Assert.Equal(0, Restarts);
        Minutes(3);
        Assert.Equal(1, Restarts);
    }

    [Fact]
    public void Waits_while_another_printer_is_printing_normally()
    {
        Job("Zebra", 7, PrintJobStatus.Error);
        for (uint page = 0; page < 20; page++)
        {
            Job("Laser", 8, PrintJobStatus.Printing, page);
            Minutes(1);
        }
        Assert.Equal(0, Restarts);

        _fake.Jobs.RemoveAll(j => j.PrinterName == "Laser");
        Minutes(1);
        Assert.Equal(1, Restarts);
    }

    [Theory]
    [InlineData("sem papel", false, true, false)]
    [InlineData(null, true, true, false)]
    [InlineData(null, false, false, false)]
    [InlineData(null, false, true, true)]
    public void Problem_of_the_printer_itself_is_left_alone(string? problem, bool offline, bool usb, bool paused)
    {
        _fake.Printers[0] = _fake.Printers[0] with { Problem = problem, IsOffline = offline, UsbConnected = usb, IsPaused = paused };
        Job("Zebra", 7, PrintJobStatus.Error);
        Minutes(30);
        Assert.Equal(0, Restarts);
    }

    [Theory]
    [InlineData(PrintJobStatus.Paused)]
    [InlineData(PrintJobStatus.Spooling)]
    [InlineData(PrintJobStatus.Printed | PrintJobStatus.Retained)]
    [InlineData(PrintJobStatus.Error | PrintJobStatus.PaperOut)]
    [InlineData(PrintJobStatus.Error | PrintJobStatus.Offline)]
    public void Jobs_waiting_on_purpose_or_on_someone_do_not_count(PrintJobStatus status)
    {
        Job("Zebra", 7, status);
        Minutes(30);
        Assert.Equal(0, Restarts);
    }

    [Fact]
    public void Two_restarts_are_never_closer_than_fifteen_minutes()
    {
        Job("Zebra", 7, PrintJobStatus.Error);
        Minutes(4);
        _fake.Jobs.Clear();
        Job("Zebra", 8, PrintJobStatus.Error);
        Minutes(10);
        Assert.Equal(1, Restarts);
        Minutes(10);
        Assert.Equal(2, Restarts);
    }

    [Fact]
    public void Stopped_spooler_is_started_only_on_the_second_check()
    {
        _fake.Services.Spooler = FakeServices.Running() with { State = ServiceState.Stopped };
        Minutes(1);
        Assert.Empty(_fake.Services.Calls);
        Minutes(1);
        Assert.Equal(["start Spooler"], _fake.Services.Calls);
    }

    [Fact]
    public void Disabled_spooler_is_respected()
    {
        _fake.Services.Spooler = FakeServices.Running() with { State = ServiceState.Stopped, IsDisabled = true };
        Minutes(5);
        Assert.Empty(_fake.Services.Calls);
    }

    [Fact]
    public void Error_reading_the_queue_is_logged_once_and_never_throws()
    {
        _fake.Queue.Unreadable = true;
        Minutes(10);
        Assert.Single(_log.Lines);
        Assert.Equal(0, Restarts);
    }

    [Fact]
    public void Printer_brought_back_online_goes_to_the_log()
    {
        _fake.Printers.Clear();
        _fake.Printers.Add(new("Zebra", "ZDesigner ZD220-203dpi ZPL", "USB001", IsOffline: true, IsDefault: false, UsbConnected: true));
        Minutes(1);
        Assert.Empty(_log.Lines);   // ao religar, o próprio Windows costuma resolver em segundos
        Minutes(1);
        Assert.Contains("voltou para online", Assert.Single(_log.Lines));
    }

    private sealed class FakeOnline : IPrinterOnline
    {
        public bool BringOnline(InstalledPrinter printer) => true;
        public bool Resume(InstalledPrinter printer) => throw new InvalidOperationException("A vigia nunca tira da pausa sozinha.");
    }

    private sealed class ListLog : IAppLog
    {
        public List<string> Lines { get; } = [];
        public string LogDirectory => "";
        public void Write(LogLevel level, string message) => Lines.Add(message);
    }
}
