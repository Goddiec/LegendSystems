using System;
using System.IO;
using System.Text.RegularExpressions;
using DevExpress.XtraReports.UI;

namespace LegendSystems.Reports.Design.Reports
{
    public static class ReportLayoutExporter
    {
        /// <summary>Exports the Visual Studio UsersReport as Reports\UsersReport.repx.</summary>
        public static string ExportUsersReport()
        {
            using (var report = new UsersReport())
            {
                return Export(report, "UsersReport");
            }
        }

        public static string Export(XtraReport report, string reportName)
        {
            if (report == null)
                throw new ArgumentNullException(nameof(report));

            if (string.IsNullOrWhiteSpace(reportName) ||
                !Regex.IsMatch(reportName, @"^[A-Za-z0-9][A-Za-z0-9_-]{0,79}$"))
                throw new ArgumentException(
                    "Report name must contain only letters, numbers, underscores or hyphens.",
                    nameof(reportName));

            var reportsDirectory = Path.GetFullPath(
                Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"..\..\Reports"));

            Directory.CreateDirectory(reportsDirectory);
            var filePath = Path.Combine(reportsDirectory, reportName + ".repx");
            report.SaveLayoutToXml(filePath);
            return filePath;
        }
    }
}
