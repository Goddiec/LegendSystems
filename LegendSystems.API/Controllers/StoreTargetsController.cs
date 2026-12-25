using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/storetargets")]
    [Authorize]
    public sealed class StoreTargetsController : ControllerBase
    {
        private readonly ILogger<StoreTargetsController> _logger;

        public StoreTargetsController(
            ILogger<StoreTargetsController> logger)
        {
            _logger = logger;
        }

        public sealed class StoreTargetDto
        {
            public string StoreCode { get; set; } = string.Empty;
            public string StoreName { get; set; } = string.Empty;
            public decimal[] PeriodTargets { get; set; } = new decimal[13];
            public decimal[] FutureTargets { get; set; } = new decimal[13];
            public bool HasTargetRecord { get; set; }
        }

        public sealed class SaveStoreTargetsRequest
        {
            public string StoreCode { get; set; } = string.Empty;
            public decimal[] PeriodTargets { get; set; } = Array.Empty<decimal>();
            public decimal[] FutureTargets { get; set; } = Array.Empty<decimal>();
        }

        // GET: api/storetargets
        // Returns assigned active stores and its current/future target allocations.
        [HttpGet]
        [CompanyOperation("GET", "ERPEditStore")]
        public async Task<IActionResult> GetStoreTargets(CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue("ERPEditStore", out var permission) || permission != 1)
                return StatusCode(403, new { success = false, message = "Store target access is not authorized." });

            string sql = @"
                SELECT
                    s.code AS StoreCode,
                    IFNULL(NULLIF(TRIM(s.alias), ''), TRIM(s.description)) AS StoreName,
                    t.ID AS TargetID,
                    t.period_01, t.period_02, t.period_03, t.period_04, t.period_05,
                    t.period_06, t.period_07, t.period_08, t.period_09, t.period_10,
                    t.period_11, t.period_12, t.period_13,
                    t.next_period_01, t.next_period_02, t.next_period_03, t.next_period_04,
                    t.next_period_05, t.next_period_06, t.next_period_07, t.next_period_08,
                    t.next_period_09, t.next_period_10, t.next_period_11, t.next_period_12,
                    t.next_period_13
                FROM tblmultistore s
                LEFT JOIN tblstorerevenuetargets t
                    ON TRIM(t.code) = TRIM(s.code)
                WHERE COALESCE(TRIM(s.description), '') <> ''
                  AND COALESCE(s.disabled, 0) = 0
                " + CompanyAssignedStores.Filter(scope, "TRIM(s.code)") + " ORDER BY s.code, t.ID;";

            try
            {
                var stores = new List<StoreTargetDto>();
                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                    () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                CompanyAssignedStores.Bind(command, scope);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    var store = new StoreTargetDto
                    {
                        StoreCode = ReadString(reader, "StoreCode"),
                        StoreName = ReadString(reader, "StoreName"),
                        HasTargetRecord = !reader.IsDBNull(reader.GetOrdinal("TargetID"))
                    };

                    for (var i = 0; i < 13; i++)
                    {
                        var currentColumn = $"period_{i + 1:00}";
                        var futureColumn = $"next_period_{i + 1:00}";
                        store.PeriodTargets[i] = ReadDecimal(reader, currentColumn);
                        store.FutureTargets[i] = ReadDecimal(reader, futureColumn);
                    }

                    // If old data contains duplicate target rows for a store, keep one
                    // row in the UI; the save endpoint rejects duplicate target records.
                    if (stores.Count == 0 ||
                        !string.Equals(stores[stores.Count - 1].StoreCode, store.StoreCode, StringComparison.OrdinalIgnoreCase))
                    {
                        stores.Add(store);
                    }
                }

                return Ok(new { success = true, data = stores });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to load store revenue targets.");
                return StatusCode(500, new { success = false, message = "Unable to load store targets. Check the API log for details." });
            }
        }

        // POST: api/storetargets/save
        // Updates the existing target row for the store or creates one if it does not exist.
        [HttpPost("save")]
        [CompanyOperation("POST", "ERPEditStore", MaxBodyBytes = 65536)]
        public async Task<IActionResult> SaveStoreTargets(
            [FromBody] SaveStoreTargetsRequest request,
            CancellationToken cancellationToken)
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue("ERPEditStore", out var permission) || permission != 1)
                return StatusCode(403, new { success = false, message = "Store target access is not authorized." });

            if (!scope.ErpAdministrator)
                return StatusCode(403, new { success = false, message = "Administrator access is required to modify targets." });

            if (request == null || string.IsNullOrWhiteSpace(request.StoreCode))
                return BadRequest(new { success = false, message = "Store code is required." });

            if (request.StoreCode.Trim().Length > 4)
                return BadRequest(new { success = false, message = "Store code cannot exceed 4 characters." });

            if (request.PeriodTargets == null || request.PeriodTargets.Length != 13 ||
                request.FutureTargets == null || request.FutureTargets.Length != 13)
                return BadRequest(new { success = false, message = "Exactly 13 current and 13 future target values are required." });

            foreach (var value in request.PeriodTargets)
                if (value < 0m) return BadRequest(new { success = false, message = "Target amounts cannot be negative." });
            foreach (var value in request.FutureTargets)
                if (value < 0m) return BadRequest(new { success = false, message = "Target amounts cannot be negative." });

            var storeCode = request.StoreCode.Trim();
            if (!CompanyAssignedStores.Allows(scope, storeCode))
                return StatusCode(403, new { success = false, message = "Store access is not authorized." });

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                    () => throw new InvalidOperationException("A central company session is required."), cancellationToken);
                await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

                // Confirm the store exists before writing target data.
                const string storeSql = @"SELECT code FROM tblmultistore WHERE TRIM(code) = @code AND COALESCE(disabled, 0) = 0 LIMIT 2 FOR UPDATE;";
                await using (var storeCommand = new MySqlCommand(storeSql, connection, transaction))
                {
                    storeCommand.Parameters.AddWithValue("@code", storeCode);
                    var foundStore = await storeCommand.ExecuteScalarAsync(cancellationToken);
                    if (foundStore == null || foundStore == DBNull.Value)
                    {
                        await transaction.RollbackAsync(cancellationToken);
                        return NotFound(new { success = false, message = "The selected store does not exist in tblmultistore." });
                    }
                }

                int? targetId = null;
                const string findSql = @"
                    SELECT ID
                    FROM tblstorerevenuetargets
                    WHERE TRIM(code) = @code
                    ORDER BY ID
                    LIMIT 2
                    FOR UPDATE;";
                await using (var findCommand = new MySqlCommand(findSql, connection, transaction))
                {
                    findCommand.Parameters.AddWithValue("@code", storeCode);
                    await using var reader = await findCommand.ExecuteReaderAsync(cancellationToken);
                    if (await reader.ReadAsync(cancellationToken))
                        targetId = reader.GetInt32(0);
                    if (await reader.ReadAsync(cancellationToken))
                        return Conflict(new { success = false, message = "Duplicate target records must be resolved before saving." });
                }

                var assignments = new List<string>();
                for (var i = 1; i <= 13; i++)
                {
                    assignments.Add($"period_{i:00} = @p{i:00}");
                    assignments.Add($"next_period_{i:00} = @n{i:00}");
                }

                string sql;
                if (targetId.HasValue)
                {
                    sql = $"UPDATE tblstorerevenuetargets SET {string.Join(", ", assignments)} WHERE ID = @id AND TRIM(code) = @code;";
                }
                else
                {
                    var columns = new List<string> { "code" };
                    var parameters = new List<string> { "@code" };
                    for (var i = 1; i <= 13; i++)
                    {
                        columns.Add($"period_{i:00}");
                        parameters.Add($"@p{i:00}");
                    }
                    for (var i = 1; i <= 13; i++)
                    {
                        columns.Add($"next_period_{i:00}");
                        parameters.Add($"@n{i:00}");
                    }
                    sql = $"INSERT INTO tblstorerevenuetargets ({string.Join(", ", columns)}) VALUES ({string.Join(", ", parameters)});";
                }

                await using (var saveCommand = new MySqlCommand(sql, connection, transaction))
                {
                    saveCommand.Parameters.AddWithValue("@code", storeCode);
                    if (targetId.HasValue)
                        saveCommand.Parameters.AddWithValue("@id", targetId.Value);

                    for (var i = 0; i < 13; i++)
                    {
                        saveCommand.Parameters.AddWithValue($"@p{i + 1:00}", request.PeriodTargets[i]);
                        saveCommand.Parameters.AddWithValue($"@n{i + 1:00}", request.FutureTargets[i]);
                    }

                    await saveCommand.ExecuteNonQueryAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return Ok(new
                {
                    success = true,
                    action = targetId.HasValue ? "updated" : "created",
                    message = targetId.HasValue ? "Store targets updated successfully." : "Store target record created successfully.",
                    storeCode
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Unable to save revenue targets for store {StoreCode}.", storeCode);
                return StatusCode(500, new { success = false, message = "Unable to save store targets. Check the API log for details." });
            }
        }

        private static string ReadString(MySqlDataReader reader, string column)
        {
            var ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? string.Empty : Convert.ToString(reader.GetValue(ordinal)) ?? string.Empty;
        }

        private static decimal ReadDecimal(MySqlDataReader reader, string column)
        {
            var ordinal = reader.GetOrdinal(column);
            return reader.IsDBNull(ordinal) ? 0m : Convert.ToDecimal(reader.GetValue(ordinal));
        }


    }
}
