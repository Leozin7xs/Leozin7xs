using System.Diagnostics;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;

namespace WPSupportTools.Core.Platform;

internal sealed class WindowsNetworkProbe : INetworkProbe
{
    /// <summary>O mesmo endereço que o Windows usa para saber se há internet.</summary>
    private const string ConnectTestUrl = "http://www.msftconnecttest.com/connecttest.txt";
    private const string ConnectTestText = "Microsoft Connect Test";

    /// <summary>Teste de velocidade público da Cloudflare. Só bytes sem conteúdo; nenhum dado do PC é enviado.</summary>
    private const string DownloadUrl = "https://speed.cloudflare.com/__down?bytes=25000000";
    private const string UploadUrl = "https://speed.cloudflare.com/__up";

    /// <summary>Em internet rápida, para antes: não ocupa a rede da unidade à toa.</summary>
    private const long MaxDownloadBytes = 100_000_000;
    private const long MaxUploadBytes = 30_000_000;

    private static readonly TimeSpan ConnectTimeout = TimeSpan.FromSeconds(5);

    private static readonly string[] VirtualAdapters =
        ["wan miniport", "lightweight filter", "packet scheduler", "kernel debug", "virtual","hyper-v", "vmware", "virtualbox", "tap-", "tunnel", "loopback", "bluetooth", "wireguard", "tailscale", "vpn"];

    private static readonly HttpClient Http = new(new HttpClientHandler { AllowAutoRedirect = false })
    {
        Timeout = Timeout.InfiniteTimeSpan,
    };

    public IReadOnlyList<NetworkAdapter> ConnectedAdapters() =>
        NetworkInterface.GetAllNetworkInterfaces()
            .Where(n => n.OperationalStatus == OperationalStatus.Up)
            .Where(n => n.NetworkInterfaceType is NetworkInterfaceType.Wireless80211 or NetworkInterfaceType.Ethernet
                or NetworkInterfaceType.GigabitEthernet or NetworkInterfaceType.FastEthernetT)
            // O Windows lista como "ligadas" peças internas (filtros, WAN Miniport) mesmo com o cabo solto: elas não têm IPv4.
            .Where(n => n.Supports(NetworkInterfaceComponent.IPv4))
            .Where(n => !VirtualAdapters.Any(v => n.Description.Contains(v, StringComparison.OrdinalIgnoreCase)))
            .Select(n => new NetworkAdapter(n.Description, n.NetworkInterfaceType == NetworkInterfaceType.Wireless80211, GatewayOf(n)))
            .OrderByDescending(a => a.Gateway is not null)
            .ToList();

