using System.Reflection;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using WPSupportTools.Core.Logging;

namespace WPSupportTools.Core.Modules.Technician;

/// <summary>De onde o programa é instalado.</summary>
public enum ProgramSource { Catalog, RustDeskRelease, ConvertSite, MicrosoftOffice }

/// <summary>Programa que um PC de unidade precisa ter.</summary>
/// <param name="Id">Código no catálogo da Microsoft, o mesmo do winget (ex.: "Google.Chrome").</param>
/// <param name="InstalledNames">Começo do nome em "Aplicativos instalados", para saber se o PC já tem.</param>
/// <param name="Publisher">
/// Nome na assinatura digital, para quem publica a versão nova no mesmo endereço: até o catálogo acompanhar, o SHA-256
/// não bate, e o arquivo só é aceito se estiver assinado por este fabricante. Null = só vale o SHA-256.
/// </param>
/// <param name="StartsChecked">Já vem marcado quando falta no PC. Falso para o que depende de licença.</param>
/// <param name="PerUserToo">O instalador do fabricante também instala só para um usuário: conta como já instalado.</param>
public sealed record SetupProgram(
    string Id, string Name, string Description, IReadOnlyList<string> InstalledNames,
    ProgramSource Source = ProgramSource.Catalog, string? Publisher = null,
    bool StartsChecked = true, bool PerUserToo = false);

/// <summary>Lista fechada da WP (pedido do suporte em 11/12; Convert Touch e Office em 29/12). Só o que está aqui pode ser instalado.</summary>
public static class SetupCatalog
{
    public const string RustDeskId = "RustDesk";

    public static IReadOnlyList<SetupProgram> Programs { get; } =
    [
        new("AnyDesk.AnyDesk", "AnyDesk", "Acesso remoto", ["AnyDesk"], Publisher: "AnyDesk Software GmbH"),
        new(RustDeskId, "RustDesk", "Acesso remoto, já com o servidor da WP", ["RustDesk"], ProgramSource.RustDeskRelease),
        new("Google.Chrome", "Google Chrome", "Navegador", ["Google Chrome"], Publisher: "Google LLC"),
        new("Adobe.Acrobat.Reader.64-bit", "Adobe Acrobat Reader", "Leitor de PDF", ["Adobe Acrobat"]),
        new("RARLab.WinRAR", "WinRAR", "Arquivos compactados", ["WinRAR"]),
        new("Flameshot.Flameshot", "Flameshot", "Captura de tela", ["Flameshot"]),
        new("ConvertTouch", "Convert Touch", "Telefone do ramal no computador", ["Convert Touch"], ProgramSource.ConvertSite,
            Publisher: "CONVERT COMPANY LTDA", PerUserToo: true),
        new("Microsoft.Office", "Office Professional Plus 2016", "Word, Excel, PowerPoint e Outlook. Marque só se este PC tiver licença",
            ["Microsoft Office ", "Microsoft 365"], ProgramSource.MicrosoftOffice, Publisher: "Microsoft Corporation", StartsChecked: false),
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

/// <summary>Incomplete = o programa está no PC, mas a configuração da WP não entrou.</summary>
public enum SetupOutcome { Installed, AlreadyInstalled, Incomplete, Failed }

/// <param name="InstalledAs">Nome com que já está instalado; null = falta.</param>
/// <param name="Pending">Já instalado, mas com algo da WP por configurar (ex.: RustDesk sem o servidor); null = nada.</param>
public sealed record SetupState(SetupProgram Program, string? InstalledAs, string? Pending);

public sealed record SetupResult(SetupProgram Program, SetupOutcome Outcome, string Message);

/// <summary>Instala no Windows. Nos testes é trocado por um falso.</summary>
public interface IProgramInstaller
{
    /// <summary>Nomes dos programas instalados para o computador.</summary>
    Task<IReadOnlyList<string>> InstalledNamesAsync(CancellationToken cancellationToken);

    /// <summary>Instala e espera terminar. Lança exceção com o motivo se não der. Devolve um aviso, se houver.</summary>
    Task<string?> InstallAsync(SetupProgram program, CancellationToken cancellationToken);

    /// <summary>O que falta configurar num programa já instalado; null = nada. Só lê.</summary>
    Task<string?> PendingSetupAsync(SetupProgram program, CancellationToken cancellationToken) => Task.FromResult<string?>(null);

    /// <summary>Configura o que <see cref="PendingSetupAsync"/> apontou. Devolve o que fez; exceção com o motivo se não der.</summary>
    Task<string> FinishSetupAsync(SetupProgram program, CancellationToken cancellationToken) => Task.FromResult("");
}

/// <summary>Instala os programas marcados, um por vez, e confere se entraram mesmo.</summary>
public sealed class ProgramSetup(IProgramInstaller installer, IAppLog log)
{
    /// <summary>A lista da WP, com o que este PC já tem e o que falta configurar.</summary>
    public async Task<IReadOnlyList<SetupState>> ReadAsync(CancellationToken cancellationToken)
    {
        var installed = await installer.InstalledNamesAsync(cancellationToken);
        var list = new List<SetupState>();
        foreach (var program in SetupCatalog.Programs)
        {
            var name = SetupCatalog.InstalledNameOf(program, installed);
            list.Add(new SetupState(program, name, name is null ? null : await PendingAsync(program, cancellationToken)));
        }
        return list;
    }

    private async Task<string?> PendingAsync(SetupProgram program, CancellationToken cancellationToken)
    {
        try
        {
            return await installer.PendingSetupAsync(program, cancellationToken);
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            log.Write(LogLevel.Warning, $"Instalar programas: não deu para conferir a configuração de {program.Name}: {ex.Message}");
            return "Instalado, mas não deu para conferir a configuração";
        }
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
                result = await FinishAsync(program, SetupOutcome.AlreadyInstalled, "Já estava instalado.", cancellationToken);
            }
            else
            {
                var note = await installer.InstallAsync(program, cancellationToken);
                var present = SetupCatalog.InstalledNameOf(program, await installer.InstalledNamesAsync(cancellationToken)) is not null;
                result = !present ? new SetupResult(program, SetupOutcome.Failed, "O instalador terminou, mas o programa não apareceu no PC.")
                    : await FinishAsync(program, SetupOutcome.Installed, note is null ? "Instalado." : $"Instalado. {note}", cancellationToken);
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException || !cancellationToken.IsCancellationRequested)
        {
            result = new SetupResult(program, SetupOutcome.Failed, $"Não foi possível instalar: {ex.Message}");
        }

        log.Write(result.Outcome is SetupOutcome.Failed or SetupOutcome.Incomplete ? LogLevel.Warning : LogLevel.Info,
            $"Instalar programas: {program.Name}: {result.Message}");
        return result;
    }

    /// <summary>O programa está no PC: configura o que faltar, sem o técnico precisar fazer nada à mão.</summary>
    private async Task<SetupResult> FinishAsync(SetupProgram program, SetupOutcome outcome, string message, CancellationToken cancellationToken)
    {
        if (await PendingAsync(program, cancellationToken) is null)
            return new SetupResult(program, outcome, message);
        try
        {
            return new SetupResult(program, outcome, $"{message} {await installer.FinishSetupAsync(program, cancellationToken)}".Trim());
        }
        catch (Exception ex) when (!cancellationToken.IsCancellationRequested)
        {
            return new SetupResult(program, SetupOutcome.Incomplete, $"{message} Mas faltou configurar: {ex.Message}");
        }
    }
}
