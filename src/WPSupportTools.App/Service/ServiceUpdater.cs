using System.Diagnostics;
using System.IO;
using System.Net;
using System.Net.Http;
using WPSupportTools.Core;
using WPSupportTools.Core.Logging;
using WPSupportTools.Core.Service;
using WPSupportTools.Core.Telemetry;
using WPSupportTools.Core.Updates;

namespace WPSupportTools.App.Service;

/// <summary>
/// Atualização automática feita pelo serviço:
/// <list type="number">
///   <item>Consulta o latest.json da versão aprovada para as unidades (só leitura; nada é enviado).</item>
///   <item>Se for mais nova, confere a assinatura da WP antes de baixar.</item>
///   <item>Baixa o .exe e confere tamanho, SHA-256 e versão do arquivo.</item>
///   <item>Espera a janela do programa fechar (ela mostra o aviso de atualização) e não haver manutenção em andamento,
///         troca o arquivo e reinicia o serviço.</item>
/// </list>
/// Só funciona no programa instalado em Program Files e com a chave pública embutida pela compilação oficial.
/// </summary>
internal sealed class ServiceUpdater(IAppLog log, SemaphoreSlim maintenance, SignalReporter signal)
{
    private const int MaxRedirects = 5;
    private static readonly TimeSpan MaxSilence = TimeSpan.FromMinutes(1);
    private bool _warnedNoKey;
    private int _failures;
    /// <summary>SHA-256 da versão que já está baixada e conferida ao lado do programa.</summary>
    private string? _stagedSha;

    public async Task RunAsync(CancellationToken cancellationToken)
    {
        try
        {
            await Task.Delay(UpdateConstants.FirstCheckDelay, cancellationToken);
            while (!cancellationToken.IsCancellationRequested)
            {
                UpdateCheck? check;
                try
                {
                    check = await CheckOnceAsync(cancellationToken);
                }
                // Tempo esgotado no download também é OperationCanceledException: só para se o serviço estiver parando.
                catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
                {
                    log.Write(LogLevel.Warning, $"Atualização: {ex.GetType().Name}: {ex.Message}");
                    check = new UpdateCheck(UpdateOutcome.Failed, ex.Message);
                }

                if (check is not null)
                    await signal.ReportAsync(check, cancellationToken);

                // Mesmo que esta consulta tenha falhado (sem internet), a versão já baixada pode entrar.
                if (_stagedSha is not null)
                {
                    await ReplaceWhenClosedAsync(UpdateConstants.CheckInterval, cancellationToken);
                    if (_stagedSha is not null)
                        continue;   // ainda aberta: confere se já saiu outra versão e volta a esperar
                }
                _failures = check is { Outcome: UpdateOutcome.Failed or UpdateOutcome.WaitingToClose } ? _failures + 1 : 0;
                await Task.Delay(UpdateConstants.NextCheck(_failures), cancellationToken);
            }
        }
        catch (OperationCanceledException)
        {
            // Serviço parando.
        }
    }

    /// <summary>Apaga o executável antigo deixado pela última atualização.</summary>
    public static void RemoveLeftovers(IAppLog log)
    {
        foreach (var leftover in UpdateHandover.Leftovers(ServiceConstants.InstalledExecutable))
        {
            try
            {
                File.Delete(leftover);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                log.Write(LogLevel.Warning, $"Não foi possível apagar {Path.GetFileName(leftover)}: {ex.Message}");
            }
        }
    }

