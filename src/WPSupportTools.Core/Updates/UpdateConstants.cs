using System.Reflection;

namespace WPSupportTools.Core.Updates;

/// <summary>De onde as unidades buscam atualizações (só leitura, nada é enviado).</summary>
public static class UpdateConstants
{
    /// <summary>
    /// Versão aprovada para as unidades (release "unidades" no GitHub). Até a v0.9.13 o endereço era Leozin7xs/Leozin7xs: o
    /// GitHub encaminha para este enquanto ninguém criar outro repositório com aquele nome.
    /// </summary>
    public const string ManifestUrl = "https://github.com/grupowp-ti/wp-support-tools/releases/download/unidades/latest.json";

    public const string ExecutableUrl = "https://github.com/grupowp-ti/wp-support-tools/releases/download/unidades/WPSupportTools.exe";

    /// <summary>Únicos endereços aceitos (o GitHub redireciona os downloads para githubusercontent.com).</summary>
    public static bool IsAllowedHost(Uri uri) =>
        uri.Scheme == Uri.UriSchemeHttps &&
        (uri.Host.Equals("github.com", StringComparison.OrdinalIgnoreCase) ||
         uri.Host.EndsWith(".githubusercontent.com", StringComparison.OrdinalIgnoreCase));

    /// <summary>A consulta é um arquivo de menos de 1 KB: a unidade vê o aviso poucos minutos depois da publicação.</summary>
    public static readonly TimeSpan CheckInterval = TimeSpan.FromMinutes(10);

    /// <summary>Depois de erros seguidos, espera cada vez mais (10 min, 20, 40...), para não baixar à toa.</summary>
    public static TimeSpan NextCheck(int failuresInARow) =>
        CheckInterval * Math.Min(Math.Pow(2, Math.Max(0, failuresInARow - 1)), 36);   // no máximo 6 h

    /// <summary>Velocidade máxima do download (bytes por segundo): não ocupa a internet da unidade.</summary>
    public const int MaxDownloadSpeed = 1024 * 1024;
    public static readonly TimeSpan FirstCheckDelay = TimeSpan.FromMinutes(1);
    public const long MaxExecutableSize = 200L * 1024 * 1024;

    /// <summary>
    /// Chave pública (XML RSA, em base64) embutida no .exe pela compilação no GitHub. Sem ela, a
    /// atualização automática fica desligada.
    /// </summary>
    public static string? PublicKeyXml(Assembly assembly)
    {
        var encoded = assembly.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "UpdatePublicKey")?.Value;
        if (string.IsNullOrWhiteSpace(encoded))
            return null;

        try
        {
            return System.Text.Encoding.UTF8.GetString(Convert.FromBase64String(encoded));
        }
        catch (FormatException)
        {
            return null;
        }
    }
}
