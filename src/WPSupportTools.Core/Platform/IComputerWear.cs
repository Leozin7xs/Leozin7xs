namespace WPSupportTools.Core.Platform;

/// <summary>Sinais de peça cansada. Null = o Windows não informou.</summary>
/// <param name="WearPercent">Vida já gasta do SSD do Windows (0 a 100); muitos discos não informam ou dizem 0.</param>
/// <param name="DiskErrors">Setor ruim ou aviso de falha do disco do Windows, nos últimos 30 dias.</param>
/// <param name="PowerLosses">
/// Cada vez, em 30 dias, em que o PC apagou sem desligar, sem tela azul e sem ninguém segurar o botão, a mais nova
/// primeiro. O Windows não mede a fonte: pode ser ela, a tomada, falta de luz ou alguém desligando no estabilizador.
/// </param>
/// <param name="BlueScreens">Telas azuis em 30 dias.</param>
public sealed record ComputerWear(int? WearPercent, int? DiskErrors, IReadOnlyList<PowerLoss>? PowerLosses, int? BlueScreens);

/// <param name="Off">Última vez em que o Windows se viu ligado, com precisão de minutos. Null = ele não guardou.</param>
/// <param name="On">Quando ligou de novo.</param>
public sealed record PowerLoss(DateTimeOffset? Off, DateTimeOffset On);

/// <summary>Só lê: nada é alterado. Precisa de administrador (o serviço já roda como sistema).</summary>
public interface IComputerWear
{
    Task<ComputerWear> ReadAsync(CancellationToken cancellationToken);
}
