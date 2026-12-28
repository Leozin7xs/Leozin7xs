using System.Text.Json;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Telemetry;

namespace WPSupportTools.Core.Tests;

/// <summary>Monitoramento: o serviço mede o PC e manda ao painel, que decide o que precisa de manutenção.</summary>
public sealed class ComputerCareTests
{
    private readonly FakeHealth _health = new();
    private readonly FakeWear _wear = new();
    private readonly FakeTransport _transport = new();
    private readonly ListLog _log = new();
    private DateTimeOffset _now = new(2026, 12, 28, 11, 0, 0, TimeSpan.Zero);

    private ComputerCare Create() => new(_health, _wear, _transport, () => new UnitInfo("Widal", "Centro"), _log,
        "0123456789abcdef", "0.9.5", () => _now);

    private JsonElement Last => JsonDocument.Parse(_transport.Sent[^1]).RootElement;

    private async Task Run(ComputerCare care, int times)
    {
        for (var i = 0; i < times; i++)
        {
            await care.TickAsync(CancellationToken.None);
            _now += ComputerCare.SampleInterval;
        }
    }

    [Fact]
    public async Task Sends_only_measurements_with_the_columns_of_the_table()
    {
        _health.Space = new(240 * FakeHealth.GB, 12 * FakeHealth.GB);
        _health.Hardware = new(false, false);
        _wear.Wear = new(35, 0, 4, 1);
        await Create().TickAsync(CancellationToken.None);

        Assert.Equal(["desligamentos", "dias_ligado", "disco_defeito", "disco_desgaste", "disco_erros", "disco_livre_gb", "disco_tipo",
                "disco_total_gb", "enviado_em", "id", "laboratorio", "lento_pct", "memoria_gb", "pc_id", "reinicio_pendente", "telas_azuis", "unidade", "versao"],
            Last.EnumerateObject().Select(p => p.Name).Order(StringComparer.Ordinal));
        Assert.Equal("ssd", Last.GetProperty("disco_tipo").GetString());
        Assert.Equal(12, Last.GetProperty("disco_livre_gb").GetDouble());
        Assert.Equal((35, 0, 4, 1), (Last.GetProperty("disco_desgaste").GetInt32(), Last.GetProperty("disco_erros").GetInt32(),
            Last.GetProperty("desligamentos").GetInt32(), Last.GetProperty("telas_azuis").GetInt32()));
    }

    [Fact]
    public async Task Goes_at_start_and_then_every_four_hours()
    {
        var care = Create();
        await Run(care, 24);
        Assert.Single(_transport.Sent);
        await Run(care, 1);
        Assert.Equal(2, _transport.Sent.Count);
    }

    [Fact]
    public async Task Slowness_is_the_share_of_the_day_and_not_one_moment()
    {
        var care = Create();
        await Run(care, 1);
        Assert.Equal(JsonValueKind.Null, Last.GetProperty("lento_pct").ValueKind);   // uma medida só não diz nada

        _health.Load = new(95, []);
        await Run(care, 12);
        _health.Load = new(10, []);
        await Run(care, 12);
        Assert.Equal(50, Last.GetProperty("lento_pct").GetInt32());   // 12 das 24 medidas desde o último envio

        await Run(care, 24);
        Assert.Equal(0, Last.GetProperty("lento_pct").GetInt32());    // recomeça a cada envio
    }

    [Fact]
    public async Task Full_memory_also_counts_as_slow()
    {
        _health.Mem = new(8 * FakeHealth.GB, FakeHealth.GB / 2);
        await Run(Create(), 25);
        Assert.Equal(100, Last.GetProperty("lento_pct").GetInt32());
    }

    [Fact]
    public async Task Without_the_panel_it_keeps_trying_but_logs_once_and_never_throws()
    {
        var care = Create();
        _transport.Next = SendResult.RetryLater;
        await Run(care, 5);
        Assert.Equal(5, _transport.Sent.Count);
        Assert.Single(_log.Lines);

        _transport.Next = SendResult.Sent;
        await Run(care, 3);
        Assert.Equal(6, _transport.Sent.Count);
    }

    [Fact]
    public async Task What_windows_does_not_answer_goes_empty_and_the_rest_still_goes()
    {
        _wear.Error = new InvalidOperationException("registro de eventos fechado");
        _health.Hardware = new(null, null);
        await Create().TickAsync(CancellationToken.None);
        foreach (var name in new[] { "disco_tipo", "disco_defeito", "disco_desgaste", "disco_erros", "desligamentos", "telas_azuis" })
            Assert.Equal(JsonValueKind.Null, Last.GetProperty(name).ValueKind);
        Assert.True(Last.GetProperty("memoria_gb").GetDouble() > 0);
    }

    [Theory]
    [InlineData(0, 0, false, true)]                     // acabou a energia: fonte, tomada, queda de luz
    [InlineData(0x9F, 0, true, false)]                  // tela azul
    [InlineData(0, 133_000_000_000_000_000, false, false)]   // alguém segurou o botão
    public void Kernel_power_41_is_read_by_its_cause(long bugcheck, long button, bool blueScreen, bool powerLoss) =>
        Assert.Equal((blueScreen, powerLoss), WindowsComputerWear.CauseOf(bugcheck, button));

    /// <summary>No GitHub roda num Windows de verdade; fora dele não há o que ler.</summary>
    [Fact]
    public async Task Real_windows_answers_without_errors()
    {
        if (!OperatingSystem.IsWindows())
            return;
        var wear = await new WindowsComputerWear().ReadAsync(CancellationToken.None);
        Assert.NotNull(wear.PowerLosses);
        Assert.NotNull(wear.BlueScreens);
        Assert.InRange(wear.WearPercent ?? 0, 0, 100);
    }

    private sealed class FakeWear : IComputerWear
    {
        public ComputerWear Wear { get; set; } = new(null, null, null, null);
        public Exception? Error { get; set; }
        public Task<ComputerWear> ReadAsync(CancellationToken cancellationToken) => Error is null ? Task.FromResult(Wear) : throw Error;
    }

    private sealed class FakeTransport : IUsageTransport
    {
        public SendResult Next { get; set; } = SendResult.Sent;
        public List<string> Sent { get; } = [];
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
