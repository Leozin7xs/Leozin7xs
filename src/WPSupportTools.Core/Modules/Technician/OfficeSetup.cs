namespace WPSupportTools.Core.Modules.Technician;

/// <summary>
/// Office Professional Plus 2016 em português (a edição da mídia que o suporte usa), pelo instalador da própria Microsoft
/// (o "setup.exe" da Ferramenta de Implantação do Office), que baixa tudo do servidor dela. O app só instala: a ativação é
/// com a licença da WP, na primeira vez que alguém abre o Word ou o Excel.
/// </summary>
public static class OfficeSetup
{
    /// <summary>Endereço fixo da Microsoft, o mesmo que o winget usa. A versão muda; a assinatura digital é conferida.</summary>
    public const string Url = "https://officecdn.microsoft.com/pr/wsus/setup.exe";

    public const string Configuration = """
        <Configuration>
          <Add OfficeClientEdition="64" Channel="Current">
            <Product ID="ProPlusRetail">
              <Language ID="pt-br" />
            </Product>
          </Add>
          <Display Level="None" AcceptEULA="TRUE" />
        </Configuration>
        """;
}
