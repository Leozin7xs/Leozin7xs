using System.ComponentModel;
using System.Diagnostics;
using System.Reflection;

namespace WPSupportTools.Core.Updates;

/// <summary>
/// Combina a troca do programa entre o serviço e as janelas abertas. O .exe é um arquivo único: o .NET lê dele, aos poucos,
/// as bibliotecas que ainda não usou. Trocar o arquivo com uma janela aberta faria a próxima leitura falhar. Por isso:
/// <list type="number">
///   <item>o serviço baixa, confere e deixa a versão nova ao lado (<see cref="StagedFile"/>);</item>
///   <item>a janela vê o arquivo e mostra o aviso de atualização;</item>
///   <item>o serviço só troca quando nenhuma cópia instalada está em uso, ou quando a janela avisa que já pode.</item>
/// </list>
/// </summary>
public static class UpdateHandover
{
    /// <summary>
    /// Identifica o arquivo do programa. Não serve ler a versão: para o .exe que está aberto, o Windows responde com a
    /// versão que está na memória, mesmo depois de o arquivo ser trocado.
    /// </summary>
    public readonly record struct FileStamp(DateTime Written, long Size);

    /// <summary>Null no instante da troca, em que o arquivo não existe.</summary>
    public static FileStamp? StampOf(string file)
    {
        var info = new FileInfo(file);
        return info.Exists ? new FileStamp(info.LastWriteTimeUtc, info.Length) : null;
    }

    /// <summary>Versão nova já conferida, esperando a troca. A pasta só aceita gravação de administrador.</summary>
    public static string StagedFile(string installed) => installed + ".new";

    /// <summary>Há versão nova esperando a troca, ou o programa já foi trocado depois que esta janela abriu?</summary>
    /// <param name="opened">O arquivo do programa quando esta janela abriu.</param>
    public static bool IsReady(string installed, string current, FileStamp? opened) =>
        (VersionOf(StagedFile(installed)) is { } staged && UpdateVerifier.IsNewer(staged, current)) ||
        WasReplaced(installed, opened);

    private static bool WasReplaced(string installed, FileStamp? opened) =>
        opened is not null && StampOf(installed) is { } now && now != opened;

    /// <summary>O que atualizações anteriores deixaram na pasta; nunca o próprio programa.</summary>
    public static IReadOnlyList<string> Leftovers(string installed)
    {
        var folder = Path.GetDirectoryName(installed)!;
        if (!Directory.Exists(folder))
            return [];
        // No Windows, "programa.exe.*" também encontra "programa.exe"; por isso a conferência do nome.
        var prefix = Path.GetFileName(installed) + ".";
        return Directory.GetFiles(folder)
            .Where(f => Path.GetFileName(f).StartsWith(prefix, StringComparison.OrdinalIgnoreCase)).ToList();
    }

    private static string? VersionOf(string file)
    {
        try
        {
            return File.Exists(file) ? FileVersionInfo.GetVersionInfo(file).FileVersion : null;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return null;   // no instante da troca
        }
    }

    // ---------------- Lado da janela ----------------

    /// <summary>Avisa que a troca pode ser feita com este processo aberto e espera por ela.</summary>
    /// <returns>false se não trocou a tempo (ex.: serviço parado): a janela pode seguir na versão atual.</returns>
    public static async Task<bool> LetReplaceAsync(string installed, FileStamp? opened, TimeSpan timeout)
    {
        // Depois da troca, este processo só precisa abrir a versão nova: o que isso usa é lido agora.
        Preload(typeof(Process).Assembly);
        using var allowed = new EventWaitHandle(false, EventResetMode.ManualReset, AllowedName(Environment.ProcessId));
        var clock = Stopwatch.StartNew();
        while (!WasReplaced(installed, opened))
        {
            if (clock.Elapsed > timeout)
                return false;
            await Task.Delay(200);
        }
        return true;
    }

    private static void Preload(Assembly root)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<Assembly>([root]);
        while (pending.TryDequeue(out var assembly))
        {
            foreach (var name in assembly.GetReferencedAssemblies().Where(n => seen.Add(n.FullName)))
            {
                try
                {
                    pending.Enqueue(Assembly.Load(name));
                }
                catch (Exception ex) when (ex is IOException or BadImageFormatException)
                {
                    // Referência que não vai no programa: não é usada.
                }
            }
        }
    }

    // ---------------- Lado do serviço ----------------

    /// <summary>Há outra cópia do programa instalado aberta, em qualquer usuário, que ainda não liberou a troca?</summary>
    public static bool IsInUse(string installed)
    {
        var inUse = false;
        foreach (var process in Process.GetProcessesByName(Path.GetFileNameWithoutExtension(installed)))
        {
            using (process)
            {
                if (!inUse && process.Id != Environment.ProcessId && Runs(process, installed) && !HasAllowed(process.Id))
                    inUse = true;
            }
        }
        return inUse;
    }

    private static bool Runs(Process process, string installed)
    {
        try
        {
            return string.Equals(process.MainModule?.FileName, installed, StringComparison.OrdinalIgnoreCase);
        }
        catch (InvalidOperationException)
        {
            return false;   // acabou de fechar
        }
        catch (Win32Exception)
        {
            return true;   // sem permissão para saber: não arrisca (o serviço, como sistema, vê todos)
        }
    }

    private static bool HasAllowed(int processId)
    {
        try
        {
            if (!EventWaitHandle.TryOpenExisting(AllowedName(processId), out var allowed))
                return false;
            allowed.Dispose();
            return true;
        }
        catch (UnauthorizedAccessException)
        {
            return true;   // existe
        }
    }

    private static string AllowedName(int processId) => $@"Global\WPSupportTools.PodeTrocar.{processId}";

    /// <summary>Para onde mover o programa atual. Se a cópia anterior ainda estiver aberta, usa outro nome.</summary>
    public static string AsidePath(string installed)
    {
        var old = installed + ".old";
        try
        {
            File.Delete(old);
            return old;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            return $"{old}-{DateTime.Now:yyyyMMddHHmmss}";
        }
    }
}
