using MySqlConnector;
namespace LegendSystems.API.Services;
public static class BankFeedAllocationService
{
    public sealed record Rule(string Name, string MatchField, string MatchMode, string MatchText, string Direction, string Gcs, string TargetAccount, string TaxType, int Priority, bool Enabled);
    public static async Task<Dictionary<string, Rule?>> CustomerReferencesAsync(MySqlConnection c, string store, CancellationToken ct)
    {
        var result = new Dictionary<string, Rule?>(StringComparer.OrdinalIgnoreCase);
        await using var cmd = new MySqlCommand(@"SELECT TRIM(bank_payment_reference), Code, Description, Store, COALESCE(Blocked,1)
            FROM tblcustomers WHERE NULLIF(TRIM(bank_payment_reference),'') IS NOT NULL", c);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        while (await reader.ReadAsync(ct))
        {
            var reference = reader.GetString(0);
            Rule? match = null;
            if (reader.GetString(3) == store && reader.GetInt32(4) == 0 && !reader.IsDBNull(1))
                match = new Rule("Customer reference: " + (reader.IsDBNull(2) ? reader.GetString(1) : reader.GetString(2)), "reference", "equals", reference, "credit", "C", reader.GetString(1), "", 0, true);
            if (!result.TryAdd(reference, match)) result[reference] = null;
        }
        return result;
    }
    public static bool Valid(Rule r) => r.Name is { Length: > 0 and <= 100 } && !string.IsNullOrWhiteSpace(r.Name) && r.MatchText is { Length: > 0 and <= 250 } && !string.IsNullOrWhiteSpace(r.MatchText) && r.MatchField is "description" or "reference" && r.MatchMode is "contains" or "equals" or "starts" && r.Direction is "debit" or "credit" or "both" && r.Gcs is "G" or "C" or "S" && r.TargetAccount is { Length: > 0 and <= 45 } && r.TaxType is { Length: > 0 and <= 45 } && r.Priority is >= 0 and <= 10000;
    public static bool Matches(Rule r, string description, string reference, decimal amount)
    {
        if (!r.Enabled || amount == 0 || (r.Direction != "both" && r.Direction != (amount < 0 ? "debit" : "credit"))) return false;
        var value = r.MatchField == "reference" ? reference : description;
        return r.MatchMode switch { "contains" => value.Contains(r.MatchText, StringComparison.OrdinalIgnoreCase), "equals" => value.Equals(r.MatchText, StringComparison.OrdinalIgnoreCase), "starts" => value.StartsWith(r.MatchText, StringComparison.OrdinalIgnoreCase), _ => false };
    }
    public static async Task<bool> TargetValid(MySqlConnection c, Rule r, string store, string bank, CancellationToken ct)
    {
        if (!Valid(r)) return false;
        var sql = r.Gcs switch { "G" => "SELECT COUNT(*) FROM tblledger WHERE Number=@target AND Store=@store AND Number<>@bank", "C" => "SELECT COUNT(*) FROM tblcustomers WHERE Code=@target AND Store=@store AND Blocked=0", "S" => "SELECT COUNT(*) FROM tblsuppliers WHERE Code=@target AND Store=@store AND Blocked=0", _ => throw new InvalidOperationException() };
        await using var cmd = new MySqlCommand(sql, c);
        cmd.Parameters.AddWithValue("@target", r.TargetAccount); cmd.Parameters.AddWithValue("@store", store); cmd.Parameters.AddWithValue("@bank", bank);
        if (Convert.ToInt64(await cmd.ExecuteScalarAsync(ct)) != 1) return false;
        await using var tax = new MySqlCommand("SELECT COUNT(*) FROM tbltaxtypes WHERE tax_code=@tax AND COALESCE(TRIM(tax_description),'')<>''", c);
        tax.Parameters.AddWithValue("@tax", r.TaxType);
        return Convert.ToInt64(await tax.ExecuteScalarAsync(ct)) == 1;
    }
}
