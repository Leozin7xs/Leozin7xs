using System.Collections.Concurrent;
using System.Globalization;
using System.IO.Enumeration;
using System.Security;

namespace WPSupportTools.Core.Modules.Technician;

/// <summary>Uma pasta ou arquivo do mapa do disco.</summary>
public sealed class DiskEntry
{
    private readonly string? _rootPath;

    internal DiskEntry(string name, DiskEntry? parent, bool isFolder, long size = 0, int files = 0, string? rootPath = null, bool isGroup = false)
    {
        Name = name;
        Parent = parent;
        IsFolder = isFolder;
        IsGroup = isGroup;
        Size = size;
        Files = files;
        _rootPath = rootPath;
    }

    public string Name { get; }
    public DiskEntry? Parent { get; }
    public bool IsFolder { get; }

    /// <summary>Soma dos arquivos pequenos de uma pasta (não é um arquivo de verdade).</summary>
    public bool IsGroup { get; }

    public long Size { get; internal set; }
    public int Files { get; internal set; }

    /// <summary>Da maior para a menor. Vazio nas pastas pequenas, que não são detalhadas.</summary>
    public IReadOnlyList<DiskEntry> Children { get; internal set; } = [];

    public bool CanEnter => IsFolder && Children.Count > 0;

    /// <summary>Caminho completo, montado na hora para o mapa não guardar centenas de milhares de textos.</summary>
    public string FullPath => _rootPath ?? (IsGroup ? Parent!.FullPath : Path.Combine(Parent!.FullPath, Name));

    /// <summary>Quanto ocupa da pasta em que está (0 a 100).</summary>
    public double PercentOfParent => Parent is { Size: > 0 } p ? 100.0 * Size / p.Size : 100;

    public string SizeText => ByteSize.Text(Size);
}

public static class ByteSize
{
    private static readonly CultureInfo Brazil = CultureInfo.GetCultureInfo("pt-BR");
    private const double KB = 1024, MB = KB * 1024, GB = MB * 1024;

    public static string Text(long bytes) => bytes switch
    {
        >= (long)(100 * GB) => (bytes / GB).ToString("0", Brazil) + " GB",
        >= (long)GB => (bytes / GB).ToString("0.0", Brazil) + " GB",
        >= (long)MB => (bytes / MB).ToString("0", Brazil) + " MB",
        _ => Math.Ceiling(bytes / KB).ToString("0", Brazil) + " KB",
    };
}

/// <param name="LargestFiles">Os maiores arquivos do disco inteiro, do maior para o menor.</param>
/// <param name="Unreadable">Pastas que o Windows não deixou ler.</param>
public sealed record DiskScanResult(DiskEntry Root, IReadOnlyList<DiskEntry> LargestFiles, int Unreadable);

/// <summary>
/// Soma o tamanho das pastas de um disco. Só lê nomes e tamanhos: não abre, não muda e não apaga nada.
/// <list type="bullet">
///   <item>Não segue atalhos de pasta (contariam o mesmo arquivo duas vezes), mas entra nas pastas do OneDrive.</item>
///   <item>Arquivos que estão só na nuvem (OneDrive) contam zero, porque não ocupam o disco.</item>
/// </list>
/// </summary>
public sealed class DiskScanner
{
    /// <summary>Arquivos menores que isso aparecem somados, por pasta.</summary>
    internal long SmallFile { get; init; } = 1024 * 1024;

    internal const int MaxFilesPerFolder = 200;
    private const int MaxLargestFiles = 200;

    /// <summary>Quase todo o tempo é espera do Windows abrir cada pasta; várias ao mesmo tempo encurtam a leitura.</summary>
    private static readonly int Workers = Math.Clamp(Environment.ProcessorCount, 2, 8);

    private const FileAttributes OnlyInCloud =
        FileAttributes.Offline | (FileAttributes)0x00040000 /* RECALL_ON_OPEN */ | (FileAttributes)0x00400000 /* RECALL_ON_DATA_ACCESS */;

    private static readonly EnumerationOptions Options = new()
    {
        AttributesToSkip = 0,           // ocultos e de sistema também ocupam espaço
        IgnoreInaccessible = false,     // para contar as pastas que não deu para ler
        RecurseSubdirectories = false,
        BufferSize = 64 * 1024,
    };

    private long _bytes;
    private int _files;
    private int _unreadable;

    /// <summary>Andamento, para a tela.</summary>
    public long BytesSoFar => Interlocked.Read(ref _bytes);
    public int FilesSoFar => Volatile.Read(ref _files);

    public Task<DiskScanResult> ScanAsync(string path, CancellationToken cancellationToken) =>
        Task.Run(() => Scan(path, cancellationToken), cancellationToken);

