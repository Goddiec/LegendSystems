using LegendSystems.API.Authentication;
using LegendSystems.API.Reports;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

public sealed partial class ReportsController
{
    [HttpGet("sales-journal-all")]
    [CompanyOperation("GET", "ERPReportsCustomers", "dateFrom", "dateTo", "storeFrom", "storeTo")]
    public async Task<IActionResult> SalesJournalAll(DateOnly dateFrom, DateOnly dateTo, string storeFrom, string storeTo,
        CancellationToken cancellationToken)
    {
        if (ResolveReportScope("ERPReportsCustomers", storeFrom, storeTo) is not { } scope) return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        var filters = new LegacySalesJournals.Criteria(dateFrom, dateTo, storeFrom, storeTo);
        if (!filters.IsValid)
            return BadRequest(new { message = "Select a valid sales journal date and store range." });
        await using var connection = await LegacySalesJournals.ConnectAsync(HttpContext, cancellationToken);
        using var table = await LegacySalesJournals.ReadAsync(connection, scope, filters, cancellationToken);
        return Ok(table.Rows.Cast<System.Data.DataRow>().Select(row => table.Columns.Cast<System.Data.DataColumn>()
            .ToDictionary(column => column.ColumnName, column => row.IsNull(column) ? null : row[column])).ToList());
    }

    [HttpGet("sales-journals/settings")]
    [CompanyOperation("GET", "ERPReportsCustomers")]
    public async Task<IActionResult> SalesJournalSettings(CancellationToken cancellationToken)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { } scope || !LegacySalesJournals.CanOpen(scope))
            return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();

        await using var connection = await LegacySalesJournals.ConnectAsync(HttpContext, cancellationToken);
        await using var command = new MySqlCommand("""
            SELECT date_from, date_to FROM tblreportsettings
            WHERE report_name = 'sales_journalr' AND `user` = @User
              AND date_from > '0001-01-01' AND date_to >= date_from AND date_to < '9999-12-31'
            ORDER BY ID DESC LIMIT 1
            """, connection);
        command.Parameters.AddWithValue("@User", scope.ErpUser.ToString(System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            return await reader.ReadAsync(cancellationToken)
                ? Ok(new { dateFrom = DateOnly.FromDateTime(reader.GetDateTime(0)), dateTo = DateOnly.FromDateTime(reader.GetDateTime(1)) })
                : NoContent();
        }
        catch (MySqlException ex) when (ex.Number is 1146 or 1054)
        {
            // Older company schemas may lack optional legacy report settings.
            return NoContent();
        }
    }

    [HttpGet("stock-on-hand-by-item")]
    [CompanyOperation("GET", "ERPReportsInventory", "itemFrom", "itemTo", "storeFrom", "storeTo", "excludeZero")]
    public async Task<IActionResult> StockOnHandByItem(string itemFrom, string itemTo, string storeFrom, string storeTo,
        bool excludeZero, CancellationToken cancellationToken)
    {
        if (ResolveReportScope("ERPReportsInventory", storeFrom, storeTo) is not { } scope) return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();
        if (string.IsNullOrWhiteSpace(itemFrom) || string.IsNullOrWhiteSpace(itemTo) ||
            itemFrom.Length > 100 || itemTo.Length > 100 || string.CompareOrdinal(storeFrom, storeTo) > 0)
            return BadRequest(new { message = "Select a valid item and store range." });
        return Ok(await ReadLegacyRowsAsync(scope, """
            SELECT ItemCode, Description, UnitSize, QuantityOnHand, QuantityPO, QuantitySalesOrder,
                   QuantityUnposted, Balance, store_code, store_name, category_main, category_name, barcode, blocked
            FROM view_stock_on_hand_detailed
            WHERE (@ExcludeZero = 0 OR QuantityOnHand <> 0)
              AND ItemCode BETWEEN @ItemFrom AND @ItemTo AND store_code BETWEEN @StoreFrom AND @StoreTo
            """, "store_code", cancellationToken, ("@ExcludeZero", excludeZero),
            ("@ItemFrom", itemFrom.Trim()), ("@ItemTo", itemTo.Trim()), ("@StoreFrom", storeFrom), ("@StoreTo", storeTo)));
    }

    private CompanyScope? ResolveReportScope(string permission, string storeFrom, string storeTo)
    {
        var scope = CompanyAssignedStores.Resolve(HttpContext);
        return scope is not null && scope.Permissions.TryGetValue("ERPReports", out var reports) && reports == 1 &&
            scope.Permissions.TryGetValue(permission, out var allowed) && allowed == 1 &&
            CompanyAssignedStores.Allows(scope, storeFrom) && CompanyAssignedStores.Allows(scope, storeTo) ? scope : null;
    }

    private async Task<List<Dictionary<string, object?>>> ReadLegacyRowsAsync(CompanyScope scope, string sql,
        string storeColumn, CancellationToken cancellationToken, params (string Name, object Value)[] parameters)
    {
        await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
            () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
        await using var command = new MySqlCommand(sql + CompanyAssignedStores.Filter(scope, storeColumn), connection);
        foreach (var (name, value) in parameters) command.Parameters.AddWithValue(name, value);
        CompanyAssignedStores.Bind(command, scope);
        var rows = new List<Dictionary<string, object?>>();
        await using var reader = await command.ExecuteReaderAsync(cancellationToken);
        while (await reader.ReadAsync(cancellationToken))
        {
            var row = new Dictionary<string, object?>(StringComparer.Ordinal);
            for (var i = 0; i < reader.FieldCount; i++)
                row.Add(reader.GetName(i), reader.IsDBNull(i) ? null : reader.GetValue(i));
            rows.Add(row);
        }
        return rows;
    }
}
