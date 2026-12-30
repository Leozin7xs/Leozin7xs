namespace WPSupportTools.Core.Modules;

/// <param name="Browser">"chrome.exe" ou "msedge.exe".</param>
/// <param name="Profile">Pasta do perfil: "Default", "Profile 1"...</param>
/// <param name="InstalledId">Código do WhatsApp instalado por este navegador ("Instalar página como app"); null = só em aba.</param>
/// <param name="LastUse">Última vez em que o WhatsApp Web gravou algo ali; null = nunca.</param>
public sealed record WhatsAppPlace(string Browser, string Profile, string? InstalledId, DateTime? LastUse);

/// <summary>
/// Onde a pessoa usa o WhatsApp neste computador, para a mensagem ir para o que já está conectado e não pedir o código de
/// novo. Só olha nomes e datas de pastas; não abre nenhum arquivo do WhatsApp nem do navegador.
/// </summary>
public static class WhatsAppPlaces
{
    private const string InstalledPrefix = "_crx_";
    private static readonly (string Browser, string Folder)[] Browsers =
        [("chrome.exe", Path.Combine("Google", "Chrome", "User Data")), ("msedge.exe", Path.Combine("Microsoft", "Edge", "User Data"))];
    private static readonly EnumerationOptions Quiet = new() { IgnoreInaccessible = true };
    private static readonly EnumerationOptions QuietDeep = new() { IgnoreInaccessible = true, RecurseSubdirectories = true, MaxRecursionDepth = 6 };

    /// <summary>O usado há menos tempo primeiro.</summary>
    public static IReadOnlyList<WhatsAppPlace> InBrowsers(string localAppData) =>
        [.. from browser in Browsers
            from profile in Folders(Path.Combine(localAppData, browser.Folder))
            let lastUse = NewestFile(Path.Combine(profile, "IndexedDB", "https_web.whatsapp.com_0.indexeddb.leveldb"), Quiet)
            from id in InstalledIds(profile).Cast<string?>().DefaultIfEmpty(null)
            where id is not null || lastUse is not null
            orderby lastUse ?? DateTime.MinValue descending
            select new WhatsAppPlace(browser.Browser, Path.GetFileName(profile), id, lastUse)];

    /// <summary>Último uso do programa da Microsoft Store; null = não instalado ou nunca aberto.</summary>
    public static DateTime? StoreLastUse(string localAppData) =>
        NewestFile(Path.Combine(localAppData, "Packages", "5319275A.WhatsAppDesktop_cv1g1gvanyjgm", "LocalState"), QuietDeep);

    /// <summary>Último uso no Firefox.</summary>
    public static DateTime? FirefoxLastUse(string roamingAppData) =>
        Folders(Path.Combine(roamingAppData, "Mozilla", "Firefox", "Profiles"))
            .Select(p => NewestFile(Path.Combine(p, "storage", "default", "https+++web.whatsapp.com"), QuietDeep)).Max();

    /// <summary>Qual dos instalados é o desta janela. O Edge não diz: vale o usado há menos tempo.</summary>
    /// <param name="windowId">Identificação da janela: "Chrome._crx_hnpfj...", ou "web.whatsapp.com-4DFCD4DE_...!App" no Edge.</param>
    public static WhatsAppPlace? OfWindow(IEnumerable<WhatsAppPlace> places, string browser, string windowId)
    {
        var installed = places.Where(p => p.InstalledId is not null && p.Browser.Equals(browser, StringComparison.OrdinalIgnoreCase)).ToList();
        return installed.FirstOrDefault(p => IsWindowOf(p, windowId)) ?? installed.FirstOrDefault();
    }

    /// <summary>
    /// O Chrome encurta a identificação para caber em 64 letras, tirando o meio do código ("hnpfj" + "aidbinmjnm"), e fora do
    /// perfil principal põe o nome dele no fim, sem espaços (".UserData.Profile1").
    /// </summary>
    private static bool IsWindowOf(WhatsAppPlace place, string windowId)
    {
        var start = windowId.IndexOf(InstalledPrefix, StringComparison.Ordinal);
        if (start < 0)
            return false;
        var parts = windowId[(start + InstalledPrefix.Length)..].Split('.');
        var profile = parts.Length == 1 ? "Default" : parts[^1];
        return profile.Equals(place.Profile.Replace(" ", ""), StringComparison.OrdinalIgnoreCase) && IsShortened(parts[0], place.InstalledId!);
    }

    private static bool IsShortened(string shortened, string id) =>
        shortened.Length is >= 8 and <= 32 && Enumerable.Range(0, shortened.Length + 1).Any(i =>
            id.StartsWith(shortened[..i], StringComparison.Ordinal) && id.EndsWith(shortened[i..], StringComparison.Ordinal));

    /// <summary>O código muda conforme a versão do site que foi instalada: o que não muda é o ícone com o nome dele.</summary>
    private static IEnumerable<string> InstalledIds(string profile) =>
        Folders(Path.Combine(profile, "Web Applications"))
            .Where(f => Path.GetFileName(f).StartsWith(InstalledPrefix, StringComparison.Ordinal) && Directory.EnumerateFiles(f, "*WhatsApp*.ico", Quiet).Any())
            .Select(f => Path.GetFileName(f)[InstalledPrefix.Length..].TrimStart('_'));

    private static string[] Folders(string path) => Directory.Exists(path) ? Directory.GetDirectories(path, "*", Quiet) : [];

    private static DateTime? NewestFile(string folder, EnumerationOptions options) => Directory.Exists(folder)
        ? new DirectoryInfo(folder).EnumerateFiles("*", options).Select(f => (DateTime?)f.LastWriteTimeUtc).Max()
        : null;
}
