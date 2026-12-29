namespace WPSupportTools.Core.Modules.Printing;

/// <summary>Nomes e limites usados pelo módulo de impressão. Alterar aqui muda o comportamento em todo o módulo.</summary>
public static class PrintingConstants
{
    /// <summary>Nome do serviço de impressão do Windows (o mesmo de "net stop spooler").</summary>
    public const string SpoolerServiceName = "Spooler";

    /// <summary>Tempo máximo para o serviço parar ou iniciar.</summary>
    public static readonly TimeSpan ServiceTimeout = TimeSpan.FromSeconds(30);

    /// <summary>
    /// Parâmetro com que o TSPrint antigo abre já "Em execução" (o mesmo do atalho "Servidor de Impressão" que o
    /// técnico cria). Sem ele, abre "Parado" e não imprime nada.
    /// </summary>
    public const string TSPrintStartArguments = "A";

    /// <summary>Nome do processo do TSPrint (TSPrint.exe).</summary>
    public const string TSPrintProcessName = "TSPrint";

    /// <summary>
    /// Caminho completo do TSPrint.exe antigo: C:\&lt;pasta do UniLab&gt;\TSPrint\TSPrint.exe (Rede_Unilab, Unilab,
    /// Unilab Web, Unilab Sonda...; ver <see cref="LegacyTSPrintFolder"/>).
    /// </summary>
    public static string? TSPrintExecutablePath => Path.Combine(LegacyTSPrintFolder.Current, "TSPrint.exe");

    /// <summary>
    /// Arquivo de impressoras do TSPrint (UniLab): diz qual é a etiquetadora quando há mais de uma ligada
    /// e é onde o app troca a impressora da pasta de etiquetas. O arquivo geral (geral_cnf.data, com
    /// usuário e senha) nunca é lido.
    /// </summary>
    public static string TSPrintPrinterConfigPath => Path.Combine(LegacyTSPrintFolder.Current, "conf", "print_doc_cnf.data");

    /// <summary>Nomes da pasta do TSPrint cujas impressões são etiquetas ("FOLDER" em print_doc_cnf.data).</summary>
    public static readonly IReadOnlyList<string> TSPrintLabelFolders = ["etiq", "etiqueta", "etiquetas"];

    /// <summary>Arquivo geral do TSPrint (servidor, usuário RDP, senha em token).</summary>
    public static string TSPrintGeneralConfigPath => Path.Combine(LegacyTSPrintFolder.Current, "conf", "geral_cnf.data");

    /// <summary>Pasta do TSPrint dos documentos comuns (impressora A4) em print_doc_cnf.data.</summary>
    public static readonly IReadOnlyList<string> TSPrintDocumentFolders = ["root"];

    /// <summary>Tempo máximo esperando o TSPrint fechar antes de gravar a configuração.</summary>
    public static readonly TimeSpan TSPrintCloseTimeout = TimeSpan.FromSeconds(10);

    /// <summary>Tempo máximo esperando o TSPrint aparecer depois de aberto.</summary>
    public static readonly TimeSpan TSPrintStartTimeout = TimeSpan.FromSeconds(15);

    /// <summary>Espera após religar o spooler, para ele recarregar a fila antes de conferir.</summary>
    public static TimeSpan SpoolerSettleDelay { get; set; } = TimeSpan.FromSeconds(3);
}

/// <summary>Informações que as etapas de verificação deixam para as seguintes.</summary>
public static class PrintingState
{
    public static IReadOnlyList<string>? GetTargets(WPSupportTools.Core.Procedures.RunState state) =>
        state.GetText(TargetPrinters) is { Length: > 0 } text ? text.Split('\n') : null;

    public static void SetTargets(WPSupportTools.Core.Procedures.RunState state, IEnumerable<string> printers) =>
        state.SetText(TargetPrinters, string.Join('\n', printers));

    /// <summary>A fila está travada (ou o spooler parado): seguir pelo caminho "reiniciar spooler".</summary>
    public const string QueueNeedsReset = "printing.queue-needs-reset";

    /// <summary>
    /// Impressoras cuja fila será limpa (nomes separados por quebra de linha). Definido na verificação
    /// da fila e enviado ao processo de administrador, para ele mexer somente nessas filas.
    /// </summary>
    public const string TargetPrinters = "printing.target-printers";

    /// <summary>
    /// Números dos documentos cancelados nas impressoras tratadas (separados por quebra de linha). Usado na limpeza
    /// da pasta da fila quando o arquivo .SHD não deixa ver de qual impressora é (ex.: documento vindo do TSPrint).
    /// Só vale dentro do mesmo processo: é gravado ao cancelar e lido logo depois, com o serviço parado.
    /// </summary>
    public const string TargetJobIds = "printing.target-job-ids";

    public static IReadOnlySet<uint> GetJobIds(WPSupportTools.Core.Procedures.RunState state) =>
        (state.GetText(TargetJobIds) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)
            .Select(t => uint.TryParse(t, out var id) ? id : (uint?)null)
            .OfType<uint>()
            .ToHashSet();

    public static void AddJobIds(WPSupportTools.Core.Procedures.RunState state, IEnumerable<uint> ids) =>
        state.SetText(TargetJobIds, string.Join('\n', GetJobIds(state).Union(ids).Order()));

    /// <summary>Há impressora A4 que responde, mas o Windows a marca como offline.</summary>
    public const string FalseOffline = "printing.false-offline";

    /// <summary>Há impressora com a fila em pausa ("Pausar impressão").</summary>
    public const string Paused = "printing.paused";

    /// <summary>O próprio Windows está segurando a impressão: offline por engano ou fila em pausa.</summary>
    public static string? OnlyIfHeldByWindows(WPSupportTools.Core.Procedures.RunState state) =>
        state.IsSet(FalseOffline) || state.IsSet(Paused) ? null : "Não necessário: nenhuma impressora em pausa nem offline por engano.";

    /// <summary>Impressoras A4 sem comunicação agora (nomes separados por quebra de linha).</summary>
    private const string WithoutCommunication = "printing.without-communication";

    public static void SetWithoutCommunication(WPSupportTools.Core.Procedures.RunState state, IEnumerable<string> printers) =>
        state.SetText(WithoutCommunication, string.Join('\n', printers));

    /// <summary>A lista do Windows, com as que não responderam ao teste marcadas como offline.</summary>
    public static IReadOnlyList<Platform.InstalledPrinter> ApplyCommunication(
        WPSupportTools.Core.Procedures.RunState state, IReadOnlyList<Platform.InstalledPrinter> printers)
    {
        var down = (state.GetText(WithoutCommunication) ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries);
        return down.Length == 0 ? printers : printers.Select(p => down.Contains(p.Name) ? p with { IsOffline = true } : p).ToList();
    }

    /// <summary>O TSPrint está aberto na sessão do usuário.</summary>
    public const string TSPrintRunning = "printing.tsprint-running";
}
