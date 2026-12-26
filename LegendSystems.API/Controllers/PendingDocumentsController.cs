using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using LegendSystems.API.Authentication;
using System.Text.Json;
using MySqlConnector;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/pending-documents")]
    [Authorize]
    public sealed class PendingDocumentsController : ControllerBase
    {
        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;

        private bool CanRead(int type) => Scope is { } scope &&
            scope.Permissions.TryGetValue(type switch
            {
                1 => "ERPTaxinvoice",
                2 => "ERPCreditNote",
                3 => "ERPQuotation",
                4 => "ERPSalesOrder",
                _ => ""
            }, out var allowed) && allowed == 1;

        private Task<MySqlConnection> OpenAsync(CancellationToken ct) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), ct);

        private const string StoreFilter = @" AND store IN (SELECT code FROM JSON_TABLE(@assigned, '$[*]' COLUMNS(code VARCHAR(64) PATH '$')) AS assigned) AND (@storeCode = '' OR store = @storeCode)";

        private void BindStores(MySqlCommand command, string storeCode)
        {
            command.Parameters.AddWithValue("@assigned", JsonSerializer.Serialize(Scope!.Stores));
            command.Parameters.AddWithValue("@storeCode", storeCode);
        }

        // Frontend selection values remain 1, 2, 3 and 4.
        // Current persisted values: Tax Invoice = 210, Credit Note = 220,
        // Quotation = 3, Sales Order = 4.
        // Earlier persisted values are accepted for compatibility with old pending records.
        private static int NormalizeDocumentType(int docType)
        {
            return docType switch
            {
                1 or 100 or 110 or 210 => 1,
                2 or 102 or 120 or 220 => 2,
                3 => 3,
                4 => 4,
                _ => 0
            };
        }

        private static int[] GetAcceptedStoredTypes(int normalizedDocType)
        {
            return normalizedDocType switch
            {
                1 => new[] { 210, 1, 100, 110 }, // Tax Invoice
                2 => new[] { 220, 2, 102, 120 }, // Credit Note
                3 => new[] { 3 },
                4 => new[] { 4 },
                _ => Array.Empty<int>()
            };
        }

        [HttpGet]
        [CompanyOperation("GET", "pending-document-lookup", "docType", "storeCode")]
        public async Task<IActionResult> GetPendingDocuments(
            [FromQuery] int docType,
            CancellationToken cancellationToken, [FromQuery] string? storeCode = null)
        {
            docType = NormalizeDocumentType(docType);

            if (docType == 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "Invalid document type. Tax Invoice accepts 1, 100, 110 or 210; Credit Note accepts 2, 102, 120 or 220; Quotation accepts 3; Sales Order accepts 4."
                });
            }

            if (!CanRead(docType)) return StatusCode(403);
            storeCode = (storeCode ?? "").Trim();
            if (storeCode.Length != 0 && (storeCode.Length != 3 || !System.Linq.Enumerable.Contains(Scope!.Stores, storeCode, StringComparer.Ordinal))) return StatusCode(403);

            try
            {
                await using var connection = await OpenAsync(cancellationToken);

                string where = docType switch
                {
                    1 => "doc_type IN (210, 1, 100, 110) AND import_status = 0",
                    2 => "doc_type IN (220, 2, 102, 120) AND import_status = 0",
                    3 => "doc_type = 3 AND invoice_used = 0",
                    4 => "doc_type = 4 AND import_status = 0",
                    _ => throw new InvalidOperationException()
                };

                string sql = $@"
                    SELECT doc_number AS Number,
                           doc_desc AS Description,
                           sale_date AS SaleDate,
                           sale_time AS SaleTime,
                           total_incl AS TotalAmount,
                           Store
                    FROM tblsalesheader
                    WHERE ({where}) {StoreFilter}
                    ORDER BY sale_date DESC, sale_time DESC, doc_number DESC;";

                var data = new List<object>();

                await using var command = new MySqlCommand(sql, connection);
                BindStores(command, storeCode);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                while (await reader.ReadAsync(cancellationToken))
                {
                    data.Add(new
                    {
                        Number = reader["Number"] == DBNull.Value ? "" : Convert.ToString(reader["Number"]),
                        Description = reader["Description"] == DBNull.Value ? "" : Convert.ToString(reader["Description"]),
                        SaleDate = reader["SaleDate"] == DBNull.Value ? null : reader["SaleDate"],
                        SaleTime = reader["SaleTime"] == DBNull.Value ? null : reader["SaleTime"],
                        TotalAmount = reader["TotalAmount"] == DBNull.Value ? 0m : Convert.ToDecimal(reader["TotalAmount"]),
                        Store = reader["Store"] == DBNull.Value ? "" : Convert.ToString(reader["Store"])
                    });
                }

                return Ok(new
                {
                    success = true,
                    message = "Pending documents loaded.",
                    data
                });
            }
            catch (MySqlException)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "A database error occurred while loading pending documents."
                });
            }
            catch (Exception)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "An unexpected error occurred while loading pending documents."
                });
            }
        }

        [HttpGet("{documentNumber}")]
        [CompanyOperation("GET", "pending-document-lookup", "docType", "storeCode")]
        public async Task<IActionResult> GetPendingDocument(
            string documentNumber,
            [FromQuery] int docType,
            CancellationToken cancellationToken, [FromQuery] string? storeCode = null)
        {
            docType = NormalizeDocumentType(docType);

            if (string.IsNullOrWhiteSpace(documentNumber) || docType == 0)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "A valid document number and type are required. Tax Invoice accepts 1, 100, 110 or 210; Credit Note accepts 2, 102, 120 or 220; Quotation accepts 3; Sales Order accepts 4."
                });
            }

            if (!CanRead(docType)) return StatusCode(403);
            storeCode = (storeCode ?? "").Trim();
            if (storeCode.Length != 0 && (storeCode.Length != 3 || !System.Linq.Enumerable.Contains(Scope!.Stores, storeCode, StringComparer.Ordinal))) return StatusCode(403);

            try
            {
                int[] acceptedTypes = GetAcceptedStoredTypes(docType);

                await using var connection = await OpenAsync(cancellationToken);

                // The list of accepted values comes only from the fixed mapping above.
                // Use parameters for the document number and each doc_type value.
                var typeParameterNames = new List<string>();

                for (int i = 0; i < acceptedTypes.Length; i++)
                {
                    typeParameterNames.Add($"@docType{i}");
                }

                string typeParameters = string.Join(", ", typeParameterNames);

                string headerSql = $@"
                    SELECT doc_number, doc_type, doc_desc, sale_date, sale_time, total_incl,
                           disc_percent, discount, total_tax, customer, sales_code, store,
                           delivery_1, delivery_2, delivery_3, delivery_4, delivery_5,
                           reference_1, weight_total
                    FROM tblsalesheader
                    WHERE doc_number = @number
                      AND doc_type IN ({typeParameters})
                      AND {(docType == 3 ? "invoice_used = 0" : "import_status = 0")}
                      {StoreFilter}
                    LIMIT 2;";

                object? header;
                string selectedStore;
                string selectedType;

                await using (var command = new MySqlCommand(headerSql, connection))
                {
                    BindStores(command, storeCode);
                    command.Parameters.AddWithValue("@number", documentNumber.Trim());

                    for (int i = 0; i < acceptedTypes.Length; i++)
                        command.Parameters.AddWithValue($"@docType{i}", acceptedTypes[i]);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                    if (!await reader.ReadAsync(cancellationToken))
                    {
                        return NotFound(new
                        {
                            success = false,
                            message = "The selected document could not be found."
                        });
                    }

                    var values = new Dictionary<string, object?>();

                    for (int i = 0; i < reader.FieldCount; i++)
                    {
                        values[reader.GetName(i)] = reader.IsDBNull(i)
                            ? null
                            : reader.GetValue(i);
                    }

                    selectedStore = Convert.ToString(reader["store"]) ?? "";
                    selectedType = Convert.ToString(reader["doc_type"]) ?? "";
                    if (await reader.ReadAsync(cancellationToken))
                        return Conflict(new { success = false, message = "Multiple pending documents match. Select the correct store or resolve duplicate document numbers." });
                    header = values;
                }

                const string linesSql = @"
                    SELECT item_code,
                           type AS line_type,
                           description,
                           quantity,
                           excl_price,
                           incl_price,
                           tax,
                           tax_per,
                           cost_price,
                           tax_type,
                           discount_perc,
                           store,
                           unit
                    FROM tblsaleslines
                    WHERE doc_number = @number AND store = @selectedStore AND doc_type = @selectedType
                    ORDER BY ID;";

                var lines = new List<Dictionary<string, object?>>();

                await using (var command = new MySqlCommand(linesSql, connection))
                {
                    command.Parameters.AddWithValue("@selectedStore", selectedStore);
                    command.Parameters.AddWithValue("@selectedType", selectedType);
                    command.Parameters.AddWithValue("@number", documentNumber.Trim());

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);

                    while (await reader.ReadAsync(cancellationToken))
                    {
                        var values = new Dictionary<string, object?>();

                        for (int i = 0; i < reader.FieldCount; i++)
                        {
                            values[reader.GetName(i)] = reader.IsDBNull(i)
                                ? null
                                : reader.GetValue(i);
                        }

                        lines.Add(values);
                    }
                }

                return Ok(new
                {
                    success = true,
                    message = "Pending document loaded.",
                    data = new { header, lines }
                });
            }
            catch (MySqlException)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "A database error occurred while loading the selected document."
                });
            }
            catch (Exception)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "An unexpected error occurred while loading the selected document."
                });
            }
        }
    }
}
