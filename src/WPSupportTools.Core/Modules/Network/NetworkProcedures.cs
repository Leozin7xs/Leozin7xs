using System.Globalization;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;

namespace WPSupportTools.Core.Modules.Network;

internal static class NetworkState
{
    /// <summary>O computador tem rede e sabe o endereço do roteador.</summary>
    public const string Linked = "network.linked";
    public const string GatewayReplied = "network.gateway-replied";
    public const string Online = "network.online";
    public const string Wireless = "network.wireless";
    public const string Gateway = "network.gateway";

    public static string? OnlyIfLinked(RunState state) =>
        state.IsSet(Linked) ? null : "Não testado: este computador está sem rede.";

    public static string? OnlyIfOnline(RunState state) =>
        state.IsSet(Online) ? null : "Não testado: sem internet.";

    /// <summary>Registra o problema e encerra a etapa como falha (vai para o painel como atendimento do suporte).</summary>
    public static ProcedureResult Problem(ProcedureContext context, string title, string advice)
    {
        context.State.Findings.Add(new Finding(FindingLevel.Problem, Finding.NetworkArea, title, advice));
        return ProcedureResult.Fail(title + ".");
    }
}

internal static class NetworkConstants
{
    /// <summary>Servidor por onde o UniLab (antigo e novo) manda as impressões.</summary>
    public const string UnilabHost = "imp.unilab.app.br";
    public const int UnilabPort = Printing.TSPrintServerSettings.Port;

    /// <summary>Servidores públicos acessados pelo número: não dependem do DNS da unidade.</summary>
    public static readonly string[] PublicAddresses = ["1.1.1.1", "8.8.8.8"];

    public const int PingCount = 20;

    // Abaixo disso o uso normal da unidade já fica ruim.
    public const double SlowDownloadMbps = 5;
    public const double SlowUploadMbps = 1;
    public const double UnstableLossPercent = 10;
    public const double SlowResponseMs = 250;

    public static TimeSpan DownloadTime { get; } = TimeSpan.FromSeconds(6);
    public static TimeSpan UploadTime { get; } = TimeSpan.FromSeconds(4);
}

/// <summary>Cabo conectado ou Wi-Fi associado, e com endereço do roteador.</summary>
public sealed class CheckLinkProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "network.link";
    public string DisplayName => "Verificando o cabo ou o Wi-Fi";
    public bool RequiresElevation => false;
    public bool RunsEvenAfterFailure => true;

    public Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var adapters = platform.Network!.ConnectedAdapters();
        context.Log("Placas de rede ligadas: " + (adapters.Count == 0
            ? "nenhuma"
            : string.Join("; ", adapters.Select(a => $"{a.Name} ({(a.IsWireless ? "Wi-Fi" : "cabo")}, roteador {a.Gateway ?? "não informado"})"))) + ".");

        if (adapters.Count == 0)
            return Task.FromResult(NetworkState.Problem(context, "Este computador está sem rede",
                "Confira se o cabo de rede está bem encaixado nas duas pontas, ou se o Wi-Fi está ligado. Depois teste de novo."));

        var main = adapters[0];
        if (main.Gateway is null)
            return Task.FromResult(NetworkState.Problem(context, "O roteador não deu endereço para este computador",
                "Confira se o roteador está ligado e tire e coloque o cabo de rede. Depois teste de novo. Se continuar, chame o suporte."));

        context.State.Set(NetworkState.Linked, true);
        context.State.Set(NetworkState.Wireless, main.IsWireless);
        context.State.SetText(NetworkState.Gateway, main.Gateway);
        return Task.FromResult(ProcedureResult.Ok(main.IsWireless ? "Conectado pelo Wi-Fi." : "Conectado pelo cabo."));
    }
}

