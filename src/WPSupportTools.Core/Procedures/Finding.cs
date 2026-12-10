namespace WPSupportTools.Core.Procedures;

public enum FindingLevel
{
    /// <summary>Informação boa de saber (ex.: "a internet está boa: 48 Mbps").</summary>
    Info,

    /// <summary>Explica a lentidão, mas o computador continua utilizável (ex.: "reinicie o computador").</summary>
    Attention,

    /// <summary>Precisa ser resolvido (ex.: "o cabo de rede está solto").</summary>
    Problem,
}

/// <summary>O que uma etapa de diagnóstico descobriu, em palavras para a funcionária.</summary>
/// <param name="Area">Onde está o problema: <see cref="ComputerArea"/> ou <see cref="NetworkArea"/>.</param>
/// <param name="Title">O que houve. Ex.: "A internet está lenta".</param>
/// <param name="Advice">O que fazer. Ex.: "Chame o suporte."</param>
/// <param name="RestartHelps">Se verdadeiro, a tela oferece o botão de reiniciar.</param>
public sealed record Finding(FindingLevel Level, string Area, string Title, string Advice, bool RestartHelps = false)
{
    public const string ComputerArea = "computer";
    public const string NetworkArea = "network";
}
