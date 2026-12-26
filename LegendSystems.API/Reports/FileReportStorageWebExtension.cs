using System.Text.RegularExpressions;
using DevExpress.XtraReports.UI;
using DevExpress.XtraReports.Web.Extensions;

namespace LegendSystems.API.Reports;

/// <summary>
/// Stores editable REPX report layouts on the API server.
/// All authenticated ERP users can create and edit reports during the initial rollout.
/// Move to company/user-aware storage when report permissions are introduced.
/// </summary>
public sealed class FileReportStorageWebExtension : ReportStorageWebExtension
{
    private static readonly Regex SafeReportName = new(
        @"^[A-Za-z0-9][A-Za-z0-9_-]{0,79}$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant);

    private readonly string _reportDirectory;

    public FileReportStorageWebExtension(IWebHostEnvironment environment)
    {
        _reportDirectory = Path.Combine(
            environment.ContentRootPath,
            "ReportsFiles",
            "Layouts");

        Directory.CreateDirectory(_reportDirectory);

        // Give the designer a valid first report to open on its initial launch.
        var starterReportPath = Path.Combine(_reportDirectory, "NewReport.repx");
        if (!File.Exists(starterReportPath))
        {
            using var starterReport = new XtraReport();
            starterReport.SaveLayoutToXml(starterReportPath);
        }
    }

    public override Dictionary<string, string> GetUrls()
    {
        return Directory
            .EnumerateFiles(_reportDirectory, "*.repx", SearchOption.TopDirectoryOnly)
            .Select(Path.GetFileNameWithoutExtension)
            .Where(name => !string.IsNullOrWhiteSpace(name))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .ToDictionary(name => name!, name => name!, StringComparer.OrdinalIgnoreCase);
    }

    public override bool IsValidUrl(string url)
    {
        return !string.IsNullOrWhiteSpace(url) && SafeReportName.IsMatch(url);
    }

    public override bool CanSetData(string url)
    {
        return IsValidUrl(url);
    }

    public override byte[] GetData(string url)
    {
        if (!IsValidUrl(url))
            throw new InvalidOperationException("The report name is invalid.");

        var path = GetReportPath(url);
        if (!File.Exists(path))
            throw new FileNotFoundException($"Report '{url}' was not found.");

        return LegacyReportLayoutCompatibility.Read(path);
    }

    public override void SetData(XtraReport report, string url)
    {
        ArgumentNullException.ThrowIfNull(report);

        if (!IsValidUrl(url))
            throw new InvalidOperationException("The report name is invalid.");

        report.SaveLayoutToXml(GetReportPath(url));
    }

    public override string SetNewData(XtraReport report, string defaultUrl)
    {
        ArgumentNullException.ThrowIfNull(report);

        var candidate = MakeSafeName(defaultUrl);
        var name = candidate;
        var suffix = 1;

        while (File.Exists(GetReportPath(name)))
        {
            name = $"{candidate}_{suffix++}";
        }

        SetData(report, name);
        return name;
    }

    private string GetReportPath(string url)
    {
        // Validate before combining to prevent path traversal.
        if (!IsValidUrl(url))
            throw new InvalidOperationException("The report name is invalid.");

        return Path.Combine(_reportDirectory, url + ".repx");
    }

    private static string MakeSafeName(string? value)
    {
        var source = string.IsNullOrWhiteSpace(value) ? "NewReport" : value.Trim();
        var safe = Regex.Replace(source, @"[^A-Za-z0-9_-]", "_");
        safe = safe.Trim('_', '-');

        if (string.IsNullOrWhiteSpace(safe))
            safe = "NewReport";

        if (!char.IsLetterOrDigit(safe[0]))
            safe = "Report_" + safe;

        if (safe.Length > 80)
            safe = safe[..80];

        return safe;
    }
}
