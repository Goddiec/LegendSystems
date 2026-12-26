using LegendSystems.API.Authentication;
using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/sales-reps")]
    [Authorize]
    public sealed class POSSalesRepsController : ControllerBase
    {
        /// <summary>
        /// Returns a paginated list of sales representatives from tblsalesman.
        /// GET: /api/sales-reps?page=1&pageSize=50&search=
        /// </summary>
        [HttpGet]
        [CompanyOperation("GET", "ERPChangeRep", "page", "pageSize", "search")]
        public async Task<IActionResult> GetSalesReps(
            [FromQuery] int page = 1,
            [FromQuery] int pageSize = 50,
            [FromQuery] string search = "",
            CancellationToken cancellationToken = default)
        {
            page = page < 1 ? 1 : page;
            pageSize = pageSize < 1 ? 50 : Math.Min(pageSize, 200);
            search = (search ?? string.Empty).Trim();

            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null ||
                !scope.Permissions.TryGetValue("ERPChangeRep", out var permission) ||
                permission != 1)
            {
                return StatusCode(403, new
                {
                    success = false,
                    message = "Sales representative access denied."
                });
            }

            try
            {
                await using var connection = await CompanyOperationalConnection.OpenAsync(HttpContext,
                    () => throw new InvalidOperationException("A central company session is required."),
                    cancellationToken);

                const string countSql = @"
                    SELECT COUNT(*)
                    FROM tblsalesman
                    WHERE (@search = ''
                        OR Code LIKE CONCAT('%', @search, '%')
                        OR Description LIKE CONCAT('%', @search, '%'));";

                long totalRecords;
                await using (var countCommand = new MySqlCommand(countSql, connection))
                {
                    countCommand.Parameters.AddWithValue("@search", search);
                    var countResult = await countCommand.ExecuteScalarAsync(cancellationToken);
                    totalRecords = Convert.ToInt64(countResult ?? 0);
                }

                var totalPages = totalRecords == 0
                    ? 0
                    : (int)Math.Ceiling(totalRecords / (double)pageSize);

                // Keep the requested page within the current result set.
                if (totalPages > 0 && page > totalPages)
                {
                    page = totalPages;
                }

                var offset = (long)(page - 1) * pageSize;
                const string dataSql = @"
                    SELECT Code, Description
                    FROM tblsalesman
                    WHERE (@search = ''
                        OR Code LIKE CONCAT('%', @search, '%')
                        OR Description LIKE CONCAT('%', @search, '%'))
                    ORDER BY Code, ID
                    LIMIT @pageSize OFFSET @offset;";

                var salesReps = new List<SalesRepDto>();

                await using (var command = new MySqlCommand(dataSql, connection))
                {
                    command.Parameters.AddWithValue("@search", search);
                    command.Parameters.AddWithValue("@pageSize", pageSize);
                    command.Parameters.AddWithValue("@offset", offset);

                    await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        salesReps.Add(new SalesRepDto
                        {
                            Code = reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
                            Description = reader.IsDBNull(1) ? string.Empty : reader.GetString(1)
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    message = "Sales representatives loaded successfully.",
                    data = salesReps,
                    pagination = new
                    {
                        page,
                        pageSize,
                        totalPages,
                        totalRecords
                    }
                });
            }
            catch (OperationCanceledException)
            {
                return StatusCode(499, new
                {
                    success = false,
                    message = "The request was cancelled."
                });
            }
            catch (MySqlException)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "A database error occurred while loading sales representatives."
                });
            }
            catch (Exception)
            {
                return StatusCode(500, new
                {
                    success = false,
                    message = "An unexpected error occurred while loading sales representatives."
                });
            }
        }

        public sealed class SalesRepDto
        {
            public string Code { get; set; } = string.Empty;
            public string Description { get; set; } = string.Empty;
        }
    }
}
