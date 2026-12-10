using System.ComponentModel;
using System.Globalization;
using WPSupportTools.Core.Platform;
using WPSupportTools.Core.Procedures;
using WPSupportTools.Core.Service;

namespace WPSupportTools.Core.Modules.Computer;

internal static class ComputerConstants
{
    public const long GB = 1024L * 1024 * 1024;

    /// <summary>Muitos dias sem reiniciar: programas e o Windows vão acumulando memória.</summary>
    public const int LongUptimeDays = 7;

    /// <summary>Abaixo disso (PCs de 4 GB), só com mais memória.</summary>
    public const double LittleMemoryGB = 5;
    public const double MemoryFullPercent = 90;

    public const double HeavyCpuPercent = 30;
    public const double HeavyMemoryPercent = 35;
    public const double BusyCpuPercent = 85;
    public static TimeSpan LoadSampleTime { get; internal set; } = TimeSpan.FromSeconds(4);

    public const long DiskFullBytes = 3 * GB;
    public const long LowDiskBytes = 10 * GB;

    public static TimeSpan CleanupBudget { get; } = TimeSpan.FromSeconds(60);

    private static readonly CultureInfo Brazil = CultureInfo.GetCultureInfo("pt-BR");

    public static string Size(long bytes) => bytes switch
    {
        >= 10 * GB => (bytes / (double)GB).ToString("0", Brazil) + " GB",
        >= GB => (bytes / (double)GB).ToString("0.0", Brazil) + " GB",
        _ => (bytes / 1024.0 / 1024).ToString("0", Brazil) + " MB",
    };

    public static void Found(ProcedureContext context, FindingLevel level, string title, string advice, bool restartHelps = false) =>
        context.State.Findings.Add(new Finding(level, Finding.ComputerArea, title, advice, restartHelps));
}

/// <summary>Muitos dias sem reiniciar ou atualização do Windows esperando.</summary>
public sealed class CheckUptimeProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "computer.uptime";
    public string DisplayName => "Vendo há quanto tempo está ligado";
    public bool RequiresElevation => false;

    public Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var days = (int)platform.Health!.Uptime().TotalDays;
        var pending = platform.Health.RestartPending();
        context.Log($"Ligado há {days} dia(s); atualização esperando reiniciar: {(pending ? "sim" : "não")}.");

        if (days < ComputerConstants.LongUptimeDays && !pending)
            return Task.FromResult(ProcedureResult.Ok(days == 0 ? "Reiniciado há menos de um dia." : $"Reiniciado há {days} dia(s)."));

        var reason = pending
            ? "O Windows está esperando reiniciar para terminar uma atualização."
            : $"O computador está há {days} dias sem reiniciar.";
        // "Desligar" não resolve: com a inicialização rápida o Windows volta do mesmo jeito que estava.
        ComputerConstants.Found(context, FindingLevel.Attention, "Reinicie o computador",
            reason + " Salve o que estiver aberto e use Reiniciar (desligar e ligar não é a mesma coisa).", restartHelps: true);
        return Task.FromResult(ProcedureResult.Ok(reason));
    }
}

/// <summary>Memória pequena ou cheia.</summary>
public sealed class CheckMemoryProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "computer.memory";
    public string DisplayName => "Verificando a memória";
    public bool RequiresElevation => false;
    public bool RunsEvenAfterFailure => true;

    public Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        MemoryInfo memory;
        try
        {
            memory = platform.Health!.Memory();
        }
        catch (Win32Exception ex)
        {
            context.Log($"Não foi possível ler a memória: {ex.Message}", Logging.LogLevel.Warning);
            return Task.FromResult(ProcedureResult.Ok("Não foi possível verificar."));
        }

        var total = memory.TotalBytes / (double)ComputerConstants.GB;
        var used = memory.TotalBytes == 0 ? 0 : 100.0 * (memory.TotalBytes - memory.AvailableBytes) / memory.TotalBytes;
        var summary = $"{Math.Round(total):0} GB, {used:0}% em uso.";
        context.Log($"Memória: {total:0.0} GB, {used:0}% em uso.");

        if (total < ComputerConstants.LittleMemoryGB)
        {
            ComputerConstants.Found(context, FindingLevel.Attention, $"Este computador tem pouca memória ({Math.Round(total):0} GB)",
                "Feche os programas e abas que não estiver usando e avise o suporte: ele precisa de mais memória.");
        }
        else if (used >= ComputerConstants.MemoryFullPercent)
        {
            ComputerConstants.Found(context, FindingLevel.Attention, "A memória está cheia",
                "Feche os programas e abas que não estiver usando. Se não melhorar, reinicie o computador.", restartHelps: true);
        }

        return Task.FromResult(ProcedureResult.Ok(summary));
    }
}

