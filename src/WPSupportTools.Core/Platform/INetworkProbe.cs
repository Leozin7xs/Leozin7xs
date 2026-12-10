namespace WPSupportTools.Core.Platform;

/// <summary>Placa de rede ligada agora (cabo conectado ou Wi-Fi associado).</summary>
/// <param name="Gateway">Endereço do roteador, ou null se o computador não recebeu endereço.</param>
public sealed record NetworkAdapter(string Name, bool IsWireless, string? Gateway);

public sealed record PingStats(int Sent, int Received, double AverageMs)
{
    public double LossPercent => Sent == 0 ? 0 : 100.0 * (Sent - Received) / Sent;
}

public enum WebCheck
{
    Online,

    /// <summary>Alguém respondeu no lugar do site (tela de login da rede ou bloqueio).</summary>
    Intercepted,

    Unreachable,
}

/// <summary>Medições de rede. Só lê: nada é alterado no computador.</summary>
public interface INetworkProbe
{
    IReadOnlyList<NetworkAdapter> ConnectedAdapters();
    Task<PingStats> PingAsync(string address, int count, CancellationToken cancellationToken);
    Task<bool> ResolvesAsync(string host, CancellationToken cancellationToken);
    Task<bool> ConnectsAsync(string host, int port, CancellationToken cancellationToken);
    Task<WebCheck> CheckWebAsync(CancellationToken cancellationToken);

    /// <summary>Velocidade em Mbps, ou null se não deu para medir.</summary>
    Task<double?> DownloadMbpsAsync(TimeSpan duration, CancellationToken cancellationToken);
    Task<double?> UploadMbpsAsync(TimeSpan duration, CancellationToken cancellationToken);
}