/// <summary>
/// O roteador responde? Alguns não respondem ao teste mesmo funcionando, então isso não é falha aqui:
/// a etapa seguinte usa a informação para dizer se o problema é do roteador ou da operadora.
/// </summary>
public sealed class CheckGatewayProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "network.gateway";
    public string DisplayName => "Falando com o roteador da unidade";
    public bool RequiresElevation => false;
    public bool RunsEvenAfterFailure => true;
    public string? WhyNotNeeded(RunState state) => NetworkState.OnlyIfLinked(state);

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var stats = await platform.Network!.PingAsync(context.State.GetText(NetworkState.Gateway)!, 4, cancellationToken);
        context.Log($"Roteador: {stats.Received} de {stats.Sent} respostas, {stats.AverageMs:0} ms.");
        if (stats.Received == 0)
            return ProcedureResult.Ok("O roteador não respondeu ao teste (alguns não respondem).");

        context.State.Set(NetworkState.GatewayReplied, true);
        return ProcedureResult.Ok("O roteador está respondendo.");
    }
}

/// <summary>Há internet? Se não, diz se o problema parece ser do roteador, da operadora ou dos nomes (DNS).</summary>
public sealed class CheckInternetProcedure(PlatformServices platform) : IProcedure
{
    private const string RestartRouter =
        "Desligue o roteador da tomada por 30 segundos, ligue de novo, espere 2 minutos e repita o teste. Se continuar, chame o suporte.";

    public string Id => "network.internet";
    public string DisplayName => "Verificando a conexão com a internet";
    public bool RequiresElevation => false;
    public bool RunsEvenAfterFailure => true;
    public string? WhyNotNeeded(RunState state) => NetworkState.OnlyIfLinked(state);

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var network = platform.Network!;
        var web = await network.CheckWebAsync(cancellationToken);
        if (web == WebCheck.Online)
            return Online(context);

        var checks = NetworkConstants.PublicAddresses.Select(a => network.ConnectsAsync(a, 443, cancellationToken)).ToList();
        var siteHost = Unilab.UnilabRelease.Page.Host;
        var names = await network.ResolvesAsync(siteHost, cancellationToken);
        var site = names && await network.ConnectsAsync(siteHost, 443, cancellationToken);
        var direct = (await Task.WhenAll(checks)).Any(ok => ok);
        context.Log($"Internet: site de teste {web}; endereços diretos {(direct ? "respondem" : "não respondem")}; " +
                    $"nomes (DNS) {(names ? "funcionam" : "não funcionam")}; site da Uniware {(site ? "responde" : "não responde")}.");

        if (site)
            return Online(context);   // só o site de teste do Windows está bloqueado

        if (web == WebCheck.Intercepted)
            return NetworkState.Problem(context, "A rede está bloqueando a internet",
                "Pode ser uma tela de login do Wi-Fi: abra o navegador e veja se aparece um aviso. Se não aparecer, chame o suporte.");

        if (direct && !names)
            return NetworkState.Problem(context, "A internet chega, mas os sites não abrem (DNS)", RestartRouter);

        if (direct)
            return Online(context);

        return context.State.IsSet(NetworkState.GatewayReplied)
            ? NetworkState.Problem(context, "A unidade está sem internet",
                "O roteador está funcionando, então o problema parece ser da operadora. " + RestartRouter)
            : NetworkState.Problem(context, "O roteador não está respondendo",
                "Veja se o roteador está ligado. " + RestartRouter);
    }

    private static ProcedureResult Online(ProcedureContext context)
    {
        context.State.Set(NetworkState.Online, true);
        return ProcedureResult.Ok("Conectado à internet.");
    }
}

/// <summary>O servidor de impressão do UniLab (TSPrint) responde deste computador?</summary>
public sealed class CheckUnilabServerProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "network.unilab";
    public string DisplayName => "Testando o acesso ao UniLab";
    public bool RequiresElevation => false;
    public bool RunsEvenAfterFailure => true;
    public string? WhyNotNeeded(RunState state) => NetworkState.OnlyIfOnline(state);

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        for (var attempt = 0; attempt < 2; attempt++)
        {
            if (await platform.Network!.ConnectsAsync(NetworkConstants.UnilabHost, NetworkConstants.UnilabPort, cancellationToken))
                return ProcedureResult.Ok("O servidor de impressão do UniLab está respondendo.");
        }

        return NetworkState.Problem(context, "O servidor de impressão do UniLab não responde",
            "A internet da unidade está funcionando; o problema é só no acesso ao UniLab. Chame o suporte.");
    }
}

