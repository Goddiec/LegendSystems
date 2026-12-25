using System.Drawing;
using DevExpress.XtraPrinting.Drawing;

namespace LegendSystems.API.ReportsFiles.Layouts;

internal static class LegacyReportImages
{
    internal static ImageSource LoadDefaultLogo() => Load("GeneralLedger.LegendSystems.png");

    internal static ImageSource LoadTaxInvoiceHeading() => Load("Legacy.taxinvoice.png");

    private static ImageSource Load(string resource)
    {
        using var stream = typeof(LegacyReportImages).Assembly.GetManifestResourceStream(
            "LegendSystems.API.ReportsFiles.Layouts." + resource)
            ?? throw new InvalidOperationException($"The embedded legacy report image {resource} is missing.");
        using var image = Image.FromStream(stream);
        return new ImageSource(new Bitmap(image), true);
    }
}
