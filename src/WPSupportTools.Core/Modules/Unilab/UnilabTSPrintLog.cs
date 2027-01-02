using System.Globalization;
using System.Text.RegularExpressions;

namespace WPSupportTools.Core.Modules.Unilab;

/// <summary>Como está o TSPrint de dentro do UniLab novo.</summary>
public enum UnilabTSPrintState
{
    /// <summary>O registro não diz (acabou de abrir, versão antiga do UniLab...): não dá para acusar nada.</summary>
    Unknown,
    Working,

    /// <summary>Ligado, tentando falar com o servidor de impressão.</summary>
    NoConnection,

    /// <summary>
    /// Desligado com o UniLab aberto: o servidor recusou (senha, usuário, endereço) e o UniLab desligou a impressão para
    /// "evitar ficar em erro", ou alguém clicou em parar. Por fora, parece tudo certo.
    /// </summary>
    Stopped,

    /// <summary>Ligado e conectado, mas os últimos documentos não saíram.</summary>
    DocumentsFailing,
}

/// <summary>
/// Lê no registro do UniLab (main.log, linhas "[tsprint]") o que a tela dele mostra e o Windows não sabe: se a impressão está
/// ligada e conectada. Só os avisos de estado: os nomes dos documentos (têm dados de pacientes) nunca são guardados.
/// </summary>
public static partial class UnilabTSPrintLog
{
    public const string Path = @"C:\rede_unilab\dados\Unilab\data\logs\main.log";

    /// <summary>Ligado, o UniLab escreve ao menos uma linha a cada 10 minutos.</summary>
    private static readonly TimeSpan SilentAfter = TimeSpan.FromMinutes(25);
    private static readonly TimeSpan RecentFailure = TimeSpan.FromMinutes(10);

    /// <summary>Uma ou duas falhas seguidas são oscilação; o próprio UniLab só avisa a partir da terceira.</summary>
    private const int FailuresInARow = 3;

    [GeneratedRegex(@"^\[(\d{4}-\d\d-\d\d \d\d:\d\d:\d\d)\.\d+\] \[\w+\]\s+\[(tsprint|app)\] (.*)$")]
    private static partial Regex Line();

    [GeneratedRegex(@"^SEM CONEXAO .*\((\d+)a falha seguida\)")]
    private static partial Regex Lost();

    public static UnilabTSPrintState Read(string? log, DateTime now)
    {
        var state = UnilabTSPrintState.Unknown;
        DateTime? last = null, failed = null;
        foreach (var line in (log ?? "").Split('\n'))
        {
            var match = Line().Match(line.TrimEnd('\r'));
            if (!match.Success || !DateTime.TryParseExact(match.Groups[1].Value, "yyyy-MM-dd HH:mm:ss", CultureInfo.InvariantCulture, DateTimeStyles.None, out var at))
                continue;
            var text = match.Groups[3].Value;
            if (match.Groups[2].Value == "app")
            {
                if (text.StartsWith("data directory", StringComparison.Ordinal))   // o UniLab abriu de novo
                    (state, last, failed) = (UnilabTSPrintState.Unknown, null, null);
                continue;
            }

            last = at;
            if (text.StartsWith("CONECTADO", StringComparison.Ordinal) || text.StartsWith("RECONECTADO", StringComparison.Ordinal) ||
                text.StartsWith("ativo", StringComparison.Ordinal) || text.Contains("impressao(oes) recebida(s)", StringComparison.Ordinal))
                state = UnilabTSPrintState.Working;
            else if (text.StartsWith("poll failed", StringComparison.Ordinal))
                state = UnilabTSPrintState.Stopped;   // se for só falta de conexão, a linha seguinte diz
            else if (Lost().Match(text) is { Success: true } lost)
                state = int.Parse(lost.Groups[1].Value, CultureInfo.InvariantCulture) >= FailuresInARow ? UnilabTSPrintState.NoConnection : UnilabTSPrintState.Unknown;
            else if (text.StartsWith("job failed", StringComparison.Ordinal))
                failed = at;
            else if (text.StartsWith("job completed", StringComparison.Ordinal))
                failed = null;
        }

        if (state == UnilabTSPrintState.Working && now - last > SilentAfter)
            return UnilabTSPrintState.Stopped;
        return state == UnilabTSPrintState.Working && now - failed <= RecentFailure ? UnilabTSPrintState.DocumentsFailing : state;
    }
}
