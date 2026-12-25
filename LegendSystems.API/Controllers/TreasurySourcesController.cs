using System.Data;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;
using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.AspNetCore.Mvc;
using Microsoft.Extensions.Caching.Memory;
using MySqlConnector;

namespace LegendSystems.API.Controllers;

/// <summary>
/// Treasury source registry belongs to the currently authenticated company database.
/// Every database is connected using its individually saved, encrypted credentials.
/// Consolidated is an explicit role; its records are never included in branch totals.
/// No branch is discovered from a hard-coded list, and no branch password is returned to the browser.
/// </summary>
[ApiController]
[Authorize]
[Route("api/treasury")]
public sealed class TreasurySourcesController : ControllerBase
{
    // Treasury source setup does not depend on ERPFinancialDash.
    // All operations require an authenticated, validated company session.
    private readonly IDataProtector _protector;
    private readonly IHttpClientFactory _httpFactory;
    private readonly IMemoryCache _cache;
    private readonly IConfiguration _configuration;
    private readonly ILogger<TreasurySourcesController> _logger;

    public TreasurySourcesController(IDataProtectionProvider protection, IHttpClientFactory httpFactory,
        IMemoryCache cache, IConfiguration configuration, ILogger<TreasurySourcesController> logger)
    {
        _protector = protection.CreateProtector("IQora.Treasury.SourcePasswords.v1");
        _httpFactory = httpFactory;
        _cache = cache;
        _configuration = configuration;
        _logger = logger;
    }

    private bool CanView() =>
        HttpContext.Items[OperationalCompanySessions.ScopeItem] is CompanyScope;

    // Only company ERP administrators may save or change connection credentials.
    private bool CanManage() =>
        HttpContext.Items[OperationalCompanySessions.ScopeItem] is CompanyScope scope &&
        (scope.ErpAdministrator ||
         (scope.Permissions.TryGetValue("ERPParameters", out var permitted) && permitted == 1));
    private Task<MySqlConnection> OpenRegistry(CancellationToken ct) =>
        CompanyOperationalConnection.OpenAsync(HttpContext,
            () => throw new InvalidOperationException("A validated company session is required."), ct);

    public sealed class SourceInput
    {
        public long? Id { get; set; }
        public string DisplayName { get; set; } = "";
        public string Server { get; set; } = "";
        public int Port { get; set; } = 3306;
        public string Database { get; set; } = "";
        public string Username { get; set; } = "";
        public string? Password { get; set; }
        public bool UseTls { get; set; } = true;
        public bool Active { get; set; }
        public string Role { get; set; } = "Branch";
    }

    private sealed record Source(long Id, string Name, string Server, int Port, string Database,
        string Username, string PasswordCipher, bool UseTls, bool Active, string Role);

    private static bool ValidName(string value, int max) => !string.IsNullOrWhiteSpace(value) && value.Length <= max &&
        Regex.IsMatch(value, @"^[\w.\-]+$", RegexOptions.CultureInvariant);

    private static async Task<List<Source>> LoadSources(MySqlConnection db, CancellationToken ct)
    {
        await using var cmd = new MySqlCommand("""
            SELECT id, display_name, db_server, db_port, db_name, db_user, password_ciphertext, use_tls, is_active, source_role
              FROM tbltreasurysources ORDER BY display_name,id
            """, db);
        await using var reader = await cmd.ExecuteReaderAsync(ct);
        var result = new List<Source>();
        while (await reader.ReadAsync(ct))
            result.Add(new Source(reader.GetInt64(0), reader.GetString(1), reader.GetString(2),
                reader.GetInt32(3), reader.GetString(4), reader.GetString(5), reader.GetString(6),
                reader.GetBoolean(7), reader.GetBoolean(8), reader.GetString(9)));
        return result;
    }

    private static object Safe(Source s) => new {
        id=s.Id, displayName=s.Name, server=s.Server, port=s.Port, database=s.Database,
        username=s.Username, useTls=s.UseTls, active=s.Active, role=s.Role, hasPassword=!string.IsNullOrEmpty(s.PasswordCipher)
    };