    private static string? GatewayOf(NetworkInterface adapter) =>
        adapter.GetIPProperties().GatewayAddresses
            .Select(g => g.Address)
            .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork && !a.Equals(IPAddress.Any))
            ?.ToString();

    public async Task<PingStats> PingAsync(string address, int count, CancellationToken cancellationToken)
    {
        using var ping = new Ping();
        var received = 0;
        long total = 0;
        for (var i = 0; i < count; i++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var reply = await ping.SendPingAsync(address, 1000);
                if (reply.Status == IPStatus.Success)
                {
                    received++;
                    total += reply.RoundtripTime;
                }
            }
            catch (PingException)
            {
                // Sem rota até o endereço: conta como perdido.
            }

            if (i < count - 1)
                await Task.Delay(150, cancellationToken);
        }

        return new PingStats(count, received, received == 0 ? 0 : (double)total / received);
    }

    public async Task<bool> ResolvesAsync(string host, CancellationToken cancellationToken)
    {
        using var limit = Limit(ConnectTimeout, cancellationToken);
        try
        {
            return (await Dns.GetHostAddressesAsync(host, limit.Token)).Length > 0;
        }
        catch (Exception ex) when (IsNetworkError(ex, cancellationToken))
        {
            return false;
        }
    }

    public async Task<bool> ConnectsAsync(string host, int port, CancellationToken cancellationToken)
    {
        using var limit = Limit(ConnectTimeout, cancellationToken);
        using var client = new TcpClient();
        try
        {
            await client.ConnectAsync(host, port, limit.Token);
            return true;
        }
        catch (Exception ex) when (IsNetworkError(ex, cancellationToken))
        {
            return false;
        }
    }

    public async Task<WebCheck> CheckWebAsync(CancellationToken cancellationToken)
    {
        using var limit = Limit(TimeSpan.FromSeconds(8), cancellationToken);
        try
        {
            using var response = await Http.GetAsync(ConnectTestUrl, limit.Token);
            var text = await response.Content.ReadAsStringAsync(limit.Token);
            return response.IsSuccessStatusCode && text.Trim() == ConnectTestText ? WebCheck.Online : WebCheck.Intercepted;
        }
        catch (Exception ex) when (IsNetworkError(ex, cancellationToken))
        {
            return WebCheck.Unreachable;
        }
    }

    public async Task<double?> DownloadMbpsAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        using var limit = Limit(duration + TimeSpan.FromSeconds(8), cancellationToken);
        var buffer = new byte[1 << 16];
        long total = 0;
        Stopwatch? clock = null;
        try
        {
            while (total < MaxDownloadBytes && (clock is null || clock.Elapsed < duration))
            {
                using var response = await Http.GetAsync(DownloadUrl, HttpCompletionOption.ResponseHeadersRead, limit.Token);
                if (!response.IsSuccessStatusCode)
                    break;

                await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
                int read;
                while ((read = await stream.ReadAsync(buffer, limit.Token)) > 0)
                {
                    if (clock is null)
                        clock = Stopwatch.StartNew();   // conta só depois que os dados começam a chegar
                    else
                        total += read;
                    if (clock.Elapsed >= duration || total >= MaxDownloadBytes)
                        break;
                }
            }
        }
        catch (Exception ex) when (IsNetworkError(ex, cancellationToken))
        {
            // Caiu ou ficou lenta demais no meio: vale o que foi medido até aqui.
        }

        return Mbps(total, clock?.Elapsed);
    }

    public async Task<double?> UploadMbpsAsync(TimeSpan duration, CancellationToken cancellationToken)
    {
        using var limit = Limit(duration + TimeSpan.FromSeconds(10), cancellationToken);
        var content = new TimedContent(duration, MaxUploadBytes);
        var clock = Stopwatch.StartNew();
        try
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, UploadUrl) { Content = content };
            using var response = await Http.SendAsync(request, limit.Token);
            return response.IsSuccessStatusCode ? Mbps(content.Written, clock.Elapsed) : null;
        }
        catch (Exception ex) when (IsNetworkError(ex, cancellationToken))
        {
            return null;
        }
    }

    private static double? Mbps(long bytes, TimeSpan? elapsed) =>
        elapsed is { TotalMilliseconds: >= 300 } e && bytes > 0 ? bytes * 8 / 1e6 / e.TotalSeconds : null;

    private static CancellationTokenSource Limit(TimeSpan time, CancellationToken cancellationToken)
    {
        var limit = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        limit.CancelAfter(time);
        return limit;
    }

    /// <summary>Erro de rede ou tempo esgotado desta medição (não o cancelamento da etapa inteira).</summary>
    private static bool IsNetworkError(Exception ex, CancellationToken stepToken) =>
        ex is HttpRequestException or SocketException or IOException ||
        (ex is OperationCanceledException && !stepToken.IsCancellationRequested);

    /// <summary>Envia zeros por um tempo, para medir o envio.</summary>
    private sealed class TimedContent(TimeSpan duration, long maxBytes) : HttpContent
    {
        private static readonly byte[] Zeros = new byte[1 << 16];

        public long Written { get; private set; }

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
            WriteAsync(stream, CancellationToken.None);

        protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context, CancellationToken cancellationToken) =>
            WriteAsync(stream, cancellationToken);

        private async Task WriteAsync(Stream stream, CancellationToken cancellationToken)
        {
            var clock = Stopwatch.StartNew();
            while (clock.Elapsed < duration && Written < maxBytes)
            {
                await stream.WriteAsync(Zeros, cancellationToken);
                Written += Zeros.Length;
            }
        }

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
