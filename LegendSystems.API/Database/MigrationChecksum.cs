using System.Security.Cryptography;
using System.Text;

namespace LegendSystems.API.Database;

internal static class MigrationChecksum
{
    internal static string Canonical(string content) => Hash(ToLf(content));

    internal static bool Matches(string content, string? recorded)
    {
        if (recorded is null) return false;
        var lf = ToLf(content);
        return EqualsHash(recorded, Hash(lf)) ||
            (lf != content && EqualsHash(recorded, Hash(content))) ||
            EqualsHash(recorded, Hash(lf.Replace("\n", "\r\n", StringComparison.Ordinal)));
    }

    internal static bool MatchesCompany(string content, string? recorded)
    {
        if (Matches(content, recorded)) return true;

        // CRLF source builds of V072, V076 and V077 used explicit LF between verbatim strings.
        // Only accept the historical digest paired with the unchanged canonical content.
        var historical = Canonical(content) switch
        {
            "B1A3C6A73443AF4C62BF8077FB2EDBE6ACF74E48084F8312F08F2123FEF3406F" => "623CFE9F1486B13AE569DA77AD1FF88572C08C1E33C92506BA51A990D0086344",
            "1565DD66E5F915737AAE37D53CAD742E9AEABCA2BF17535552ED441258301832" => "2532D3319A255BE34CDB65AFB861A30972CCD542FEE23BB955DEE66A1A33B031",
            "A9793D21F00AC43E3C98C833C28C094AC1B169049B3BCEA71341323D904D30F7" => "8B5BE63F6C060216A55160EA3A8B8573A8087F240439F5233A27AA983E250177",
            _ => null
        };
        return historical is not null && EqualsHash(recorded, historical);
    }

    private static string ToLf(string content) => content.Replace("\r\n", "\n", StringComparison.Ordinal);
    private static string Hash(string content) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(content)));
    private static bool EqualsHash(string? recorded, string expected) =>
        string.Equals(recorded, expected, StringComparison.OrdinalIgnoreCase);
}