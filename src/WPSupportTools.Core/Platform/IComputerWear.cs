namespace WPSupportTools.Core.Platform;

/// <summary>Sinais de peça cansada. Null = o Windows não informou.</summary>
/// <param name="WearPercent">Vida já gasta do SSD do Windows (0 a 100); muitos discos não informam ou dizem 0.</param>
/// <param name="DiskErrors">Setor ruim ou aviso de falha do disco do Windows, nos últimos 30 dias.</param>
/// <param name="PowerLosses">
/// Vezes, em 30 dias, em que o PC apagou sem desligar, sem tela azul e sem ninguém segurar o botão. O Windows não mede a
/// fonte: pode ser ela, a tomada ou falta de luz.
/// </param>
/// <param name="BlueScreens">Telas azuis em 30 dias.</param>
public sealed record ComputerWear(int? WearPercent, int? DiskErrors, int? PowerLosses, int? BlueScreens);

/// <summary>Só lê: nada é alterado. Precisa de administrador (o serviço já roda como sistema).</summary>
public interface IComputerWear
{
    Task<ComputerWear> ReadAsync(CancellationToken cancellationToken);
}
