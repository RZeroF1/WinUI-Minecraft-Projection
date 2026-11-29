namespace RZeroF1.Minecraft.Projection;

internal enum LegacyResourceLayout { Terrain, SplitTextures, NamespacedTextures }
internal enum LegacyEra { AlphaInitial, AlphaBiomes, Beta, Release, Jungle, SlabTop, TexturePacks, NamespacedSprites, SecondLog }

internal sealed record LegacyProfile(string Version, LegacyEra Era, LegacyResourceLayout Layout)
{
    internal static LegacyProfile? Select(string identity) => identity switch
    {
        "0723B15A4B56B202A46574F2BF039DA2760F838E8EA3CE5AAC683B26DBF38E8E" => new("a1.1.0", LegacyEra.AlphaInitial, LegacyResourceLayout.Terrain),
        "63276BF2617068FFBAF2A1992D1F06F9339C96C21991EAFC9583D5F3E7074B9C" => new("a1.2.6", LegacyEra.AlphaBiomes, LegacyResourceLayout.Terrain),
        "AF1FA04B8006D3EF78C7E24F8DE4AA56F439A74D7F314827529062D5BAB6DB4C" => new("b1.7.3", LegacyEra.Beta, LegacyResourceLayout.Terrain),
        "136E3DD54454E96175BADF50BEE2CDEBDAB9E7D66FEE4FD6D135F39EAD99EB58" => new("1.0", LegacyEra.Release, LegacyResourceLayout.Terrain),
        "C1C3740A912EF523A8BD46605AB5708643498330140CBA175C7CE6F177E468E1" => new("1.2.5", LegacyEra.Jungle, LegacyResourceLayout.Terrain),
        "C5F4972BD775E03B1D3A1255D962FFC00F8C1F6AD98A30A149D5F107153C0DA6" => new("1.4.7", LegacyEra.SlabTop, LegacyResourceLayout.Terrain),
        "DC0FA48951F61C12EAFEDE5E46E248AA86AB86D1E4C28CD880C1D9C348EC44D6" => new("1.5.2", LegacyEra.TexturePacks, LegacyResourceLayout.SplitTextures),
        "F4513E51C766CDD1D32CA8ACD0835D7E16E2851EBEA3F2A3B4CE5AE696BAF3AE" => new("1.6.4", LegacyEra.NamespacedSprites, LegacyResourceLayout.NamespacedTextures),
        "A4FC2284657544E0F4BCC964F927C2FDA3E3A205178ED1D5D58883AAF9780CCE" => new("1.7.10", LegacyEra.SecondLog, LegacyResourceLayout.NamespacedTextures),
        _ => null
    };
}