    private MySqlConnection CreateSourceConnection(Source source)
    {
        var password = _protector.Unprotect(source.PasswordCipher);
        var cs = new MySqlConnectionStringBuilder {
            Server=source.Server, Port=(uint)source.Port, Database=source.Database,
            UserID=source.Username, Password=password,
            SslMode=source.UseTls ? MySqlSslMode.Required : MySqlSslMode.Preferred,
            ConnectionTimeout=8, DefaultCommandTimeout=20,
            Pooling=true, MaximumPoolSize=3,
            AllowLoadLocalInfile=false
        };
        return new MySqlConnection(cs.ConnectionString);
    }

    [HttpGet("sources")]
    [CompanyOperation("GET", "company-parameters-read")]
    public async Task<IActionResult> GetSources(CancellationToken ct)
    {
        if (!CanView()) return Forbid();
        try {
            await using var db = await OpenRegistry(ct);
            return Ok(new { success=true, data=(await LoadSources(db,ct)).Select(Safe) });
        } catch (MySqlException ex) when (ex.Number==1146) {
            return Conflict(new { success=false, message="Run 01_treasury_sources.sql in this company's database first." });
        }
    }

    [HttpPost("sources")]
    [CompanyOperation("POST", "company-parameters-read", MaxBodyBytes = 8192)]
    public async Task<IActionResult> Save([FromBody] SourceInput input, CancellationToken ct)
    {
        if (!CanManage()) return Forbid();
        if (input.Role is not ("Branch" or "Consolidated") ||
            string.IsNullOrWhiteSpace(input.DisplayName) || input.DisplayName.Length>150 ||
            !ValidName(input.Server,255) || !ValidName(input.Database,64) ||
            !ValidName(input.Username,128) || input.Port is <1 or >65535 ||
            (input.Password?.Length ?? 0)>1024 || (input.Id is null && string.IsNullOrEmpty(input.Password)))
            return BadRequest(new { success=false, message="Enter a valid display name, host, database, username, port and password." });
        try {
            await using var db = await OpenRegistry(ct);
            // At most one configured consolidated source per company. Avoid mixing
            // consolidated totals with branch totals or counting them twice.
            if (input.Role == "Consolidated")
            {
                await using var exists = new MySqlCommand("SELECT COUNT(*) FROM tbltreasurysources WHERE source_role='Consolidated' AND id<>@id", db);
                exists.Parameters.AddWithValue("@id", input.Id ?? 0);
                if (Convert.ToInt32(await exists.ExecuteScalarAsync(ct)) > 0)
                    return Conflict(new { success=false, message="A consolidated Treasury source already exists. Edit the existing source instead." });
            }
            string cipher;
            if (!string.IsNullOrWhiteSpace(input.Password)) cipher=_protector.Protect(input.Password);
            else {
                await using var prev = new MySqlCommand("SELECT password_ciphertext FROM tbltreasurysources WHERE id=@id",db);
                prev.Parameters.AddWithValue("@id",input.Id);
                cipher=Convert.ToString(await prev.ExecuteScalarAsync(ct)) ?? "";
                if (cipher.Length==0) return NotFound(new {success=false,message="Source not found."});
            }
            await using var cmd = new MySqlCommand(input.Id.HasValue ? """
                UPDATE tbltreasurysources SET display_name=@name,db_server=@host,db_port=@port,
                    db_name=@database,db_user=@user,password_ciphertext=@password,use_tls=@tls,is_active=@active,source_role=@role
                WHERE id=@id
                """ : """
                INSERT INTO tbltreasurysources(display_name,db_server,db_port,db_name,db_user,password_ciphertext,use_tls,is_active,source_role)
                VALUES(@name,@host,@port,@database,@user,@password,@tls,@active,@role)
                """, db);
            cmd.Parameters.AddWithValue("@name",input.DisplayName.Trim());
            cmd.Parameters.AddWithValue("@host",input.Server.Trim());
            cmd.Parameters.AddWithValue("@port",input.Port);
            cmd.Parameters.AddWithValue("@database",input.Database.Trim());
            cmd.Parameters.AddWithValue("@user",input.Username.Trim());
            cmd.Parameters.AddWithValue("@password",cipher);
            cmd.Parameters.AddWithValue("@tls",input.UseTls);
            cmd.Parameters.AddWithValue("@active",input.Active);
            cmd.Parameters.AddWithValue("@role",input.Role);
            cmd.Parameters.AddWithValue("@id",input.Id ?? 0);
            var count=await cmd.ExecuteNonQueryAsync(ct);
            if (count==0) return NotFound(new {success=false,message="Source not found."});
            return Ok(new {success=true,message="Treasury source saved.",id=input.Id ?? cmd.LastInsertedId});
        } catch (MySqlException ex) when (ex.Number==1062) {
            return Conflict(new { success=false, message="This server, port and database have already been added." });
        }
    }

