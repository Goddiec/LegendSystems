using LegendSystems.API.Authentication;
using LegendSystems.API.Reports;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

public sealed partial class ReportsController
{
    [HttpGet("sales-by-item/options")]
    [CompanyOperation("GET", "ERPReportsCustomers")]
    public async Task<IActionResult> SalesByItemOptions(CancellationToken cancellationToken)
    {
        if (CompanyAssignedStores.Resolve(HttpContext) is not { } scope || !LegacySalesByItem.CanOpen(scope))
            return Forbid();
        if (!await CompanyLicensingPolicy.CheckAsync(HttpContext, scope)) return new EmptyResult();

        await using var db = await LegacySalesByItem.ConnectAsync(HttpContext, cancellationToken);
        var categories = await Names("SELECT DISTINCT description FROM tblinventorycategory WHERE TRIM(description) <> '' ORDER BY description");
        var customerCategories = await Names("SELECT DISTINCT cust_cat_description FROM tblcustomercategories WHERE TRIM(cust_cat_description) <> '' ORDER BY cust_cat_description");
        DateOnly? dateFrom = null, dateTo = null;
        await using var settings = new MySqlCommand("""
            SELECT date_from, date_to FROM tblreportsettings
            WHERE report_name = 'sales_by_itemvx' AND `user` = @User
              AND date_from > '0001-01-01' AND date_to >= date_from AND date_to < '9999-12-31'
            ORDER BY ID DESC LIMIT 1
            """, db);
        settings.Parameters.AddWithValue("@User", scope.ErpUser.ToString(System.Globalization.CultureInfo.InvariantCulture));
        try
        {
            await using var reader = await settings.ExecuteReaderAsync(cancellationToken);
            if (await reader.ReadAsync(cancellationToken))
            {
                dateFrom = DateOnly.FromDateTime(reader.GetDateTime(0));
                dateTo = DateOnly.FromDateTime(reader.GetDateTime(1));
            }
        }
        catch (MySqlException error) when (error.Number is 1054 or 1146)
        {
            // Legacy saved criteria are optional.
        }
        return Ok(new { categories, customerCategories, dateFrom, dateTo });

        async Task<List<string>> Names(string sql)
        {
            await using var command = new MySqlCommand(sql, db);
            await using var reader = await command.ExecuteReaderAsync(cancellationToken);
            var names = new List<string>();
            while (await reader.ReadAsync(cancellationToken)) names.Add(reader.GetString(0));
            return names;
        }
    }
}