    /// <returns>Como ficou, para o painel; null fora do programa instalado.</returns>
    private async Task<UpdateCheck?> CheckOnceAsync(CancellationToken cancellationToken)
    {
        var current = Environment.ProcessPath ?? "";
        if (!string.Equals(Path.GetFullPath(current), Path.GetFullPath(ServiceConstants.InstalledExecutable),
                StringComparison.OrdinalIgnoreCase))
            return null;

        var publicKey = UpdateConstants.PublicKeyXml(typeof(Program).Assembly);
        if (publicKey is null)
        {
            if (!_warnedNoKey)
                log.Write(LogLevel.Warning, "Atualização automática desligada: esta versão não tem a chave de atualização.");
            _warnedNoKey = true;
            return new UpdateCheck(UpdateOutcome.Disabled);
        }

        using var http = new HttpClient(new HttpClientHandler { AllowAutoRedirect = false })
        {
            Timeout = TimeSpan.FromMinutes(5),
        };
        http.DefaultRequestHeaders.UserAgent.ParseAdd($"WPSupportTools/{AppInfo.Version}");

        var manifestBytes = await DownloadAsync(http, UpdateConstants.ManifestUrl, 64 * 1024, cancellationToken);
        if (manifestBytes is null)
            return new UpdateCheck(UpdateOutcome.NothingPublished);   // ainda não há versão publicada para as unidades

        var manifest = UpdateManifest.TryParse(System.Text.Encoding.UTF8.GetString(manifestBytes));
        if (manifest is null)
        {
            log.Write(LogLevel.Warning, "Atualização: latest.json inválido; ignorado.");
            return new UpdateCheck(UpdateOutcome.Failed, "latest.json inválido");
        }

        if (!UpdateVerifier.IsNewer(manifest.Version, AppInfo.Version))
        {
            if (_stagedSha is not null)
            {
                _stagedSha = null;   // a publicação voltou atrás antes da troca
                File.Delete(UpdateHandover.StagedFile(current));
            }
            return new UpdateCheck(UpdateOutcome.UpToDate);
        }

        if (!UpdateVerifier.SignatureIsValid(manifest, publicKey))
        {
            log.Write(LogLevel.Error, $"Atualização {manifest.Version} recusada: assinatura inválida.");
            return new UpdateCheck(UpdateOutcome.Failed, $"{manifest.Version}: assinatura inválida");
        }

        if (manifest.Size > UpdateConstants.MaxExecutableSize)
        {
            log.Write(LogLevel.Error, $"Atualização {manifest.Version} recusada: arquivo grande demais.");
            return new UpdateCheck(UpdateOutcome.Failed, $"{manifest.Version}: arquivo grande demais");
        }

        var waiting = new UpdateCheck(UpdateOutcome.WaitingToClose, $"{manifest.Version} baixada: entra quando fecharem o programa");
        var stagedPath = UpdateHandover.StagedFile(current);
        if (_stagedSha == manifest.Sha256 && File.Exists(stagedPath))
            return waiting;

        log.Write(LogLevel.Info, $"Baixando atualização {AppInfo.Version} → {manifest.Version}.");
        var exe = await DownloadAsync(http, UpdateConstants.ExecutableUrl, manifest.Size, cancellationToken);
        if (exe is null || !UpdateVerifier.FileMatches(manifest, exe))
        {
            log.Write(LogLevel.Error, $"Atualização {manifest.Version} recusada: arquivo baixado não confere com o publicado.");
            return new UpdateCheck(UpdateOutcome.Failed, $"{manifest.Version}: arquivo baixado não confere");
        }

        // Com outro nome até estar conferido: a janela já avisa quando vê o arquivo ".new".
        var newPath = current + ".part";
        await File.WriteAllBytesAsync(newPath, exe, cancellationToken);

        var fileVersion = FileVersionInfo.GetVersionInfo(newPath).FileVersion ?? "";
        if (!UpdateVerifier.SameVersion(fileVersion, manifest.Version))
        {
            File.Delete(newPath);
            log.Write(LogLevel.Error, $"Atualização recusada: o arquivo é da versão {fileVersion}, esperado {manifest.Version}.");
            return new UpdateCheck(UpdateOutcome.Failed, $"{manifest.Version}: o arquivo é da versão {fileVersion}");
        }

        File.Move(newPath, stagedPath, overwrite: true);
        _stagedSha = manifest.Sha256;
        log.Write(LogLevel.Info, $"Versão {manifest.Version} baixada e conferida; entra quando o programa for fechado.");
        return waiting;
    }

