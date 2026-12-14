namespace WPSupportTools.Core.Modules.Technician;

public enum AppKind
{
    /// <summary>App da Microsoft Store (Xbox, Clima, Candy Crush...).</summary>
    Store,

    /// <summary>Programa comum, que aparece em "Adicionar ou remover programas".</summary>
    Program,
}

public enum AppGroup
{
    /// <summary>Lixo conhecido: já vem marcado para remover.</summary>
    Junk,

    /// <summary>Não sabemos: aparece desmarcado, o técnico decide.</summary>
    Other,

    /// <summary>Sistema, driver, impressão, UniLab e os programas da WP: nunca aparece para remover.</summary>
    Protected,
}

/// <summary>Um jeito de desinstalar um programa, lido de uma chave do registro.</summary>
/// <param name="RegistryKey">Chave em HKLM (para conferir depois se saiu).</param>
/// <param name="MsiCode">Código do instalador MSI ({GUID}), quando é MSI: remove sem janela.</param>
/// <param name="QuietCommand">Comando silencioso que o próprio programa informa.</param>
/// <param name="Command">Comando normal: abre a janela do desinstalador para o técnico terminar.</param>
public sealed record Uninstaller(string RegistryKey, string? MsiCode, string? QuietCommand, string? Command)
{
    public bool CanRun => MsiCode is not null || QuietCommand is not null || Command is not null;

    /// <summary>Remove sem abrir janela.</summary>
    public bool IsSilent => MsiCode is not null || QuietCommand is not null;
}

/// <summary>Um app ou programa instalado no PC.</summary>
/// <param name="Id">Store: nome do pacote (Microsoft.XboxApp). Programa: o nome que aparece no Windows.</param>
public sealed record InstalledApp(AppKind Kind, string Id, string Name, string? Publisher)
{
    /// <summary>Só para programas: pode haver mais de uma chave com o mesmo nome (32 e 64 bits, por exemplo).</summary>
    public IReadOnlyList<Uninstaller> Uninstallers { get; init; } = [];

    public string KindText => Kind == AppKind.Store ? "App da Store" : "Programa";

    /// <summary>Remove sem precisar do técnico na janela do desinstalador.</summary>
    public bool IsSilent => Kind == AppKind.Store || Uninstallers.All(u => u.IsSilent);
}
