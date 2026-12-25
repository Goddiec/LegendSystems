using System.Text;
using DevExpress.XtraReports.UI;

namespace LegendSystems.API.Reports;

internal static class LegacyReportLayoutCompatibility
{
    internal static void Load(XtraReport report, string path)
    {
        ArgumentNullException.ThrowIfNull(report);
        using var stream = Open(path);
        report.LoadLayoutFromXml(stream);
    }

    internal static byte[] Read(string path) => Rewrite(File.ReadAllBytes(path));

    internal static MemoryStream Open(string path) => new(Read(path), writable: false);

    internal static byte[] Rewrite(byte[] layout)
    {
        var xml = Encoding.UTF8.GetString(layout);
        var rewritten = xml
            .Replace("BackOffice.Reports.Design", "LegendSystems.Reports.Design", StringComparison.Ordinal)
            .Replace("BackOffice.API.", "LegendSystems.API.", StringComparison.Ordinal);
        return rewritten == xml ? layout : Encoding.UTF8.GetBytes(rewritten);
    }
}
