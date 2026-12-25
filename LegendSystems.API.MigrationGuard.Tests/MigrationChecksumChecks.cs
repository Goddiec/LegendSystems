using System.Security.Cryptography;
using System.Text;
using LegendSystems.API.Database;

internal static class MigrationChecksumChecks
{
    internal static void Run()
    {
        const string expectedLf = "FF76BCD2B51076C0BE2490AD8748D155FE22A70FED4899FA86F9B7A7B881E8F2";
        const string expectedCrlf = "ED529804A8472E8EB7ACF133EE5E83015EF8A3EFEA5CC72315C8E642EB264938";
        using var resource = typeof(MigrationChecksum).Assembly.GetManifestResourceStream(
            "BackOffice.AuthMigrations.V012__module_registry.sql") ?? throw new InvalidOperationException("V012 resource missing.");
        using var reader = new StreamReader(resource);
        var sql = reader.ReadToEnd();
        var lf = sql.Replace("\r\n", "\n");
        var crlf = lf.Replace("\n", "\r\n");
        Check(MigrationChecksum.Canonical(lf) == expectedLf && MigrationChecksum.Canonical(crlf) == expectedLf,
            "V012 canonical digest ignores checkout line endings and the UTF-8 BOM");
        Check(Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(crlf))) == expectedCrlf &&
            MigrationChecksum.Matches(lf, expectedCrlf) && MigrationChecksum.Matches(crlf, expectedLf),
            "V012 accepts both historical digests");
        Check(!MigrationChecksum.Matches(sql + "\nSELECT 1;", expectedLf) &&
            !MigrationChecksum.Matches(sql.TrimEnd(), expectedCrlf) &&
            !MigrationChecksum.Matches(sql, new string('0', 64)),
            "V012 rejects SQL changes, trailing newline removal and unknown digests");

        foreach (var (version, legacy) in new[]
        {
            ("072", "623CFE9F1486B13AE569DA77AD1FF88572C08C1E33C92506BA51A990D0086344"),
            ("076", "2532D3319A255BE34CDB65AFB861A30972CCD542FEE23BB955DEE66A1A33B031"),
            ("077", "8B5BE63F6C060216A55160EA3A8B8573A8087F240439F5233A27AA983E250177")
        })
        {
            var migration = DatabaseMigrationService.DiscoveredMigrations.Value.Single(m => m.Version == version);
            var content = $"{migration.Version}|{migration.Description}|{((IDatabaseMigrationChecksum)migration).ChecksumContent.Trim()}"
                .Replace("\r\n", "\n");
            Check(MigrationChecksum.MatchesCompany(content, legacy) &&
                !MigrationChecksum.MatchesCompany(content + "\nSELECT 1;", legacy),
                $"Company V{version} accepts its mixed Windows digest only for original content");
        }
    }

    private static void Check(bool passed, string name)
    {
        if (!passed) throw new InvalidOperationException($"Failed: {name}");
        Console.WriteLine($"Passed: {name}");
    }
}
