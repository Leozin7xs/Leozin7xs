using System.Diagnostics;
using WPSupportTools.Core.Platform;

namespace WPSupportTools.Core.Modules.Computer;

/// <param name="Interrupted">Parou por falta de tempo; o resto fica para a próxima vez.</param>
public sealed record CleanupResult(long FreedBytes, int Deleted, int Kept, bool Interrupted);

/// <summary>
/// Apaga arquivos temporários antigos das pastas da lista fechada (<see cref="ICleanupFolders"/>).
/// <list type="bullet">
///   <item>Só o que não foi criado nem alterado dentro do prazo da pasta.</item>
///   <item>Nunca segue atalhos de pasta (links); arquivos em uso ou sem permissão ficam como estão.</item>
///   <item>A pasta da lista em si nunca é apagada.</item>
/// </list>
/// </summary>
public static class TempCleaner
{
    /// <summary>Pastas e arquivos, direto na raiz dos temporários, que programas em uso precisam manter.</summary>
    private static readonly string[] Protected = ["unilab", "uniware", "tsprint", "wpsupporttools"];

    /// <summary>Onde os programas .NET (este inclusive) descompactam partes de si mesmos.</summary>
    private const string DotNetBundles = ".net";

    public static CleanupResult Clean(
        IEnumerable<CleanupTarget> targets, DateTime now, TimeSpan budget, CancellationToken cancellationToken)
    {
        var run = new Run(Stopwatch.StartNew(), budget, cancellationToken);
        foreach (var target in targets)
        {
            var folder = new DirectoryInfo(target.Path);
            if (folder.Exists && !folder.Attributes.HasFlag(FileAttributes.ReparsePoint))
                CleanFolder(folder, target.Recursive, now - target.MinAge, isRoot: true, run);
        }
        return new CleanupResult(run.Freed, run.Deleted, run.Kept, run.OutOfTime);
    }

    private sealed class Run(Stopwatch clock, TimeSpan budget, CancellationToken cancellationToken)
    {
        public long Freed;
        public int Deleted;
        public int Kept;
        public bool OutOfTime;

        public bool ShouldStop => OutOfTime |= clock.Elapsed >= budget || cancellationToken.IsCancellationRequested;
    }

    private static void CleanFolder(DirectoryInfo folder, bool recursive, DateTime olderThan, bool isRoot, Run run)
    {
        FileSystemInfo[] entries;
        try
        {
            entries = folder.GetFileSystemInfos();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return;
        }

        foreach (var entry in entries)
        {
            if (run.ShouldStop)
                return;

            if (entry.Attributes.HasFlag(FileAttributes.ReparsePoint) || isRoot && IsProtected(entry.Name))
            {
                run.Kept++;
                continue;
            }

            if (entry is FileInfo file)
            {
                Delete(file, olderThan, run);
            }
            else if (entry is DirectoryInfo directory && recursive)
            {
                // Antes de limpar por dentro: apagar um arquivo muda a data da pasta.
                var old = IsOld(directory, olderThan);
                CleanFolder(directory, recursive, olderThan, isRoot: false, run);
                if (old)
                    DeleteIfEmpty(directory);
            }
        }
    }

    private static bool IsProtected(string name) =>
        name.Equals(DotNetBundles, StringComparison.OrdinalIgnoreCase) ||
        Protected.Any(p => name.Contains(p, StringComparison.OrdinalIgnoreCase));

    private static bool IsOld(FileSystemInfo entry, DateTime olderThan) =>
        entry.LastWriteTime < olderThan && entry.CreationTime < olderThan;

    private static void Delete(FileInfo file, DateTime olderThan, Run run)
    {
        try
        {
            if (!IsOld(file, olderThan))
            {
                run.Kept++;
                return;
            }

            var length = file.Length;
            file.Delete();
            run.Deleted++;
            run.Freed += length;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            run.Kept++;   // em uso ou sem permissão
        }
    }

    private static void DeleteIfEmpty(DirectoryInfo directory)
    {
        try
        {
            directory.Delete(recursive: false);   // o Windows recusa se não estiver vazia
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
        }
    }
}
