using WPSupportTools.Core.Logging;

namespace WPSupportTools.Core.Modules.Technician;

/// <summary>Lê e remove apps e programas do PC (para a Área do técnico).</summary>
public interface IAppInventory
{
    /// <summary>Apps da Store e programas instalados para o computador (não os de um usuário só).</summary>
    Task<IReadOnlyList<InstalledApp>> ReadAsync(CancellationToken cancellationToken);

    /// <summary>Remove. Lança exceção com o motivo se o desinstalador falhou.</summary>
    Task RemoveAsync(InstalledApp app, CancellationToken cancellationToken);

    Task<bool> IsInstalledAsync(InstalledApp app, CancellationToken cancellationToken);
}

/// <param name="Junk">Lixo conhecido: já vem marcado.</param>
/// <param name="Other">O resto: vem desmarcado, o técnico decide.</param>
/// <param name="ProtectedCount">Sistema, drivers, impressão e programas da WP: ficam fora da lista.</param>
public sealed record AppList(IReadOnlyList<InstalledApp> Junk, IReadOnlyList<InstalledApp> Other, int ProtectedCount);

public enum RemovalOutcome
{
    Removed,

    /// <summary>O desinstalador terminou mas o programa continua lá (ou a janela dele ainda está aberta).</summary>
    StillInstalled,

    Failed,
}

public sealed record AppRemoval(InstalledApp App, RemovalOutcome Outcome, string Message);

/// <summary>
/// Remover apps: lista o que está instalado em grupos e remove o que o técnico marcou, um de cada vez, conferindo
/// depois se saiu mesmo. O que é do sistema, de driver, de impressão ou da WP nunca é removido, mesmo se pedido.
/// </summary>
public sealed class AppCleanup(IAppInventory inventory, IAppLog log)
{
    public async Task<AppList> ReadAsync(CancellationToken cancellationToken)
    {
        var apps = await inventory.ReadAsync(cancellationToken);
        var groups = apps.GroupBy(AppCatalog.Classify).ToDictionary(g => g.Key, g => g.ToList());

        List<InstalledApp> Of(AppGroup group) =>
            groups.TryGetValue(group, out var list)
                ? list.OrderBy(a => a.Name, StringComparer.CurrentCultureIgnoreCase).ToList()
                : [];

        var result = new AppList(Of(AppGroup.Junk), Of(AppGroup.Other), Of(AppGroup.Protected).Count);
        log.Write(LogLevel.Info, $"Remover apps: {result.Junk.Count} lixo conhecido, {result.Other.Count} outros, " +
                                 $"{result.ProtectedCount} protegidos.");
        return result;
    }

    public async Task<AppRemoval> RemoveAsync(InstalledApp app, CancellationToken cancellationToken)
    {
        if (AppCatalog.Classify(app) == AppGroup.Protected)
            return Done(app, RemovalOutcome.Failed, "Não pode ser removido: é do sistema, de driver, de impressão ou da WP.");

        try
        {
            await inventory.RemoveAsync(app, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex)
        {
            return Done(app, RemovalOutcome.Failed, $"Não foi possível remover: {ex.Message}");
        }

        if (!await inventory.IsInstalledAsync(app, cancellationToken))
            return Done(app, RemovalOutcome.Removed, "Removido.");

        return Done(app, RemovalOutcome.StillInstalled, app.IsSilent
            ? "Continua instalado: o desinstalador não terminou."
            : "Ainda instalado: se abriu uma janela, termine nela e clique em \"Procurar de novo\".");
    }

    private AppRemoval Done(InstalledApp app, RemovalOutcome outcome, string message)
    {
        log.Write(outcome == RemovalOutcome.Removed ? LogLevel.Info : LogLevel.Warning,
            $"Remover apps: {app.KindText} \"{app.Name}\" ({app.Id}): {message}");
        return new AppRemoval(app, outcome, message);
    }
}
