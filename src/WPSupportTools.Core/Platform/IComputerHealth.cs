namespace WPSupportTools.Core.Platform;

public sealed record MemoryInfo(long TotalBytes, long AvailableBytes);

public sealed record DiskSpace(long TotalBytes, long FreeBytes);

/// <param name="IsHardDrive">HD mecânico (true) ou SSD (false); null se não deu para saber.</param>
/// <param name="IsFailing">O próprio disco avisa que está com defeito; null se não deu para saber.</param>
public sealed record DiskHardware(bool? IsHardDrive, bool? IsFailing);

/// <param name="Name">Nome do processo (ex.: "chrome"); as várias janelas do mesmo programa vêm somadas.</param>
/// <param name="CpuPercent">Uso do processador inteiro (0 a 100).</param>
public sealed record ProgramLoad(string Name, double CpuPercent, long MemoryBytes);

/// <param name="Programs">Só os programas que o usuário tem permissão de ver.</param>
public sealed record LoadSample(double TotalCpuPercent, IReadOnlyList<ProgramLoad> Programs);

/// <summary>Estado do computador. Só lê: nada é alterado.</summary>
public interface IComputerHealth
{
    /// <summary>Tempo desde que o Windows foi reiniciado (desligar e ligar nem sempre conta, por causa da inicialização rápida).</summary>
    TimeSpan Uptime();

    /// <summary>O Windows está esperando reiniciar para terminar uma atualização.</summary>
    bool RestartPending();

    MemoryInfo Memory();
    DiskSpace SystemDisk();

    /// <summary>Pode demorar ou falhar em PCs com o WMI ruim: nesse caso devolve tudo null.</summary>
    Task<DiskHardware> SystemDiskHardwareAsync(CancellationToken cancellationToken);

    Task<LoadSample> SampleLoadAsync(TimeSpan duration, CancellationToken cancellationToken);
}

/// <param name="Recursive">Se falso, só os arquivos soltos na pasta; subpastas não são abertas.</param>
/// <param name="MinAge">Só apaga o que não é criado nem alterado há pelo menos este tempo.</param>
public sealed record CleanupTarget(string Path, bool Recursive, TimeSpan MinAge);

/// <summary>Lista fechada das pastas que a limpeza pode tocar.</summary>
public interface ICleanupFolders
{
    /// <summary>Temporários do usuário do Windows (não precisa de administrador).</summary>
    IReadOnlyList<CleanupTarget> User();

    /// <summary>Temporários e sobras de atualização do Windows (precisa de administrador).</summary>
    IReadOnlyList<CleanupTarget> Windows(bool restartPending);
}
