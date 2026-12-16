using System.Reflection;
using System.Security.Cryptography;

namespace WPSupportTools.Core.Modules.Technician;

/// <summary>
/// Senha da Área do técnico. O .exe é público, então nele vai só o resumo (PBKDF2-SHA256, com sal), gerado pela
/// compilação no GitHub a partir do segredo WPST_SENHA_TECNICO: "iterações.sal.resumo" (base64).
/// Sem o segredo (ou com o valor estragado) a área não abre: nunca fica aberta por engano.
/// </summary>
public sealed class TechnicianPassword
{
    public const int MaxAttempts = 5;
    private const int MinIterations = 100_000;

    private readonly int _iterations;
    private readonly byte[] _salt;
    private readonly byte[] _hash;

    private TechnicianPassword(int iterations, byte[] salt, byte[] hash) => (_iterations, _salt, _hash) = (iterations, salt, hash);

    public int FailedAttempts { get; private set; }

    public bool IsLocked => FailedAttempts >= MaxAttempts;

    /// <summary>A senha embutida neste .exe; null se a versão saiu sem ela (ex.: compilação local).</summary>
    public static TechnicianPassword? FromBuild(Assembly? entry = null) =>
        Parse((entry ?? Assembly.GetEntryAssembly())?
            .GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(a => a.Key == "TechnicianPasswordHash")?.Value);

    public static TechnicianPassword? Parse(string? encoded)
    {
        var parts = (encoded ?? "").Trim().Split('.');
        if (parts.Length != 3 || !int.TryParse(parts[0], out var iterations) || iterations < MinIterations)
            return null;
        try
        {
            var salt = Convert.FromBase64String(parts[1]);
            var hash = Convert.FromBase64String(parts[2]);
            return salt.Length >= 16 && hash.Length == 32 ? new TechnicianPassword(iterations, salt, hash) : null;
        }
        catch (FormatException)
        {
            return null;
        }
    }

    /// <summary>Confere a senha. Depois de <see cref="MaxAttempts"/> erros recusa tudo, até a certa.</summary>
    public bool Check(string typed)
    {
        if (IsLocked)
            return false;
        var computed = Rfc2898DeriveBytes.Pbkdf2(typed, _salt, _iterations, HashAlgorithmName.SHA256, _hash.Length);
        if (CryptographicOperations.FixedTimeEquals(computed, _hash))
        {
            FailedAttempts = 0;
            return true;
        }
        FailedAttempts++;
        return false;
    }
}