    [HttpPut("sources/{id:long}/active")]
    [CompanyOperation("PUT", "company-parameters-read", MaxBodyBytes = 1024)]
    public async Task<IActionResult> SetActive(long id, [FromBody] ActiveRequest request, CancellationToken ct)
    {
        if (!CanManage()) return Forbid();
        await using var db=await OpenRegistry(ct);
        await using var cmd=new MySqlCommand("UPDATE tbltreasurysources SET is_active=@active WHERE id=@id",db);
        cmd.Parameters.AddWithValue("@active",request.Active);cmd.Parameters.AddWithValue("@id",id);
        if (await cmd.ExecuteNonQueryAsync(ct)==0) return NotFound(new {success=false,message="Source not found or unchanged."});
        return Ok(new {success=true});
    }
    public sealed class ActiveRequest { public bool Active {get;set;} }

    [HttpPost("sources/{id:long}/test")]
    [CompanyOperation("POST", "company-parameters-read", MaxBodyBytes = 1024)]
    public async Task<IActionResult> Test(long id, CancellationToken ct)
    {
        if (!CanManage()) return Forbid();
        await using var registry=await OpenRegistry(ct);
        var s=(await LoadSources(registry,ct)).FirstOrDefault(x=>x.Id==id);
        if (s==null) return NotFound(new {success=false,message="Source not found."});
        try {
            await using var db=CreateSourceConnection(s);
            await db.OpenAsync(ct);
            await using var cmd=new MySqlCommand(s.Role=="Consolidated" ? "SELECT DATABASE()" : "SELECT COUNT(*) FROM tblmultistore", db);
            var value=await cmd.ExecuteScalarAsync(ct);
            return Ok(new {success=true,message="Connection successful.",database=s.Database,role=s.Role,detail=Convert.ToString(value,CultureInfo.InvariantCulture)});
        } catch (Exception e) when(e is MySqlException or InvalidOperationException or System.Security.Cryptography.CryptographicException) {
            _logger.LogWarning(e,"Treasury source connection failed for source {SourceId}",id);
            return BadRequest(new {success=false,message="Connection failed. Check host, credentials, TLS, firewall and tblmultistore access."});
        }
    }

    /// <summary>
    /// Returns the configured consolidated connection and tests database reachability.
    /// Does not fabricate or duplicate branch financial calculations.
    /// </summary>
    [HttpGet("consolidated-status")]
    [CompanyOperation("GET", "company-parameters-read")]
    public async Task<IActionResult> ConsolidatedStatus(CancellationToken ct)
    {
        if (!CanView()) return Forbid();
        await using var registry = await OpenRegistry(ct);
        var source = (await LoadSources(registry, ct)).FirstOrDefault(x => x.Role == "Consolidated");
        if (source is null)
            return Ok(new { success=true, data=new { configured=false, active=false, connected=false, message="No consolidated Treasury database configured." } });
        if (!source.Active)
            return Ok(new { success=true, data=new { configured=true, active=false, connected=false, database=source.Database, message="Consolidated Treasury source is inactive." } });
        try
        {
            await using var db = CreateSourceConnection(source);
            await db.OpenAsync(ct);
            await using var command = new MySqlCommand("SELECT DATABASE()", db);
            var resolved = Convert.ToString(await command.ExecuteScalarAsync(ct));
            if (!string.Equals(resolved, source.Database, StringComparison.OrdinalIgnoreCase))
                throw new InvalidOperationException("Unexpected consolidated database.");
            return Ok(new { success=true, data=new { configured=true, active=true, connected=true, database=source.Database, displayName=source.Name, message="Consolidated connection verified. Historical Treasury metrics require their original query services." } });
        }
        catch (Exception ex) when (ex is MySqlException or InvalidOperationException or System.Security.Cryptography.CryptographicException)
        {
            _logger.LogWarning(ex, "Consolidated Treasury database connection test failed for source {Id}", source.Id);
            return Ok(new { success=true, data=new { configured=true, active=true, connected=false, database=source.Database, message="Consolidated database connection failed. Check credentials, TLS and firewall." } });
        }
    }

