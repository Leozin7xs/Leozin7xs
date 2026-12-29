# Padrão WP — Etiquetadoras Zebra

Referência para o módulo "Problema na etiquetadora".

**Decisão do suporte:** quando uma configuração estiver fora do padrão, o app **corrige sozinho**
(volta para o valor desta tabela) e registra no log o valor antigo e o novo. Só os campos listados
aqui podem ser alterados; nenhum outro.

Fontes: prints do driver enviados pelo suporte — ZDesigner GC420t (EPL) (a TLP2844 usa o mesmo padrão)
e ZDesigner ZD230-203dpi ZPL. Os drivers EPL e ZPL têm telas e nomes de campos diferentes.

## Modelos usados nas unidades

| Modelo | Linguagem do driver | Padrão |
|---|---|---|
| ZDesigner GC420t (EPL) | EPL | este documento |
| ZDesigner TLP 2844 | EPL | este documento |
| ZDesigner ZD230-203dpi ZPL | ZPL | seção "Driver ZPL" abaixo |
| ZDesigner ZD220-203dpi ZPL | ZPL | mesmo padrão da ZD230 |

## Regras gerais (todos os modelos)

| Regra | Valor |
|---|---|
| Modo de impressão | **Térmico direto** (Direct thermal) em **todos** os modelos |
| Velocidade | **sempre a máxima** que o driver permitir |
| Escuridão | escala até 15 → **13**; escala até 30 → **26** (ZPL, definido pelo suporte em 24/11) |
| Tamanho | 50,8 × 25,4 mm (2 × 1 polegadas) |

---

# Driver EPL (GC420t, TLP2844)

## Aba "Options"

| Campo | Valor padrão | Observação |
|---|---|---|
| No. Of Copies | 1 | |
| Speed | **máximo do driver** | |
| Darkness | **13** (escala até 15) | |
| Stocks | User defined | |
| Paper Format → unidade | mm (exibição) | configurado em inch e depois trocado para mm |
| Orientação | portrait | |
| rotate 180° | **marcado** | obrigatório nos EPL (confirmado) |
| Width × Height | **2,00 × 1,00 in** (50,8 × 25,4 mm) | |
| Unprintable Area (Left/Right/Top/Bottom) | 0,00 | |

## Aba "Advanced Setup"

| Campo | Valor padrão |
|---|---|
| Media settings | **Direct thermal** (o print de referência estava em Thermal transfer, fora do padrão) |
| Media type | Label with gaps |
| Device options | None |
| Top of form backup | marcado |
| Reverse sensor | desmarcado |
| Gap/Mark Height | 3,00 mm |
| Offset | 0,00 mm |
| Cut position | 0,00 mm |
| Top offset | 1,50 mm |
| Cutter | Never |

## Aba "Dithering"

| Campo | Valor padrão | Observação |
|---|---|---|
| Dithering type | **None** | melhora o código de barras |

**O app corrige sozinho** Darkness, Dithering, Direct thermal, velocidade e rotate 180°. Mapeado em 19/11 na TLP 2844 e,
em 15/12, conferido na tela do driver também na GC420t (EPL e ZPL), ZD220 EPL e ZD230 EPL, que usam o mesmo driver (bloco interno de 1533 bytes, assinatura "NICELbl64", modelo gravado na posição 1700; nos ZPL a rotação fica desmarcada):

| Posição | Campo | Valores |
|---|---|---|
| 230 | rotate 180° | 1 byte: 0 = desmarcado, 1 = marcado (fora da área do CRC) |
| 898 | CRC-16 | CCITT (polinômio 0x1021) da área protegida, que vai até o fim do DEVMODE |
| 1252 | Darkness | 0 … 15 (inteiro de 4 bytes; padrão do driver 7) |
| 1256 | Velocidade | EPL: décimos de cm/s (GC420t 101, TLP 2844 83, ZD220 100); ZPL: polegadas/s (GC420t 4) |
| 1364 | Media settings | EPL: 0 = Direct thermal, 1 = Thermal transfer; no driver ZPL (GC420t) é o contrário |
| 1488 | Dithering | 0 = Smooth, 1 = Scanned, 2 = Detail, 3 = None (inteiro de 4 bytes) |

Sem recalcular o CRC o driver descarta Darkness e Dithering (volta ao padrão de fábrica). O app recalcula pela
diferença em relação ao DEVMODE lido do próprio driver. "Top offset" não é corrigido pelo app.
Num driver Zebra com outro bloco interno o app não mexe e avisa que os gráficos não foram conferidos.

> **Atenção:** com Dithering = None, a **página de teste do Windows sai em branco** nesses modelos.
> Portanto o app **nunca** deve usar a página de teste do Windows para avaliar a etiquetadora.

## Calibração

Botão **Calibrate** na aba "Advanced Setup". O app deve fazer o equivalente, apenas depois de confirmar
que as configurações estão no padrão e a etiqueta continua desconfigurada. Método exato
(comando enviado à impressora) a validar em teste com cada modelo.

---

# Driver ZPL (ZD230-203dpi e ZD220-203dpi)

## Config. de página