/// <summary>Programas que estão usando o computador demais. Só mostra: nada é fechado.</summary>
public sealed class CheckLoadProcedure(PlatformServices platform) : IProcedure
{
    private static readonly Dictionary<string, string> FriendlyNames = new(StringComparer.OrdinalIgnoreCase)
    {
        ["chrome"] = "Google Chrome", ["msedge"] = "Microsoft Edge", ["firefox"] = "Firefox",
        ["unilab"] = "UniLab", ["mstsc"] = "Área de Trabalho Remota", ["excel"] = "Excel", ["winword"] = "Word",
        ["outlook"] = "Outlook", ["acrord32"] = "Adobe Reader", ["acrobat"] = "Adobe Acrobat", ["explorer"] = "Windows Explorer",
        ["ms-teams"] = "Teams", ["onedrive"] = "OneDrive",
    };

    public string Id => "computer.load";
    public string DisplayName => "Procurando programas pesados";
    public bool RequiresElevation => false;
    public bool RunsEvenAfterFailure => true;

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        LoadSample sample;
        double totalMemory;
        try
        {
            sample = await platform.Health!.SampleLoadAsync(ComputerConstants.LoadSampleTime, cancellationToken);
            totalMemory = Math.Max(1, platform.Health.Memory().TotalBytes);
        }
        catch (Win32Exception ex)
        {
            context.Log($"Não foi possível ler os programas: {ex.Message}", Logging.LogLevel.Warning);
            return ProcedureResult.Ok("Não foi possível verificar.");
        }

        context.Log($"Processador: {sample.TotalCpuPercent:0}%. Mais pesados: " + string.Join("; ", sample.Programs
            .OrderByDescending(p => p.CpuPercent + 100 * p.MemoryBytes / totalMemory).Take(5)
            .Select(p => $"{p.Name} {p.CpuPercent:0}% / {ComputerConstants.Size(p.MemoryBytes)}")) + ".");

        var byCpu = sample.Programs.Where(p => p.CpuPercent >= ComputerConstants.HeavyCpuPercent).MaxBy(p => p.CpuPercent);
        var byMemory = sample.Programs.Where(p => 100 * p.MemoryBytes / totalMemory >= ComputerConstants.HeavyMemoryPercent)
            .MaxBy(p => p.MemoryBytes);

        if (byCpu is null && byMemory is null)
        {
            if (sample.TotalCpuPercent < ComputerConstants.BusyCpuPercent)
                return ProcedureResult.Ok("Nenhum programa pesando.");

            // Os processos protegidos do Windows não aparecem para o usuário comum.
            ComputerConstants.Found(context, FindingLevel.Attention, "O Windows está ocupado",
                "Pode ser uma atualização ou o antivírus. Espere alguns minutos e teste de novo.");
            return ProcedureResult.Ok($"Processador em {sample.TotalCpuPercent:0}%.");
        }

        var program = byCpu ?? byMemory!;
        var name = FriendlyNames.GetValueOrDefault(program.Name, program.Name);
        var use = byCpu is not null
            ? $"{program.CpuPercent:0}% do processador"
            : $"{ComputerConstants.Size(program.MemoryBytes)} de memória";
        ComputerConstants.Found(context, FindingLevel.Attention, $"{name} está pesando",
            $"Está usando {use}. Salve o que estiver fazendo nele, feche e abra de novo.");
        return ProcedureResult.Ok($"{name}: {use}.");
    }
}

/// <summary>Temporários antigos do usuário do Windows.</summary>
public sealed class CleanUserTempProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "computer.clean-user";
    public string DisplayName => "Limpando arquivos temporários";
    public bool RequiresElevation => false;
    public bool RunsEvenAfterFailure => true;
    public TimeSpan Timeout => ComputerConstants.CleanupBudget + TimeSpan.FromSeconds(30);

    public Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var result = TempCleaner.Clean(platform.Cleanup!.User(), platform.Now(), ComputerConstants.CleanupBudget, cancellationToken);
        context.Log($"Temporários do usuário: {result.Deleted} apagado(s), {ComputerConstants.Size(result.FreedBytes)} liberado(s), " +
                    $"{result.Kept} mantido(s){(result.Interrupted ? "; parou no tempo limite" : "")}.");

        if (result.FreedBytes >= 100L * 1024 * 1024)
            ComputerConstants.Found(context, FindingLevel.Info, "Limpeza", $"Liberei {ComputerConstants.Size(result.FreedBytes)} de espaço.");
        return Task.FromResult(ProcedureResult.Ok(CleanupText.For(result)));
    }
}