/// <summary>Velocidade, demora e quedas.</summary>
public sealed class MeasureSpeedProcedure(PlatformServices platform) : IProcedure
{
    private static readonly CultureInfo Brazil = CultureInfo.GetCultureInfo("pt-BR");

    public string Id => "network.speed";
    public string DisplayName => "Medindo a velocidade e as quedas";
    public bool RequiresElevation => false;
    public bool RunsEvenAfterFailure => true;
    public string? WhyNotNeeded(RunState state) => NetworkState.OnlyIfOnline(state);

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var network = platform.Network!;

        // Quedas primeiro, com a rede livre: medir junto com a velocidade daria perda falsa.
        var internetPing = network.PingAsync(NetworkConstants.PublicAddresses[0], NetworkConstants.PingCount, cancellationToken);
        var gatewayPing = network.PingAsync(context.State.GetText(NetworkState.Gateway)!, NetworkConstants.PingCount, cancellationToken);
        var internet = await internetPing;
        var gateway = await gatewayPing;

        var download = await network.DownloadMbpsAsync(NetworkConstants.DownloadTime, cancellationToken);
        var upload = await network.UploadMbpsAsync(NetworkConstants.UploadTime, cancellationToken);
        context.Log($"Velocidade: download {Text(download)}, envio {Text(upload)}. Quedas: internet {internet.LossPercent:0}% " +
                    $"({internet.AverageMs:0} ms), roteador {gateway.LossPercent:0}% ({gateway.AverageMs:0} ms).");

        var wifi = context.State.IsSet(NetworkState.Wireless)
            ? " Este computador está no Wi-Fi: se der, ligue pelo cabo."
            : "";

        // Sem nenhuma resposta, o ping está bloqueado na unidade: não dá para concluir nada sobre quedas.
        if (internet.Received > 0 && internet.LossPercent >= NetworkConstants.UnstableLossPercent)
        {
            var local = gateway.Received > 0 && gateway.LossPercent >= NetworkConstants.UnstableLossPercent;
            var advice = local
                ? "A perda já acontece entre este computador e o roteador: confira o cabo de rede." + wifi + " Se continuar, chame o suporte."
                : gateway.Received > 0
                    ? "Entre este computador e o roteador está tudo bem, então o problema parece ser da operadora. Chame o suporte."
                    : "Confira o cabo de rede." + wifi + " Se continuar, chame o suporte.";
            return NetworkState.Problem(context, $"A internet está caindo ({internet.LossPercent:0}% de perda)", advice);
        }

        if (download < NetworkConstants.SlowDownloadMbps || upload < NetworkConstants.SlowUploadMbps)
        {
            var measured = download < NetworkConstants.SlowDownloadMbps ? Text(download) : $"{Text(upload)} de envio";
            return NetworkState.Problem(context, $"A internet está lenta: {measured}",
                "Veja se alguém na unidade está baixando arquivos ou vendo vídeos e teste de novo." + wifi +
                " Se continuar, chame o suporte.");
        }

        if (internet.Received > 0 && internet.AverageMs >= NetworkConstants.SlowResponseMs)
        {
            return NetworkState.Problem(context, $"A internet está demorando para responder ({internet.AverageMs:0} ms)",
                "Teste de novo daqui a alguns minutos." + wifi + " Se continuar, chame o suporte.");
        }

        if (download is null)
        {
            context.State.Findings.Add(new Finding(FindingLevel.Info, Finding.NetworkArea, "Internet",
                "A internet funciona, mas não foi possível medir a velocidade."));
            return ProcedureResult.Ok("Não foi possível medir a velocidade.");
        }

        var speeds = $"{Text(download)} de download" + (upload is null ? "" : $" e {Text(upload)} de envio");
        context.State.Findings.Add(new Finding(FindingLevel.Info, Finding.NetworkArea, "Internet", $"Internet: {speeds}."));
        return ProcedureResult.Ok($"{speeds}.");
    }

    private static string Text(double? mbps) => mbps switch
    {
        null => "não medido",
        < 10 => mbps.Value.ToString("0.0", Brazil) + " Mbps",
        _ => mbps.Value.ToString("0", Brazil) + " Mbps",
    };
}
