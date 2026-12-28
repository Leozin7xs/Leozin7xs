using System.Text.Json;

namespace WPSupportTools.Core.Modules.Technician;

/// <summary>
/// Instalador oficial de um programa, lido do catálogo público da Microsoft (github.com/microsoft/winget-pkgs), o mesmo
/// que o winget usa: endereço no site do fabricante, SHA-256 e opções para instalar sem janela. Lendo o catálogo direto,
/// o PC não precisa ter o winget, que falta ou não abre em muito Windows recém-instalado.
/// </summary>
/// <param name="Arguments">Opções do .exe para instalar sem janela; vazio no .msi (quem instala é o msiexec).</param>
public sealed record OfficialInstaller(string Url, string Sha256, bool IsMsi, string Arguments)
{
    private const string Repository = "microsoft/winget-pkgs";

    /// <summary>"RARLab.WinRAR" fica em manifests/r/RARLab/WinRAR.</summary>
    internal static string FolderOf(string id) => $"manifests/{char.ToLowerInvariant(id[0])}/{id.Replace('.', '/')}";

    internal static string VersionsUrl(string id) => $"https://api.github.com/repos/{Repository}/contents/{FolderOf(id)}";

    internal static string ManifestUrl(string id, string version) =>
        $"https://raw.githubusercontent.com/{Repository}/master/{FolderOf(id)}/{version}/{id}.installer.yaml";

    /// <summary>Maior versão na lista de pastas do GitHub. Null se não houver nenhuma.</summary>
    internal static string? NewestVersion(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.EnumerateArray()
            .Where(entry => entry.GetProperty("type").GetString() == "dir")
            .Select(entry => entry.GetProperty("name").GetString() ?? "")
            .Where(name => Version.TryParse(name, out _))
            .MaxBy(name => Version.Parse(name));
    }

    /// <summary>
    /// Lê só o que interessa do YAML: os campos do topo, os de cada item de "Installers" e os de "InstallerSwitches".
    /// Null se faltar algo ou se for um tipo que o app não sabe instalar sem janela.
    /// </summary>
    internal static OfficialInstaller? Read(string yaml)
    {
        var top = new Dictionary<string, string>();
        var items = new List<Dictionary<string, string>>();
        string block = "", itemBlock = "";
        foreach (var raw in yaml.Split('\n'))
        {
            var line = raw.TrimEnd();
            var text = line.TrimStart();
            if (text.Length == 0 || text[0] == '#')
                continue;
            var indent = line.Length - text.Length;
            var isItem = text.StartsWith("- ", StringComparison.Ordinal);
            if (isItem)
            {
                text = text[2..].TrimStart();
                indent += 2;
            }
            var colon = text.IndexOf(':');
            if (colon <= 0)
                continue;
            var key = text[..colon];
            var value = Unquote(text[(colon + 1)..].Trim());

            if (indent == 0)
                (block, itemBlock, top[key]) = (key, "", value);
            else if (block == "InstallerSwitches" && indent == 2 && !isItem)
                top["Switch." + key] = value;
            else if (block == "Installers")
            {
                if (isItem && indent == 2)
                    items.Add([]);
                if (items.Count == 0)
                    continue;
                if (indent == 2)
                    (itemBlock, items[^1][key]) = (key, value);
                else if (itemBlock == "InstallerSwitches" && indent == 4 && !isItem)
                    items[^1]["Switch." + key] = value;
            }
        }

        string Of(Dictionary<string, string> item, string key) => item.GetValueOrDefault(key) ?? top.GetValueOrDefault(key) ?? "";

        return items
            .Where(item => Of(item, "Architecture") is "x64" or "x86" && Of(item, "Scope") != "user")
            .OrderBy(item => Of(item, "Architecture") == "x64" ? 0 : 1)
            .ThenBy(item => Of(item, "InstallerLocale") switch { "pt-BR" => 0, "" => 1, "en" or "en-US" => 2, _ => 3 })
            .Select(item => Create(Of(item, "InstallerType"), Of(item, "InstallerUrl"), Of(item, "InstallerSha256"),
                $"{Of(item, "Switch.Silent")} {Of(item, "Switch.Custom")}".Trim(), Of(item, "Switch.Silent").Length > 0))
            .FirstOrDefault();
    }

    private static OfficialInstaller? Create(string type, string url, string sha256, string arguments, bool isSilent)
    {
        var isMsi = type is "msi" or "wix";
        if (!isMsi && (type is not ("exe" or "nullsoft" or "inno" or "burn") || !isSilent))
            return null;
        if (!url.StartsWith("https://", StringComparison.Ordinal) || sha256.Length != 64 || !sha256.All(char.IsAsciiHexDigit))
            return null;
        return new OfficialInstaller(url, sha256, isMsi, isMsi ? "" : arguments);
    }

    private static string Unquote(string value) => value.Length < 2 ? value : (value[0], value[^1]) switch
    {
        ('\'', '\'') => value[1..^1].Replace("''", "'"),
        ('"', '"') => value[1..^1].Replace("\\\"", "\"").Replace("\\\\", "\\"),
        _ => value,
    };
}