    /// <summary>Troca assim que nenhuma janela estiver em uso; desiste depois de <paramref name="limit"/>.</summary>
    private async Task ReplaceWhenClosedAsync(TimeSpan limit, CancellationToken cancellationToken)
    {
        var current = ServiceConstants.InstalledExecutable;
        var clock = Stopwatch.StartNew();
        while (clock.Elapsed < limit && _stagedSha is not null)
        {
            if (!UpdateHandover.IsInUse(current))
            {
                // Nunca troca no meio de uma manutenção.
                await maintenance.WaitAsync(cancellationToken);
                try
                {
                    if (!UpdateHandover.IsInUse(current))
                        Replace(current);
                }
                finally
                {
                    maintenance.Release();
                }
            }
            await Task.Delay(TimeSpan.FromMilliseconds(500), cancellationToken);
        }
    }

    /// <summary>Troca o arquivo e encerra o processo; só volta se não conseguiu trocar.</summary>
    private void Replace(string current)
    {
        var oldPath = UpdateHandover.AsidePath(current);
        try
        {
            File.Move(current, oldPath);      // permitido com o programa em execução
            File.Move(UpdateHandover.StagedFile(current), current);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            if (!File.Exists(current) && File.Exists(oldPath))
                File.Move(oldPath, current);
            _stagedSha = null;
            log.Write(LogLevel.Warning, $"Atualização: não deu para trocar o arquivo agora ({ex.Message}).");
            return;
        }

        log.Write(LogLevel.Info, "Programa atualizado. Reiniciando o serviço.");

        // O Windows reinicia o serviço (configurado na instalação), já com o arquivo novo.
        Environment.Exit(1);
    }

    /// <summary>Baixa seguindo redirecionamentos só para endereços permitidos. Null se não existir (404).</summary>
    private static async Task<byte[]?> DownloadAsync(HttpClient http, string url, long maxBytes, CancellationToken ct)
    {
        var uri = new Uri(url);
        for (var redirect = 0; redirect <= MaxRedirects; redirect++)
        {
            if (!UpdateConstants.IsAllowedHost(uri))
                throw new InvalidOperationException($"Endereço não permitido: {uri.Host}");

            using var response = await http.GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, ct);
            if (response.StatusCode is HttpStatusCode.Moved or HttpStatusCode.Found or HttpStatusCode.SeeOther or
                HttpStatusCode.TemporaryRedirect or HttpStatusCode.PermanentRedirect)
            {
                uri = response.Headers.Location is { } location
                    ? (location.IsAbsoluteUri ? location : new Uri(uri, location))
                    : throw new InvalidOperationException("Redirecionamento sem destino.");
                continue;
            }

            if (response.StatusCode == HttpStatusCode.NotFound)
                return null;
            response.EnsureSuccessStatusCode();

            if (response.Content.Headers.ContentLength > maxBytes)
                throw new InvalidOperationException("Arquivo maior que o esperado.");

            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var buffer = new MemoryStream();
            var chunk = new byte[81920];
            int read;
            var clock = Stopwatch.StartNew();
            // O Timeout do HttpClient não vale para o conteúdo: sem isto, uma conexão travada prenderia a atualização.
            using var stalled = CancellationTokenSource.CreateLinkedTokenSource(ct);
            stalled.CancelAfter(MaxSilence);
            while ((read = await stream.ReadAsync(chunk, stalled.Token)) > 0)
            {
                stalled.CancelAfter(MaxSilence);
                if (buffer.Length + read > maxBytes)
                    throw new InvalidOperationException("Arquivo maior que o esperado.");
                buffer.Write(chunk, 0, read);
                var early = TimeSpan.FromSeconds((double)buffer.Length / UpdateConstants.MaxDownloadSpeed) - clock.Elapsed;
                if (early > TimeSpan.FromMilliseconds(50))
                    await Task.Delay(early, ct);
            }

            return buffer.ToArray();
        }

        throw new InvalidOperationException("Redirecionamentos demais.");
    }
}
