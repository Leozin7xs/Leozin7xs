using System.Diagnostics;

namespace WPSupportTools.Core.Modules.Printing;

/// <summary>
/// Pasta do TSPrint antigo. Fica em <c>C:\&lt;pasta do UniLab&gt;\TSPrint</c>, e a pasta do UniLab muda de unidade
/// para unidade: Rede_Unilab, Unilab, Unilab Web, Unilab Sonda... O app procura nas pastas do disco C: com "unilab"
/// no nome uma subpasta TSPrint com o TSPrint.exe ou a configuração dele.
/// </summary>
public static class LegacyTSPrintFolder
{
    public const string DefaultFolder = @"C:\Rede_Unilab\TSPrint";

    /// <summary>Uma pasta TSPrint encontrada.</summary>
    /// <param name="Running">O TSPrint.exe dessa pasta está aberto agora.</param>
    /// <param name="ConfigWrittenAt">Última gravação da configuração (conf\*.data), ou null.</param>
    public sealed record Candidate(string Folder, bool Running, DateTime? ConfigWrittenAt);

    private static readonly object Gate = new();
    private static (string Folder, DateTime At)? _cache;

    /// <summary>Pasta do TSPrint antigo deste PC (a padrão se nenhuma for encontrada). Reprocura a cada 30 s.</summary>
    public static string Current
    {
        get
        {
            lock (Gate)
            {
                if (_cache is { } c && DateTime.UtcNow - c.At < TimeSpan.FromSeconds(30))
                    return c.Folder;
                var folder = Choose(Find()) ?? DefaultFolder;
                _cache = (folder, DateTime.UtcNow);
                return folder;
            }
        }
    }

    /// <summary>
    /// Escolhe entre as encontradas: a que está aberta agora; senão a de configuração gravada mais recentemente;
    /// senão a Rede_Unilab; senão a primeira em ordem alfabética.
    /// </summary>
    public static string? Choose(IReadOnlyList<Candidate> candidates)
    {
        if (candidates.Count == 0)
            return null;

        return candidates
            .OrderByDescending(c => c.Running)
            .ThenByDescending(c => c.ConfigWrittenAt ?? DateTime.MinValue)
            .ThenByDescending(c => c.Folder.Equals(DefaultFolder, StringComparison.OrdinalIgnoreCase))
            .ThenBy(c => c.Folder, StringComparer.OrdinalIgnoreCase)
            .First().Folder;
    }

    private static IReadOnlyList<Candidate> Find()
    {
        List<string> folders;
        try
        {
            folders = Directory.EnumerateDirectories(@"C:\")
                .Where(d => Path.GetFileName(d).Contains("unilab", StringComparison.OrdinalIgnoreCase))
                .Select(d => Path.Combine(d, "TSPrint"))
                .Where(d => File.Exists(Path.Combine(d, "TSPrint.exe")) || Directory.Exists(Path.Combine(d, "conf")))
                .ToList();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return [];
        }

        var running = RunningFolders();
        return folders.Select(f => new Candidate(f, running.Contains(f), ConfigWrittenAt(f))).ToList();
    }

    private static DateTime? ConfigWrittenAt(string folder)
    {
        try
        {
            var conf = Path.Combine(folder, "conf");
            return Directory.Exists(conf)
                ? Directory.EnumerateFiles(conf, "*.data").Select(File.GetLastWriteTimeUtc).DefaultIfEmpty().Max() is { } t &&
                  t != default ? t : null
                : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;
        }
    }

    /// <summary>Pastas dos TSPrint.exe abertos agora (sem permissão para ler o caminho: ignora).</summary>
    private static HashSet<string> RunningFolders()
    {
        var folders = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var process in Process.GetProcessesByName(PrintingConstants.TSPrintProcessName))
        {
            using (process)
            {
                try
                {
                    if (process.MainModule?.FileName is { } file && Path.GetDirectoryName(file) is { } dir)
                        folders.Add(dir);
                }
                catch (Exception ex) when (ex is System.ComponentModel.Win32Exception or InvalidOperationException)
                {
                }
            }
        }
        return folders;
    }
}
