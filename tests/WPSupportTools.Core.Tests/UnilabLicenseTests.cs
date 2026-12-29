using System.Text.Json;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Telemetry;

namespace WPSupportTools.Core.Tests;

/// <summary>A licença do UniLab de cada PC no painel: quando um PC estraga, dá para saber qual era a dele.</summary>
public sealed class UnilabLicenseTests
{
    private readonly FakeUnilabPresence _unilab = new() { Cloud = "@01451exemplo01" };
    private readonly FakeMemory _memory = new();
    private readonly FakeTransport _transport = new();
    private readonly ListLog _log = new();
    private DateTimeOffset _now = new(2026, 12, 29, 11, 0, 0, TimeSpan.Zero);
    private UnitInfo? _unit = new("Widal", "Centro");

    private UnilabLicenseReporter Create() => new(_unilab, _memory, _transport, () => _unit, _log, "0123456789abcdef", "0.9.10", () => _now);

    private JsonElement Last => JsonDocument.Parse(_transport.Sent[^1]).RootElement;

    private async Task Run(UnilabLicenseReporter reporter, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await reporter.TickAsync(CancellationToken.None);
            _now += UnilabLicenseReporter.CheckInterval;
        }
    }

    [Fact]
    public async Task Sends_the_license_with_the_columns_of_the_table()
    {
        await Run(Create(), 1);
        Assert.Equal(["enviado_em", "id", "laboratorio", "licenca", "pc_id", "sistema", "unidade", "usado_em", "versao"],
            Last.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal(("novo", "@01451exemplo01"), (Last.GetProperty("sistema").GetString(), Last.GetProperty("licenca").GetString()));
        Assert.Equal(JsonValueKind.Null, Last.GetProperty("usado_em").ValueKind);   // ainda não viu o UniLab aberto
    }

    [Fact]
    public async Task Last_use_is_when_unilab_was_seen_open_and_survives_a_restart()
    {
        _unilab.CloudOpen = true;
        var seen = _now;
        await Run(Create(), 1);
        Assert.Equal(seen, Last.GetProperty("usado_em").GetDateTimeOffset());

        _unilab.CloudOpen = false;
        _now += TimeSpan.FromDays(3);
        await Run(Create(), 1);   // serviço reiniciado, UniLab fechado
        Assert.Equal(seen, Last.GetProperty("usado_em").GetDateTimeOffset());
    }

    [Fact]
    public async Task Goes_when_something_changes_and_every_four_hours()
    {
        var reporter = Create();
        await Run(reporter, 24);
        Assert.Single(_transport.Sent);
        await Run(reporter, 1);
        Assert.Equal(2, _transport.Sent.Count);

        _unilab.Cloud = "@01451exemplo09";   // trocaram a licença do PC
        await Run(reporter, 1);
        Assert.Equal("@01451exemplo09", Last.GetProperty("licenca").GetString());
        _unit = new("Widal", "Cristal");
        await Run(reporter, 1);
        Assert.Equal("Cristal", Last.GetProperty("unidade").GetString());
        _unilab.CloudOpen = true;
        await Run(reporter, 2);
        Assert.Equal(5, _transport.Sent.Count);   // a primeira vez que o vê aberto também vai na hora
    }

    [Fact]
    public async Task Pc_with_both_unilabs_sends_the_two_licenses()
    {
        _unilab.Legacy = "01451EXEMPLO02";
        _unilab.LegacyOpen = true;
        await Run(Create(), 1);
        var sent = _transport.Sent.Select(s => JsonDocument.Parse(s).RootElement).ToList();
        Assert.Equal(["novo @01451exemplo01", "antigo @01451exemplo02"], sent.Select(s => $"{s.GetProperty("sistema")} {s.GetProperty("licenca")}"));
        Assert.Equal([false, true], sent.Select(s => s.GetProperty("usado_em").ValueKind != JsonValueKind.Null));
    }

    [Fact]
    public async Task Without_the_panel_it_keeps_trying_logs_once_and_never_shows_the_license()
    {
        _transport.Next = SendResult.RetryLater;
        await Run(Create(), 5);
        Assert.Equal(5, _transport.Sent.Count);
        Assert.DoesNotContain("exemplo", Assert.Single(_log.Lines));
    }

    [Theory]
    [InlineData("01451exemplo01", "@01451exemplo01")]
    [InlineData(" @01451Exemplo01\r\n", "@01451exemplo01")]
    [InlineData("00000Cent00", null)]
    [InlineData("não é licença", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void License_is_always_written_the_same_way(string? typed, string? expected) =>
        Assert.Equal(expected, UnilabLicenseReporter.Normalize(typed));

    private sealed class FakeUnilabPresence : IUnilabPresence
    {
        public string? Cloud { get; set; }
        public string? Legacy { get; set; }
        public bool CloudOpen { get; set; }
        public bool LegacyOpen { get; set; }
        public string? CloudLicense() => Cloud;
        public string? LegacyLicense() => Legacy;
        public (bool Cloud, bool Legacy) Open() => (CloudOpen, LegacyOpen);
    }

    private sealed class FakeMemory : IUnilabUseMemory
    {
        private Dictionary<string, DateTimeOffset> _used = [];
        public IReadOnlyDictionary<string, DateTimeOffset> Load() => _used;
        public void Save(IReadOnlyDictionary<string, DateTimeOffset> used) => _used = new(used);
    }

    private sealed class FakeTransport : IUsageTransport
    {
        public List<string> Sent { get; } = [];
        public SendResult Next { get; set; } = SendResult.Sent;
        public bool IsConfigured => true;
        public Task<SendResult> SendAsync(string json, CancellationToken cancellationToken)
        {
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