    private DiskScanResult Scan(string path, CancellationToken cancellationToken)
    {
        var full = Path.GetFullPath(path);
        var root = new DiskEntry(full, null, isFolder: true, rootPath: full);
        ReadAll(root, full, cancellationToken);
        AddUp(root);

        var largest = new List<DiskEntry>();
        CollectFiles(root, largest);
        return new DiskScanResult(root,
            largest.OrderByDescending(f => f.Size).Take(MaxLargestFiles).ToList(), _unreadable);
    }

    private readonly record struct Item(string Name, long Size, bool IsFolder);

    /// <summary>Lê as pastas com vários leitores tirando da mesma fila.</summary>
    private void ReadAll(DiskEntry root, string path, CancellationToken cancellationToken)
    {
        using var queue = new BlockingCollection<(DiskEntry Folder, string Path)>(new ConcurrentStack<(DiskEntry, string)>());
        var pending = 1;   // pastas na fila ou sendo lidas; em zero, acabou
        queue.Add((root, path), cancellationToken);

        Parallel.For(0, Workers, new ParallelOptions { MaxDegreeOfParallelism = Workers }, _ =>
        {
            try
            {
                foreach (var (folder, folderPath) in queue.GetConsumingEnumerable(cancellationToken))
                {
                    foreach (var child in Read(folder, folderPath, cancellationToken))
                    {
                        Interlocked.Increment(ref pending);
                        queue.Add((child, Path.Join(folderPath, child.Name)), cancellationToken);
                    }
                    if (Interlocked.Decrement(ref pending) == 0)
                        queue.CompleteAdding();
                }
            }
            catch
            {
                queue.CompleteAdding();   // um leitor falhou: solta os outros, que esperariam para sempre
                throw;
            }
        });
    }

    /// <summary>Lê uma pasta (só ela, sem as de dentro) e devolve as subpastas.</summary>
    private List<DiskEntry> Read(DiskEntry folder, string path, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var folders = new List<DiskEntry>();
        var files = new List<DiskEntry>();
        long smallBytes = 0, ownBytes = 0;
        int smallCount = 0, ownFiles = 0;

        try
        {
            var items = new FileSystemEnumerable<Item>(path,
                (ref FileSystemEntry e) => new Item(e.FileName.ToString(),
                    (e.Attributes & OnlyInCloud) != 0 ? 0 : e.Length, e.IsDirectory), Options)
            {
                ShouldIncludePredicate = (ref FileSystemEntry e) =>
                    !e.IsDirectory || (e.Attributes & FileAttributes.ReparsePoint) == 0 ||
                    !FolderLinks.PointsElsewhere(e.ToFullPath()),
            };

            foreach (var item in items)
            {
                if (item.IsFolder)
                {
                    folders.Add(new DiskEntry(item.Name, folder, isFolder: true));
                    continue;
                }

                ownFiles++;
                ownBytes += item.Size;
                if (item.Size >= SmallFile)
                {
                    files.Add(new DiskEntry(item.Name, folder, isFolder: false, item.Size, 1));
                }
                else
                {
                    smallBytes += item.Size;
                    smallCount++;
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SecurityException)
        {
            Interlocked.Increment(ref _unreadable);   // vale o que foi lido até aqui
        }

        Interlocked.Add(ref _bytes, ownBytes);
        Interlocked.Add(ref _files, ownFiles);

        // Pasta com milhares de arquivos grandes: os maiores aparecem, o resto entra na soma.
        files.Sort((a, b) => b.Size.CompareTo(a.Size));
        foreach (var extra in files.Skip(MaxFilesPerFolder))
        {
            smallBytes += extra.Size;
            smallCount++;
        }

        var children = new List<DiskEntry>(folders);
        children.AddRange(files.Take(MaxFilesPerFolder));
        if (smallBytes > 0)
            children.Add(new DiskEntry($"Outros arquivos ({smallCount})", folder, isFolder: false, smallBytes, smallCount, isGroup: true));

        folder.Size = ownBytes;
        folder.Files = ownFiles;
        folder.Children = children;
        return folders;
    }

    /// <summary>Depois de tudo lido, soma as pastas de dentro para fora.</summary>
    private void AddUp(DiskEntry folder)
    {
        foreach (var child in folder.Children.Where(c => c.IsFolder))
        {
            AddUp(child);
            folder.Size += child.Size;
            folder.Files += child.Files;
        }

        folder.Children = folder.Size < SmallFile && folder.Parent is not null
            ? []   // pequena demais para detalhar
            : folder.Children.Where(c => c.Size > 0).OrderByDescending(c => c.Size).ToList();
    }

    private static void CollectFiles(DiskEntry folder, List<DiskEntry> files)
    {
        foreach (var child in folder.Children)
        {
            if (child.IsFolder)
                CollectFiles(child, files);
            else if (!child.IsGroup)
                files.Add(child);
        }
    }
}
