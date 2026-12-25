using System.Data;
using System.Text.Json;
using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using LegendSystems.API.ReportsFiles.Layouts.Legacy.Customers;
using DevExpress.XtraReports.UI;
using DevExpress.XtraPrinting.Drawing;
using MySqlConnector;
namespace LegendSystems.API.Reports;
internal static class LegacyCustomerStatement
{
    internal const string Prefix = "CustomerStatementReport~";
    internal sealed record Criteria(int PeriodFrom, int PeriodTo, string StoreFrom, string StoreTo, string? CustomerFrom, string? CustomerTo, bool LastYearTransactions, bool ExcludeZeroBalances, string Mode, string Range);
    internal static XtraReport Open(string id, HttpContext request, CompanyScope scope)
    {
        if (scope.Permissions.GetValueOrDefault("ERPReports") != 1 || scope.Permissions.GetValueOrDefault("ERPReportsCustomers") != 1) throw new UnauthorizedAccessException("Report access denied.");
        var token = id[Prefix.Length..];
        if (token.Length is < 4 or > 16384) throw new InvalidOperationException("Invalid criteria.");
        var f = JsonSerializer.Deserialize<Criteria>(Convert.FromBase64String(token.Replace('-', '+').Replace('_', '/').PadRight((token.Length + 3) / 4 * 4, '=')), new JsonSerializerOptions(JsonSerializerDefaults.Web)) ?? throw new InvalidOperationException("Missing criteria.");
        if (f.PeriodFrom < 1 || f.PeriodTo > 13 || f.PeriodFrom > f.PeriodTo || string.IsNullOrWhiteSpace(f.StoreFrom) || string.IsNullOrWhiteSpace(f.StoreTo) || string.CompareOrdinal(f.StoreFrom, f.StoreTo) > 0 || (f.CustomerFrom?.Length ?? 0) > 100 || (f.CustomerTo?.Length ?? 0) > 100) throw new InvalidOperationException("Invalid ledger filters.");
        if (!CompanyAssignedStores.Allows(scope, f.StoreFrom) || !CompanyAssignedStores.Allows(scope, f.StoreTo)) throw new UnauthorizedAccessException("Store access denied.");
        using var db = CompanyOperationalConnection.OpenAsync(request, () => throw new InvalidOperationException("Company session required."), request.RequestAborted).GetAwaiter().GetResult();
        var periods = PeriodController.ReadConfiguredPeriodsAsync(db, f.LastYearTransactions, request.RequestAborted).GetAwaiter().GetResult().Where(x => x.PeriodNumber >= f.PeriodFrom && x.PeriodNumber <= f.PeriodTo).OrderBy(x => x.PeriodNumber).ToList();
        if (periods.Count != f.PeriodTo - f.PeriodFrom + 1) throw new InvalidOperationException("Selected financial periods are not configured.");
        var start = periods.Min(x => DateTime.ParseExact(x.StartDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        var end = periods.Max(x => DateTime.ParseExact(x.EndDate, "yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture));
        if (f.Mode is not ("normal" or "open") || f.Range is not ("both" or "debtors" or "creditors")) throw new InvalidOperationException("Invalid statement mode.");
        bool open = f.Mode == "open";
        string opening = "COALESCE(c.balance,0)";
        if (!f.LastYearTransactions) for (int i = 1; i <= 13; i++) opening += $"+COALESCE(c.LastBal{i:00},0)";
        for (int i = 1; i < f.PeriodFrom; i++) opening += $"+COALESCE(c.{(f.LastYearTransactions ? "LastBal" : "Balance")}{i:00},0)";
        string filter = " WHERE c.Store BETWEEN @StoreFrom AND @StoreTo AND (@Low='' OR c.Code>=@Low) AND (@High='' OR c.Code<=@High)" + CompanyAssignedStores.Filter(scope, "c.Store");
        void Bind(MySqlCommand cmd) { cmd.Parameters.AddWithValue("@StoreFrom", f.StoreFrom); cmd.Parameters.AddWithValue("@StoreTo", f.StoreTo); cmd.Parameters.AddWithValue("@Low", f.CustomerFrom ?? ""); cmd.Parameters.AddWithValue("@High", f.CustomerTo ?? ""); CompanyAssignedStores.Bind(cmd, scope); }
        var customers = new DataTable(); var transactions = new DataTable();
        using (var tx = db.BeginTransaction(IsolationLevel.RepeatableRead))
        {
            using (var cmd = new MySqlCommand("SELECT c.ID AS CustomerId,c.Code,c.Store,c.Description AS CustomerName,c.Address01,c.Address02,c.Address03,c.Address04,c.Address05,c.Cellphone,c.Email,c.Tel,c.TaxRef,COALESCE(c.Creditlimit,0) AS Creditlimit,m.description AS StoreName,m.address_1,m.address_2,m.address_3,m.Info1,m.Info2,m.Info3,m.Info4,m.Info5,m.BankDetails,m.CurrencySymbol,p.StatementComment,p.com_logo," + opening + " AS Opening FROM tblcustomers c JOIN tblmultistore m ON m.code=c.Store CROSS JOIN (SELECT StatementComment,com_logo FROM tblparameters LIMIT 1) p" + filter, db, tx)) { Bind(cmd); using var r = cmd.ExecuteReader(); customers.Load(r); }
            string sql = open ? "SELECT c.ID AS CustomerId,v.ID,v.sale_date AS TranDate,v.doc_number AS Ref,v.doc_type AS Kind,v.link_doc AS Link,COALESCE(v.total,0) AS Amount,COALESCE(v.amount_paid,0) AS Paid FROM view_open_item_statement v JOIN tblcustomers c ON c.Code=v.customer AND c.Store=v.store" : "SELECT c.ID AS CustomerId,v.ID,v.Date AS TranDate,v.Reference AS Ref,v.Description AS Descr,v.Per AS Period,COALESCE(v.Amount,0) AS Amount FROM tblledgertrn v JOIN tblcustomers c ON c.Code=v.Acc AND c.Store=v.Store";
            sql += filter + (open ? " AND v.doc_type IN ('1','2','R','J32','300') AND v.sale_date<=@End" : " AND v.GDC='C' AND v.Date<=@End AND v.Date>=@HistoryStart") + " ORDER BY TranDate,v.ID";
            using (var cmd = new MySqlCommand(sql, db, tx)) { Bind(cmd); cmd.Parameters.AddWithValue("@End", end); if (!open) cmd.Parameters.AddWithValue("@HistoryStart", new DateTime(end.Year, end.Month, 1).AddMonths(-3)); if (!open) cmd.Parameters["@HistoryStart"].Value = start < (DateTime)cmd.Parameters["@HistoryStart"].Value ? start : cmd.Parameters["@HistoryStart"].Value; using var r = cmd.ExecuteReader(); transactions.Load(r); }
            tx.Commit();
        }
        // Statement rows are one-to-many: do not inherit customer primary keys,
        // unique constraints, auto-increment or read-only column metadata.
        var rows = new DataTable("CustomerStatement");
        foreach (DataColumn column in customers.Columns)
            rows.Columns.Add(column.ColumnName, column.DataType);
        foreach (var n in new[] { "Acc", "customer", "customer_name", "CompanyNamesM", "store_name", "ComAdds1", "ComAdds2", "ComAdds3", "comaddr1", "comaddr2", "comaddr3", "CusAdd1", "CusAdd2", "CusAdd3", "CusAdd4", "CusAdd5", "ComInfo1", "ComInfo2", "ComInfo3", "ComInfo4", "ComInfo5", "Reference", "Description", "doc_number", "descr" }) rows.Columns.Add(n, typeof(string));
        foreach (var n in new[] { "Date", "sale_date", "date_from", "date_to" }) rows.Columns.Add(n, typeof(DateTime));
        foreach (var n in new[] { "Debit", "Credit", "Amount", "total", "Current", "Days30", "Days60", "Days90", "Days120", "30days", "60days", "90days", "120days", "BalanceDue", "CreditUsed", "AvailableBalance", "openingbal", "opendebit", "opencredit" }) rows.Columns.Add(n, typeof(decimal));
        rows.Columns.Add("RowOrder", typeof(int));
        var lookup = transactions.AsEnumerable().ToLookup(r => Convert.ToInt32(r["CustomerId"]));
        decimal Num(DataRow r, string n) => r.IsNull(n) ? 0 : Convert.ToDecimal(r[n]);
        string Str(DataRow r, string n) => Convert.ToString(r[n]) ?? "";
        var month = new DateTime(end.Year, end.Month, 1); int order = 0;
        foreach (DataRow c in customers.Rows)
        {
            var all = lookup[Convert.ToInt32(c["CustomerId"])].ToList();
            decimal Outstanding(DataRow r) => Num(r, "Amount") - Num(r, "Paid");
            var selected = all.Where(r => (DateTime)r["TranDate"] >= start && (open || (int.TryParse(Str(r, "Period"), out var per) && per >= f.PeriodFrom && per <= f.PeriodTo))).ToList();
            var aging = new decimal[5]; decimal op = Num(c, "Opening"); decimal due;
            if (open) { var eligible = all.Where(r => Str(r, "Kind") is "1" or "J32" or "300").ToList(); op = eligible.Where(r => (DateTime)r["TranDate"] < start).Sum(Outstanding); foreach (var r in eligible) { var d = (DateTime)r["TranDate"]; int bucket = Math.Clamp((month.Year - d.Year) * 12 + month.Month - d.Month, 0, 4); aging[bucket] += Outstanding(r); } due = aging.Sum(); if (f.ExcludeZeroBalances) selected = selected.Where(r => Str(r, "Kind") is "1" or "J32" or "300").Where(r => Outstanding(r) != 0).ToList(); }
            else { due = op + selected.Sum(r => Num(r, "Amount")); foreach (var r in all) { var d = (DateTime)r["TranDate"]; int bucket = Math.Clamp((month.Year - d.Year) * 12 + month.Month - d.Month, 0, 4); aging[bucket] += Num(r, "Amount"); } aging[4] += due - aging.Sum(); }
            if ((f.ExcludeZeroBalances && due == 0) || (f.Range == "debtors" && due <= 0) || (f.Range == "creditors" && due >= 0)) continue;
            void Add(DataRow? t, decimal amount, string desc, string reference, DateTime date) { var r = rows.NewRow(); foreach (DataColumn col in customers.Columns) r[col.ColumnName] = c[col]; r["Acc"] = r["customer"] = c["Code"]; r["customer_name"] = c["CustomerName"]; r["CompanyNamesM"] = r["store_name"] = c["StoreName"]; for (int i = 1; i <= 3; i++) r[$"ComAdds{i}"] = r[$"comaddr{i}"] = c[$"address_{i}"]; for (int i = 1; i <= 5; i++) { r[$"CusAdd{i}"] = c[$"Address{i:00}"]; r[$"ComInfo{i}"] = c[$"Info{i}"]; } r["Date"] = r["sale_date"] = date; r["date_from"] = start; r["date_to"] = end; r["Reference"] = r["doc_number"] = reference; r["Description"] = r["descr"] = desc; r["Amount"] = r["total"] = amount; r["Debit"] = Math.Max(0, amount); r["Credit"] = Math.Max(0, -amount); r["Current"] = aging[0]; for (int i = 1; i <= 4; i++) { r[$"Days{i * 30}"] = aging[i]; r[$"{i * 30}days"] = aging[i]; } r["BalanceDue"] = r["CreditUsed"] = due; r["AvailableBalance"] = Num(c, "Creditlimit") - due; r["openingbal"] = op; r["opendebit"] = Math.Max(0, op); r["opencredit"] = Math.Max(0, -op); r["RowOrder"] = ++order; rows.Rows.Add(r); }
            if (!open) Add(null, op, "Balance brought forward", "", start);
            foreach (var t in selected) { var reference = Str(t, "Ref"); var desc = open ? (Str(t, "Kind") switch { "1" => "TAX INVOICE", "2" => "CREDIT NOTE", "R" or "300" => "PAYMENT", _ => "JOURNAL" }) + " - " + reference + (Str(t, "Link") == "" ? "" : " FOR " + Str(t, "Link")) : Str(t, "Descr"); Add(t, open && f.ExcludeZeroBalances ? Outstanding(t) : Num(t, "Amount"), desc, reference, (DateTime)t["TranDate"]); }
            if (open && selected.Count == 0) Add(null, 0, "No transactions in selected period", "", start);
        }
        if (open) { var report = new rpt_open_item_customer_statement(); report.Bind(rows); return report; } else { var report = new rpt_customer_statement(); report.Bind(rows); return report; }
    }
}