| Campo | Valor padrão | Observação |
|---|---|---|
| Formato → Selecionar | Personalizar | |
| Largura × Altura | **50,8 × 25,4 mm** | mesmo tamanho dos modelos EPL |
| Tipo de mídia | Etiquetas com intervalos | |
| Rotação | **0° - Retrato** | diferente dos EPL, confirmado |
| Etiqueta espelho | desmarcado | |
| Inverso | desmarcado | |

## Opções de Impressão

| Campo | Valor padrão | Observação |
|---|---|---|
| Velocidade | **152 mm/s** (máxima) | |
| Escuridão | **26** (escala até 30) | o driver vem com 15; era 24 até 24/11 |
| Modo de impressão | **Térmico direto** | o driver vem com Transferência térmica |
| Offset Topo | 1 mm | |
| Offset Esquerda | 1 mm | confirmado |
| Backfeed | Padrão | |
| Pausar | Sem pausa | |
| Caracteres de controle | Padrão | |
| RTC atualizar | Horário de impressão inicial | |
| Cancelar todos os documentos antes da impressão | desmarcado | |

## Opções de gráficos

| Campo | Valor padrão | Observação |
|---|---|---|
| Interpolação | **Clipart** (extremo direito) | |
| Modo de transferência de imagem | Impressão direta | |
| Tipo de gráfico | ZIP | |

> **Atenção:** com Interpolação = Clipart, a **página de teste do Windows não sai** neste modelo, mas a
> página de teste **do próprio driver** (botão "Página de teste") sai normalmente.

O app corrige sozinho essas três opções, mais Escuridão e Modo de impressão. Mapeado em 10/11 no **ZDesigner ZD220-203dpi ZPL** (bloco interno de
13482 bytes, assinatura "NICELbl64"), em posições do DEVMODE (inteiros de 4 bytes):

| Posição | Campo | Valores |
|---|---|---|
| 1888 | Interpolação | 0 = Foto … 5 = Clipart (padrão do driver: 0) |
| 2136 | Modo de transferência | 0 = Impressão direta, 1 = Baixar (com Baixar, Tipo de gráfico fica bloqueado) |
| 1872 | Tipo de gráfico | 2 = ZIP, 11 = Padrão (com Baixar o driver grava 11) |
| 1836 | Modo de impressão | 0 = Transferência térmica (padrão do driver), 1 = Térmico direto |
| 3006 | Escuridão | escala interna 0 … 1000 para a tela 0 … 30: valor = escuridão × 1000 / 30, truncado (15 = 500, 26 = 866) |

**Driver 8.6.4** (bloco interno de 11766 bytes), mapeado em 29/12 na tela do ZD230 com o driver oficial do catálogo da
Microsoft (8.6.4.23832), mudando uma opção por vez. A ZD220 e a ZD230 vêm no mesmo pacote e só diferem no nome do modelo:

| Campo | Driver novo (13482) | 8.6.4 (11766) |
|---|---|---|
| Interpolação | 1888 | 1578 |
| Modo de transferência | 2136 | 1826 |
| Tipo de gráfico | 1872 | 1562 |
| Modo de impressão | 1836 | 1526 |
| Escuridão | 3006 | 2485 |

Escuridão e Modo de impressão mapeados em 24/11 (sem CRC). O app grava os dois junto com os gráficos; a tela do
driver mostrou 26 e Térmico direto com os valores gravados direto.

---

# Como o app pode ler/alterar essas configurações (investigação)

Relatório de 26/10, PC com **ZDesigner ZD230-203dpi ZPL**, driver **8.6.4.23827**, porta USB001:

- **Legível pelo Windows (formato padrão):** tamanho da etiqueta, orientação, resolução (203 dpi), cópias.
- **Não legível diretamente:** escuridão, velocidade, modo de impressão, offsets, interpolação etc.
  Ficam num bloco interno do driver (~11 KB, assinatura "Nice") dentro da configuração da impressora.
- Preferências do usuário e padrão da impressora estavam idênticos.
- **Atenção:** nesse PC a etiqueta estava configurada como **104,0 × 50,8 mm** (4 × 2 pol), não 50,8 × 25,4 mm.

Abordagem proposta ("configuração modelo"): um técnico deixa uma impressora de cada modelo exatamente no
padrão; o app guarda essa configuração completa e, nas unidades, compara e reaplica pelo próprio Windows,
somente quando o modelo **e a versão do driver** forem iguais aos do modelo guardado.

## Capturar a configuração modelo (técnico, uma vez por modelo e versão de driver)

1. Num PC com a Zebra instalada (ZD230/ZD220 ou GC420t/TLP2844), abra **Preferências de impressão**
   e deixe **todas** as abas exatamente como nas tabelas acima. Clique em **OK**.
2. Imprima pela própria tela do driver (**Página de teste**) e confira se a etiqueta sai certa.
3. Feche o WP Support Tools, se estiver aberto. No PowerShell, rode o exe com `--capturar-modelo`, por exemplo:
   `& "$env:USERPROFILE\Downloads\WPSupportTools.exe" --capturar-modelo`
4. Aparece um resumo e abre a pasta `Área de Trabalho\WPST-configuracao-modelo`. Envie os arquivos
   dessa pasta para o desenvolvimento. Eles não têm senha nem dado pessoal.

Com os arquivos, o app passa a comparar e reaplicar essa configuração nas unidades, só quando o driver
e a versão forem iguais aos do modelo.

