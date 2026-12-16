using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WPSupportTools.Core.Logging;

namespace WPSupportTools.Core.Modules.Technician;

/// <summary>De onde o programa é instalado.</summary>
public enum ProgramSource { Winget, RustDeskRelease }

/// <summary>Programa que um PC de unidade precisa ter.</summary>
/// <param name="Id">Código no winget (ex.: "Google.Chrome").</param>
/// <param name="InstalledNames">Começo do nome em "Aplicativos instalados", para saber se o PC já tem.</param>
public sealed record SetupProgram(
    string Id, string Name, string Description, IReadOnlyList<string> InstalledNames, ProgramSource Source = ProgramSource.Winget);

/// <summary>Lista fechada da WP (pedido do suporte em 11/12). Só o que está aqui pode ser instalado.</summary>
public static class SetupCatalog
{
    public const string RustDeskId = "RustDesk";

    public static IReadOnlyList<SetupProgram> Programs { get; } =
    [
        new("AnyDesk.AnyDesk", "AnyDesk", "Acesso remoto", ["AnyDesk"]),
        new(RustDeskId, "RustDesk", "Acesso remoto, já com o servidor da WP", ["RustDesk"], ProgramSource.RustDeskRelease),
        new("Google.Chrome", "Google Chrome", "Navegador", ["Google Chrome"]),
        new("Adobe.Acrobat.Reader.64-bit", "Adobe Acrobat Reader", "Leitor de PDF", ["Adobe Acrobat"]),
        new("RARLab.WinRAR", "WinRAR", "Arquivos compactados", ["WinRAR"]),
        new("Flameshot.Flameshot", "Flameshot", "Captura de tela", ["Flameshot"]),
    ];

    /// <summary>O PC já tem? Compara com o começo do nome instalado ("Rustdesk Custom", do UniLab, não é o RustDesk da WP).</summary>
    public static string? InstalledNameOf(SetupProgram program, IReadOnlyList<string> installed) =>
        installed.FirstOrDefault(name => program.InstalledNames.Any(known =>
            name.StartsWith(known, StringComparison.OrdinalIgnoreCase)) && !IsOtherRustDesk(program, name));

    private static bool IsOtherRustDesk(SetupProgram program, string name) =>
        program.Id == RustDeskId && !string.Equals(name.Trim(), "RustDesk", StringComparison.OrdinalIgnoreCase);
}

/// <summary>
/// Servidor RustDesk da WP, injetado pela compilação no GitHub (segredo WPST_RUSTDESK), em JSON base64:
/// {"host","relay","api","key"}. Não tem senha: a "key" é a chave pública do servidor.
/// </summary>
public sealed record RustDeskServer(
    [property: JsonPropertyName("host")] string Host,
    [property: JsonPropertyName("relay")] string Relay,
    [property: JsonPropertyName("api")] string Api,
    [property: JsonPropertyName("key")] string Key)
{
    public static RustDeskServer? FromBuild(Assembly? entry = null) =>
        Parse((entry ?? Assembly.GetEntryAssembly())?
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "RustDeskServer")?.Value);

    public static RustDeskServer? Parse(string? encoded)
    {
        if (string.IsNullOrWhiteSpace(encoded))
            return null;
        try
        {
            var server = JsonSerializer.Deserialize<RustDeskServer>(Convert.FromBase64String(encoded.Trim()));
            return server is { Host.Length: > 0, Key.Length: > 0 }
                ? server with { Relay = server.Relay ?? "", Api = server.Api ?? "" }
                : null;
        }
        catch (Exception ex) when (ex is FormatException or JsonException)
        {
            return null;
        }
    }

    /// <summary>
    /// Texto que o RustDesk importa em "--config": o JSON em base64 (URL, sem "=") escrito de trás para a frente, o
    /// mesmo formato do botão "Exportar configuração do servidor".
    /// </summary>
    public string ToConfigText()
    {
        var json = JsonSerializer.SerializeToUtf8Bytes(new { key = Key, host = Host, api = Api, relay = Relay });
        var text = Convert.ToBase64String(json).TrimEnd('=').Replace('+', '-').Replace('/', '_').ToCharArray();
        Array.Reverse(text);
        return new string(text);
    }

    /// <summary>
    /// O mesmo texto, para colar em Configurações → Rede → "Importar configuração do servidor". A tela do RustDesk
    /// exporta com os "=" do base64 (que, invertido, ficam na frente).
    /// </summary>
    public string ToClipboardText()
    {
        var text = ToConfigText();
        return new string('=', (4 - text.Length % 4) % 4) + text;
    }
}

public enum SetupOutcome { Installed, AlreadyInstalled, Failed }

public sealed record SetupResult(SetupProgram Program, SetupOutcome Outcome, string Message);

/// <summary>Instala no Windows. Nos testes é trocado por um falso.</summary>
public interface IProgramInstaller
{
    /// <summary>Nomes dos programas instalados para o computador.</summary>
    Task<IReadOnlyList<string>> InstalledNamesAsync(CancellationToken cancellationToken);

    /// <summary>Instala e espera terminar. Lança exceção com o motivo se não der. Devolve um aviso, se houver.</summary>
    Task<string?> InstallAsync(SetupProgram program, CancellationToken cancellationToken);
}

/// <summary>Instala os programas marcados, um por vez, e confere se entraram mesmo.</summary>
public sealed class ProgramSetup(IProgramInstaller installer, IAppLog log)
{
    /// <summary>Programa da lista → nome com que já está instalado (null = falta).</summary>
    public async Task<IReadOnlyList<(SetupProgram Program, string? InstalledAs)>> ReadAsync(CancellationToken cancellationToken)
    {
        var installed = await installer.InstalledNamesAsync(cancellationToken);
        return SetupCatalog.Programs.Select(p => (p, SetupCatalog.InstalledNameOf(p, installed))).ToList();
    }

    public async Task<SetupResult> InstallAsync(SetupProgram program, CancellationToken cancellationToken)
    {
        if (!SetupCatalog.Programs.Contains(program))
            throw new ArgumentException("Programa fora da lista da WP.", nameof(program));

        SetupResult result;
        try
        {
            if (SetupCatalog.InstalledNameOf(program, await installer.InstalledNamesAsync(cancellationToken)) is not null)
            {
                result = new SetupResult(program, SetupOutcome.AlreadyInstalled, "Já estava instalado.");
            }
            else
            {
                var note = await installer.InstallAsync(program, cancellationToken);
                var present = SetupCatalog.InstalledNameOf(program, await installer.InstalledNamesAsync(cancellationToken)) is not null;
                result = !present ? new SetupResult(program, SetupOutcome.Failed, "O instalador terminou, mas o programa não apareceu no PC.")
                    : note is null ? new SetupResult(program, SetupOutcome.Installed, "Instalado.")
                    : new SetupResult(program, SetupOutcome.Installed, $"Instalado. {note}");
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            result = new SetupResult(program, SetupOutcome.Failed, $"Não foi possível instalar: {ex.Message}");
        }

        log.Write(result.Outcome == SetupOutcome.Failed ? LogLevel.Warning : LogLevel.Info, $"Instalar programas: {program.Name}: {result.Message}");
        return result;
    }
}