    /// <summary>Convert one source currency into the selected reporting currency.</summary>
    private async Task<(decimal Rate, DateTime? AsOf)> GetRate(string from, string to, CancellationToken ct)
    {
        from=from.ToUpperInvariant(); to=to.ToUpperInvariant();
        if (from==to) return (1m,null);
        if (!Regex.IsMatch(from,"^[A-Z]{3}$")|| !Regex.IsMatch(to,"^[A-Z]{3}$"))
            throw new InvalidOperationException("Invalid source or reporting currency.");
        var key="iqora-treasury-fx:"+from+":"+to;
        if(_cache.TryGetValue<(decimal Rate,DateTime? AsOf)>(key,out var cached))return cached;
        var apiKey=_configuration["TreasuryFx:ApiKey"];
        if(string.IsNullOrWhiteSpace(apiKey)) throw new InvalidOperationException("TreasuryFx:ApiKey is not configured on the server.");
        using var c=_httpFactory.CreateClient("IqoraTreasuryFx");
        using var response=await c.GetAsync($"https://v6.exchangerate-api.com/v6/{Uri.EscapeDataString(apiKey)}/latest/{from}",ct);
        response.EnsureSuccessStatusCode();
        using var json=JsonDocument.Parse(await response.Content.ReadAsStringAsync(ct));
        if(!json.RootElement.TryGetProperty("result",out var status) || status.GetString()!="success" ||
            !json.RootElement.TryGetProperty("conversion_rates",out var rates) ||
            !rates.TryGetProperty(to,out var number) || !number.TryGetDecimal(out var rate) || rate<=0)
            throw new InvalidOperationException($"No valid {from}/{to} exchange rate from provider.");
        DateTime? date=null;
        if(json.RootElement.TryGetProperty("time_last_update_utc",out var d) && DateTime.TryParse(d.GetString(),CultureInfo.InvariantCulture,DateTimeStyles.AssumeUniversal,out var parsed))date=parsed;
        var result=(rate,date);
        _cache.Set(key,result,TimeSpan.FromMinutes(10));
        return result;
    }

    private sealed class BalanceRow
    {
        public string Country="";
        public string Currency="";
        public decimal Cash,Receivable,FixedCost,Stock;
        public decimal Rate;
        public DateTime? RateAsOf;
    }