/// <summary>
/// Temporários do Windows e sobras de atualização. Só com o serviço instalado: sem ele o Windows pediria a senha
/// de administrador, que a funcionária não tem, por um ganho pequeno.
/// </summary>
public sealed class CleanWindowsTempProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "computer.clean-windows";
    public string DisplayName => "Limpando sobras do Windows";
    public bool RequiresElevation => true;
    public bool RunsEvenAfterFailure => true;
    public TimeSpan Timeout => ComputerConstants.CleanupBudget + TimeSpan.FromSeconds(30);

    public string? WhyNotNeeded(RunState state) =>
        platform.Services.Find(ServiceConstants.ServiceName)?.State == ServiceState.Running
            ? null
            : "Só nos computadores com o WP Support Tools instalado.";

    public Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var targets = platform.Cleanup!.Windows(platform.Health!.RestartPending());
        var result = TempCleaner.Clean(targets, platform.Now(), ComputerConstants.CleanupBudget, cancellationToken);
        context.Log($"Sobras do Windows: {result.Deleted} apagado(s), {ComputerConstants.Size(result.FreedBytes)} liberado(s), " +
                    $"{result.Kept} mantido(s){(result.Interrupted ? "; parou no tempo limite" : "")}.");
        return Task.FromResult(ProcedureResult.Ok(CleanupText.For(result)));
    }
}

internal static class CleanupText
{
    public static string For(CleanupResult result) =>
        result.Deleted == 0 ? "Não havia o que limpar." : $"{ComputerConstants.Size(result.FreedBytes)} liberados.";
}

/// <summary>Disco cheio, com defeito ou HD antigo.</summary>
public sealed class CheckDiskProcedure(PlatformServices platform) : IProcedure
{
    public string Id => "computer.disk";
    public string DisplayName => "Verificando o disco";
    public bool RequiresElevation => false;
    public bool RunsEvenAfterFailure => true;

    public async Task<ProcedureResult> ExecuteAsync(ProcedureContext context, CancellationToken cancellationToken)
    {
        var space = platform.Health!.SystemDisk();
        var hardware = await platform.Health.SystemDiskHardwareAsync(cancellationToken);
        var kind = hardware.IsHardDrive switch { true => "HD", false => "SSD", null => "disco" };
        var summary = $"{kind} com {ComputerConstants.Size(space.FreeBytes)} livres de {ComputerConstants.Size(space.TotalBytes)}.";
        context.Log($"Disco do Windows: {summary} Defeito: {hardware.IsFailing switch { true => "sim", false => "não", null => "não informado" }}.");

        if (hardware.IsFailing == true)
        {
            ComputerConstants.Found(context, FindingLevel.Problem, "O disco deste computador está com defeito",
                "Chame o suporte agora: há risco de perder arquivos.");
            return ProcedureResult.Fail("O disco avisa que está com defeito.");
        }

        if (space.FreeBytes < ComputerConstants.DiskFullBytes)
        {
            ComputerConstants.Found(context, FindingLevel.Problem, "O disco está cheio",
                $"Sobraram só {ComputerConstants.Size(space.FreeBytes)}. Chame o suporte para liberar espaço.");
            return ProcedureResult.Fail(summary);
        }

        if (space.FreeBytes < ComputerConstants.LowDiskBytes)
            ComputerConstants.Found(context, FindingLevel.Attention, "O disco está quase cheio",
                $"Sobraram {ComputerConstants.Size(space.FreeBytes)}. Avise o suporte para liberar espaço.");

        if (hardware.IsHardDrive == true)
            ComputerConstants.Found(context, FindingLevel.Attention, "Este computador usa um HD antigo",
                "É a causa mais comum de lentidão. Avise o suporte: trocar por um SSD costuma resolver.");

        return ProcedureResult.Ok(summary);
    }
}
