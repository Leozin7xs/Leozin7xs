using System.Text.Json;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Telemetry;

namespace WPSupportTools.Core.Tests;

public sealed class ComputerSignalTests
{
    private readonly FakeTransport _transport = new();
    private readonly ListLog _log = new();
    private DateTimeOffset _now = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);
    private UnitInfo? _unit = new("Widal", "Centro");
    private readonly SignalReporter _reporter;

    public ComputerSignalTests() => _reporter = new SignalReporter(_transport, () => _unit, _log, "0123456789abcdef", "0.9.1", () => _now);

    private Task Report(UpdateOutcome outcome, string? detail = null) =>
        _reporter.ReportAsync(new UpdateCheck(outcome, detail), CancellationToken.None);

    [Fact]
    public async Task Signal_has_the_columns_of_the_table_and_nothing_else()
    {
        await Report(UpdateOutcome.UpToDate);

        var json = JsonDocument.Parse(Assert.Single(_transport.Sent)).RootElement;
        Assert.Equal(["atualizacao", "detalhe", "enviado_em", "id", "laboratorio", "pc_id", "unidade", "versao"],
            json.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("em_dia", json.GetProperty("atualizacao").GetString());
        Assert.Equal("0.9.1", json.GetProperty("versao").GetString());
        Assert.Equal("Centro", json.GetProperty("unidade").GetString());
    }

    [Fact]
    public async Task Same_news_goes_once_a_day_and_changes_go_at_once()
    {
        await Report(UpdateOutcome.UpToDate);
        _now = _now.AddHours(6);
        await Report(UpdateOutcome.UpToDate);
        Assert.Single(_transport.Sent);

        await Report(UpdateOutcome.Failed, "sem internet");
        _unit = new UnitInfo("Widal", "Cristal");
        await Report(UpdateOutcome.Failed, "sem internet");
        Assert.Equal(3, _transport.Sent.Count);

        _now = _now.AddHours(21);
        await Report(UpdateOutcome.Failed, "sem internet");
        Assert.Equal(4, _transport.Sent.Count);
    }

    [Fact]
    public async Task Without_the_panel_it_tries_again_next_time_and_never_throws()
    {
        _transport.Next = SendResult.RetryLater;
        await Report(UpdateOutcome.UpToDate);
        _transport.Throw = true;
        await Report(UpdateOutcome.UpToDate);
        Assert.Equal(2, _log.Lines.Count);

        _transport.Throw = false;
        _transport.Next = SendResult.Sent;
        await Report(UpdateOutcome.UpToDate);
        Assert.Equal(2, _transport.Sent.Count);   // a que falhou e a que entrou
    }

    [Fact]
    public async Task Detail_is_short_and_has_no_user_name()
    {
        await Report(UpdateOutcome.Failed, @"Acesso negado: C:\Users\fulano\x " + new string('a', 500));
        var detail = JsonDocument.Parse(_transport.Sent[0]).RootElement.GetProperty("detalhe").GetString()!;
        Assert.Equal(ComputerSignal.MaxDetail, detail.Length);
        Assert.DoesNotContain("fulano", detail);
    }

    [Fact]
    public void Short_code_is_what_the_footer_and_the_panel_show() =>
        Assert.Equal("01AB9F", MachineId.ShortCode("01ab9f6789abcdef"));

    private sealed class FakeTransport : IUsageTransport
    {
        public SendResult Next { get; set; } = SendResult.Sent;
        public bool Throw { get; set; }
        public List<string> Sent { get; } = [];
        public bool IsConfigured => true;

        public Task<SendResult> SendAsync(string json, CancellationToken cancellationToken)
        {
            if (Throw)
                throw new InvalidOperationException("falhou");
            Sent.Add(json);
            return Task.FromResult(Next);
        }
    }

    private sealed class ListLog : IAppLog
    {
        public List<string> Lines { get; } = [];
        public string LogDirectory => "";
        public void Write(LogLevel level, string message) => Lines.Add(message);
    }
}