    private static async Task<List<BalanceRow>> ReadSource(MySqlConnection db,CancellationToken ct)
    {
        // Aggregate ledger BALANCES per store first to avoid multiplying by joining inventory rows.
        // The categories are legacy Treasury categories: B60 cash, B55 receivable, I25 fixed cost.
        const string ledgerSql="""
            SELECT COALESCE(NULLIF(TRIM(s.country),''),'Unknown') AS country,
                   UPPER(COALESCE(NULLIF(TRIM(s.BaseCurrency),''),'')) AS currency,
                   SUM(CASE WHEN l.Category='B60' THEN (
                     COALESCE(l.Balance,0) + COALESCE(l.BalanceThis01,0) + COALESCE(l.BalanceThis02,0)
                     + COALESCE(l.BalanceThis03,0) + COALESCE(l.BalanceThis04,0) + COALESCE(l.BalanceThis05,0)
                     + COALESCE(l.BalanceThis06,0) + COALESCE(l.BalanceThis07,0) + COALESCE(l.BalanceThis08,0)
                     + COALESCE(l.BalanceThis09,0) + COALESCE(l.BalanceThis10,0) + COALESCE(l.BalanceThis11,0)
                     + COALESCE(l.BalanceThis12,0) + COALESCE(l.BalanceThis13,0)) ELSE 0 END) AS Cash,
                   SUM(CASE WHEN l.Category='B55' THEN (
                     COALESCE(l.Balance,0) + COALESCE(l.BalanceThis01,0) + COALESCE(l.BalanceThis02,0)
                     + COALESCE(l.BalanceThis03,0) + COALESCE(l.BalanceThis04,0) + COALESCE(l.BalanceThis05,0)
                     + COALESCE(l.BalanceThis06,0) + COALESCE(l.BalanceThis07,0) + COALESCE(l.BalanceThis08,0)
                     + COALESCE(l.BalanceThis09,0) + COALESCE(l.BalanceThis10,0) + COALESCE(l.BalanceThis11,0)
                     + COALESCE(l.BalanceThis12,0) + COALESCE(l.BalanceThis13,0)) ELSE 0 END) AS Receivable,
                   SUM(CASE WHEN l.Category='I25' THEN (
                     COALESCE(l.BalanceThis01,0) + COALESCE(l.BalanceThis02,0)
                     + COALESCE(l.BalanceThis03,0) + COALESCE(l.BalanceThis04,0) + COALESCE(l.BalanceThis05,0)
                     + COALESCE(l.BalanceThis06,0) + COALESCE(l.BalanceThis07,0) + COALESCE(l.BalanceThis08,0)
                     + COALESCE(l.BalanceThis09,0) + COALESCE(l.BalanceThis10,0) + COALESCE(l.BalanceThis11,0)
                     + COALESCE(l.BalanceThis12,0) + COALESCE(l.BalanceThis13,0)) ELSE 0 END) AS FixedCost
            FROM tblledger l INNER JOIN tblmultistore s ON s.code=l.Store
            WHERE l.Category IN ('B60','B55','I25')
            GROUP BY country,currency
            """;
        var rows=new Dictionary<string,BalanceRow>(StringComparer.OrdinalIgnoreCase);
        await using(var cmd=new MySqlCommand(ledgerSql,db))
        await using(var reader=await cmd.ExecuteReaderAsync(ct))
        while(await reader.ReadAsync(ct)){
            var r=new BalanceRow {Country=reader.GetString(0),Currency=reader.GetString(1),
                Cash=reader.IsDBNull(2)?0:reader.GetDecimal(2),
                Receivable=reader.IsDBNull(3)?0:reader.GetDecimal(3),
                FixedCost=reader.IsDBNull(4)?0:reader.GetDecimal(4)};
            rows[r.Country+"|"+r.Currency]=r;
        }
        // Approximate stock valuation at the latest recorded cost. This is not the historical landed-cost report.
        const string stockSql="""
            SELECT COALESCE(NULLIF(TRIM(s.country),''),'Unknown') AS country,
                   UPPER(COALESCE(NULLIF(TRIM(s.BaseCurrency),''),'')) AS currency,
                   SUM((COALESCE(m.opening_qty,0)
                      + COALESCE(m.qty_buy_last,0) + COALESCE(m.qty_adjust_last,0) - COALESCE(m.qty_sell_last,0)
                      + COALESCE(m.qty_buy_this_01,0) + COALESCE(m.qty_buy_this_02,0)
                      + COALESCE(m.qty_buy_this_03,0) + COALESCE(m.qty_buy_this_04,0)
                      + COALESCE(m.qty_buy_this_05,0) + COALESCE(m.qty_buy_this_06,0)
                      + COALESCE(m.qty_buy_this_07,0) + COALESCE(m.qty_buy_this_08,0)
                      + COALESCE(m.qty_buy_this_09,0) + COALESCE(m.qty_buy_this_10,0)
                      + COALESCE(m.qty_buy_this_11,0) + COALESCE(m.qty_buy_this_12,0) + COALESCE(m.qty_buy_this_13,0)
                      + COALESCE(m.qty_adjust_this_01,0) + COALESCE(m.qty_adjust_this_02,0)
                      + COALESCE(m.qty_adjust_this_03,0) + COALESCE(m.qty_adjust_this_04,0)
                      + COALESCE(m.qty_adjust_this_05,0) + COALESCE(m.qty_adjust_this_06,0)
                      + COALESCE(m.qty_adjust_this_07,0) + COALESCE(m.qty_adjust_this_08,0)
                      + COALESCE(m.qty_adjust_this_09,0) + COALESCE(m.qty_adjust_this_10,0)
                      + COALESCE(m.qty_adjust_this_11,0) + COALESCE(m.qty_adjust_this_12,0) + COALESCE(m.qty_adjust_this_13,0)
                      - COALESCE(m.qty_sell_this_01,0) - COALESCE(m.qty_sell_this_02,0)
                      - COALESCE(m.qty_sell_this_03,0) - COALESCE(m.qty_sell_this_04,0)
                      - COALESCE(m.qty_sell_this_05,0) - COALESCE(m.qty_sell_this_06,0)
                      - COALESCE(m.qty_sell_this_07,0) - COALESCE(m.qty_sell_this_08,0)
                      - COALESCE(m.qty_sell_this_09,0) - COALESCE(m.qty_sell_this_10,0)
                      - COALESCE(m.qty_sell_this_11,0) - COALESCE(m.qty_sell_this_12,0) - COALESCE(m.qty_sell_this_13,0))
                      * COALESCE(m.cost_this_13,0)) AS StockValue
            FROM tblmultistoretrn m JOIN tblmultistore s ON s.code=m.store_code
            JOIN tblinventory i ON i.item_code=m.item_code
            WHERE COALESCE(i.physical_item,0)<>0
            GROUP BY country,currency
            """;
        await using(var cmd=new MySqlCommand(stockSql,db))
        await using(var reader=await cmd.ExecuteReaderAsync(ct))
        while(await reader.ReadAsync(ct)){
            var country=reader.GetString(0); var currency=reader.GetString(1);
            var key=country+"|"+currency;
            if(!rows.TryGetValue(key,out var entry)) rows[key]=entry=new BalanceRow{Country=country,Currency=currency};
            entry.Stock=reader.IsDBNull(2)?0:reader.GetDecimal(2);
        }
        return rows.Values.ToList();
    }

