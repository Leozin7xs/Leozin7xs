using System.Text.RegularExpressions;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Modules.Unilab;

/// <summary>Instalador do UniLab publicado pela Uniware.</summary>
/// <param name="Source">Endereço da lista em que ele está; o arquivo fica ao lado.</param>
/// <param name="Sha512">Código de conferência anunciado (base64); null = a lista não informa.</param>
public sealed record UnilabInstaller(string FileName, Version Version, bool Is64Bit, Uri Source, string? Sha512 = null)
{
    public Uri Url => new(Source, FileName);
}

/// <summary>
/// Regras do UniLab novo (Unilab Cloud): onde a Uniware publica, escolha do instalador e conferência do arquivo
/// baixado. O instalador não tem assinatura digital, então o app só aceita o arquivo se vier de um dos endereços
/// oficiais (HTTPS), tiver o tamanho e o código de conferência anunciados e os dados internos disserem UNIWARE / Unilab
/// na mesma versão do nome do arquivo.
/// </summary>
public static partial class UnilabRelease
{
    /// <summary>De onde o próprio UniLab se atualiza. A 2.0.0 (28/12/2026) saiu só aqui; a página continuou na 0.1.58.</summary>
    public static readonly Uri Feed = new("https://updates.uniware.com.br/unilab-cloud/latest.yml");

    /// <summary>Página de downloads.</summary>
    public static readonly Uri Page = new("https://uniware.com.br/updates/cloud/novo/");

    private static readonly TimeSpan AnswerWithin = TimeSpan.FromSeconds(15);

    public const string ExpectedCompany = "UNIWARE";
    public const string ExpectedProduct = "Unilab";

    /// <summary>Menor tamanho aceitável (o instalador tem ~100 MB): evita instalar página de erro salva como .exe.</summary>
    public const long MinimumSize = 20L * 1024 * 1024;

    [GeneratedRegex("""href\s*=\s*["']?(Unilab-(\d+(?:\.\d+){1,3})-win(-x64)?\.exe)["'\s>]""", RegexOptions.IgnoreCase)]
    private static partial Regex InstallerLink();

    [GeneratedRegex(@"url:\s*(Unilab-(\d+(?:\.\d+){1,3})-win(-x64)?\.exe)\s+sha512:\s*([A-Za-z0-9+/]{86}==)", RegexOptions.IgnoreCase)]
    private static partial Regex FeedFile();

    [GeneratedRegex(@"^Unilab(\s+\d[\d.]*)?$", RegexOptions.IgnoreCase)]
    private static partial Regex UnilabName();

    /// <summary>
    /// Instaladores dos dois endereços, os da atualização primeiro (têm código de conferência). Um deles fora do ar não
    /// atrapalha; com os dois, lança o erro do último.
    /// </summary>
    public static async Task<IReadOnlyList<UnilabInstaller>> FindAsync(IUnilabSetup setup, Action<string> log, CancellationToken cancellationToken)
    {
        var found = new List<UnilabInstaller>();
        HttpRequestException? error = null;
        foreach (var (address, parse) in new (Uri, Func<string, IReadOnlyList<UnilabInstaller>>)[] { (Feed, ParseFeed), (Page, Parse) })
        {
            using var timer = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timer.CancelAfter(AnswerWithin);
            try
            {
                found.AddRange(parse(await setup.GetPageAsync(address, timer.Token)));
            }
            catch (Exception ex) when (ex is HttpRequestException || (ex is OperationCanceledException && !cancellationToken.IsCancellationRequested))
            {
                error = ex as HttpRequestException ?? new HttpRequestException($"{address.Host} demorou demais para responder.", ex);
                log($"UniLab: {address.Host} não respondeu ({ex.Message}).");
            }
        }
        return found.Count == 0 && error is not null ? throw error : found;
    }

    /// <summary>Instaladores da lista de atualização (latest.yml).</summary>
    public static IReadOnlyList<UnilabInstaller> ParseFeed(string yaml) =>
        FeedFile().Matches(yaml)
            .Select(m => new UnilabInstaller(m.Groups[1].Value, Version.Parse(m.Groups[2].Value), m.Groups[3].Success, Feed, m.Groups[4].Value))
            .ToList();

    /// <summary>Instaladores do Windows listados na página.</summary>
    public static IReadOnlyList<UnilabInstaller> Parse(string html) =>
        InstallerLink().Matches(html)
            .Select(m => new UnilabInstaller(m.Groups[1].Value, Version.Parse(m.Groups[2].Value), m.Groups[3].Success, Page))
            .DistinctBy(i => i.FileName, StringComparer.OrdinalIgnoreCase)
            .ToList();

    /// <summary>A versão mais nova; no Windows 64 bits prefere o instalador x64, senão o universal.</summary>
    public static UnilabInstaller? Choose(IReadOnlyList<UnilabInstaller> installers, bool is64BitWindows)
    {
        var newest = installers.Select(i => i.Version).DefaultIfEmpty().Max();
        if (newest is null)
            return null;

        var candidates = installers.Where(i => i.Version == newest).ToList();
        return is64BitWindows
            ? candidates.FirstOrDefault(i => i.Is64Bit) ?? candidates.FirstOrDefault(i => !i.Is64Bit)
            : candidates.FirstOrDefault(i => !i.Is64Bit);
    }

    /// <summary>"Unilab" ou "Unilab 0.1.58" em Programas e Recursos (não confunde com UniSenha etc.).</summary>
    public static bool IsUnilabDisplayName(string? displayName) =>
        displayName is not null && UnilabName().IsMatch(displayName.Trim());

    /// <summary>A versão instalada já é a mais nova (ou mais nova que ela)?</summary>
    public static bool IsUpToDate(string? installed, Version latest) =>
        TryVersion(installed) is { } current && Normalize(current) >= Normalize(latest);

    /// <summary>Motivo para recusar o arquivo baixado, ou null se ele passou na conferência.</summary>
    public static string? Problem(ExecutableInfo file, long? announcedSize, UnilabInstaller installer)
    {
        if (file.Length < MinimumSize)
            return $"o arquivo tem só {file.Length / 1024} KB";
        if (announcedSize is { } size && size != file.Length)
            return $"o tamanho ({file.Length} bytes) é diferente do anunciado pelo site ({size} bytes)";
        if (installer.Sha512 is not null && file.Sha512 != installer.Sha512)
            return "o código de conferência é diferente do anunciado pela Uniware";
        if (!string.Equals(file.Company, ExpectedCompany, StringComparison.OrdinalIgnoreCase))
            return $"o fabricante é \"{file.Company ?? "(vazio)"}\", não {ExpectedCompany}";
        if (!string.Equals(file.Product, ExpectedProduct, StringComparison.OrdinalIgnoreCase))
            return $"o produto é \"{file.Product ?? "(vazio)"}\", não {ExpectedProduct}";
        if (TryVersion(file.ProductVersion) is not { } version || Normalize(version) != Normalize(installer.Version))
            return $"a versão interna ({file.ProductVersion ?? "vazia"}) não é a {installer.Version}";
        return null;
    }

    private static Version? TryVersion(string? text)
    {
        if (string.IsNullOrWhiteSpace(text))
            return null;
        var digits = Regex.Match(text, @"\d+(\.\d+){1,3}");
        return digits.Success && Version.TryParse(digits.Value, out var v) ? v : null;
    }

    private static Version Normalize(Version v) =>
        new(v.Major, v.Minor, Math.Max(v.Build, 0), Math.Max(v.Revision, 0));
}