    [HttpGet("live-dashboard")]
    [CompanyOperation("GET", "company-parameters-read", "currency")]
    public async Task<IActionResult> Dashboard([FromQuery] string currency="USD",CancellationToken cancellationToken=default)
    {
        if(!CanView())return Forbid();
        currency=currency.Trim().ToUpperInvariant();
        if(!Regex.IsMatch(currency,"^[A-Z]{3}$"))return BadRequest(new{success=false,message="Invalid reporting currency."});
        await using var registry=await OpenRegistry(cancellationToken);
        var sources=(await LoadSources(registry,cancellationToken)).Where(x=>x.Active && x.Role=="Branch").ToList();
        var data=new List<object>();var failures=new List<object>();
        decimal cash=0,receivable=0,stock=0,fixedCost=0;
        foreach(var source in sources){
            try{
                await using var db=CreateSourceConnection(source);
                await db.OpenAsync(cancellationToken);
                var rows=await ReadSource(db,cancellationToken);
                // Ensure ALL currencies are available before adding source rows to totals.
                var converted=new List<object>();
                decimal c=0,r=0,s=0,f=0;
                foreach(var row in rows){
                    if (string.IsNullOrWhiteSpace(row.Currency)) throw new InvalidOperationException("Source store BaseCurrency is not configured.");
                    var (rate,asOf)=await GetRate(row.Currency,currency,cancellationToken);
                    c+=row.Cash*rate;r+=row.Receivable*rate;s+=row.Stock*rate;f+=row.FixedCost*rate;
                    converted.Add(new {sourceId=source.Id,source=source.Name,country=row.Country,
                        baseCurrency=row.Currency,reportCurrency=currency,rate,rateAsOf=asOf,
                        cashLocal=row.Cash,receivableLocal=row.Receivable,stockLocal=row.Stock,fixedCostLocal=row.FixedCost,
                        cash=row.Cash*rate,receivable=row.Receivable*rate,stock=row.Stock*rate,fixedCost=row.FixedCost*rate});
                }
                data.AddRange(converted);cash+=c;receivable+=r;stock+=s;fixedCost+=f;
            }catch(Exception ex)when(ex is MySqlException or HttpRequestException or InvalidOperationException or JsonException or System.Security.Cryptography.CryptographicException or TaskCanceledException){
                _logger.LogWarning(ex,"Treasury source {Id} failed to load",source.Id);
                failures.Add(new{sourceId=source.Id,source=source.Name,message="Source query or FX conversion unavailable."});
            }
        }
        return Ok(new {success=true,data=new{currency,configuredSources=sources.Count,loadedRows=data.Count,
            complete=failures.Count==0 && sources.Count>0,rows=data,errors=failures,
            totals=new{cash,receivable,stock,fixedCost}}});
    }
}
