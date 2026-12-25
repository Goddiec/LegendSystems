using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Filters;
using MySqlConnector;
using System.Data;
using LegendSystems.API.Authentication;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/items")]
    [Authorize]
    public sealed class ReferralController : ControllerBase, IAsyncActionFilter
    {
        private readonly ILogger<ReferralController> _logger;

        public ReferralController(ILogger<ReferralController> logger)
        {
            _logger = logger;
        }

        [NonAction]
        public async Task OnActionExecutionAsync(
            ActionExecutingContext context,
            ActionExecutionDelegate next)
        {
            var scope = CompanyAssignedStores.Resolve(context.HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue("ERPEditItem", out var allowed) || allowed != 1)
            {
                context.Result = new ForbidResult();
                return;
            }
            await next();
        }

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken cancellationToken)
            => CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."),
                cancellationToken);

        /// <summary>
        /// Gets the referral flag and recommended items for a main product.
        /// GET api/items/recommendations/{mainItemCode}
        /// </summary>
        [HttpGet("recommendations/{mainItemCode}")]
        [CompanyOperation("GET", "ERPEditItem")]
        public async Task<IActionResult> GetRecommendations(string mainItemCode, CancellationToken cancellationToken)
        {
            mainItemCode = (mainItemCode ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(mainItemCode))
                return BadRequest(new { success = false, message = "MainItemCode is required." });


            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);

                int referralFlag;
                const string flagSql = @"SELECT COALESCE(referral, 0) FROM tblinventory WHERE item_code = @mainItemCode LIMIT 1;";
                await using (var flagCommand = new MySqlCommand(flagSql, connection))
                {
                    flagCommand.Parameters.AddWithValue("@mainItemCode", mainItemCode);
                    var value = await flagCommand.ExecuteScalarAsync(cancellationToken);
                    if (value == null || value == DBNull.Value)
                        return NotFound(new { success = false, message = "The main product was not found." });
                    referralFlag = Convert.ToInt32(value);
                }

                var recommendations = new List<object>();
                const string itemsSql = @"
                    SELECT a.item_code AS itemCode,
                           COALESCE(i.description_1, '') AS description
                    FROM tblproductattributes a
                    LEFT JOIN tblinventory i ON i.item_code = a.item_code
                    WHERE a.main_item = @mainItemCode
                    ORDER BY a.item_code;";

                await using (var itemsCommand = new MySqlCommand(itemsSql, connection))
                {
                    itemsCommand.Parameters.AddWithValue("@mainItemCode", mainItemCode);
                    await using var reader = await itemsCommand.ExecuteReaderAsync(cancellationToken);
                    while (await reader.ReadAsync(cancellationToken))
                    {
                        recommendations.Add(new
                        {
                            itemCode = Convert.ToString(reader["itemCode"]) ?? string.Empty,
                            description = Convert.ToString(reader["description"]) ?? string.Empty
                        });
                    }
                }

                return Ok(new
                {
                    success = true,
                    mainItemCode,
                    isReferralMainItem = referralFlag == 1,
                    data = recommendations
                });
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Failed to load product recommendations for item {MainItemCode}.", mainItemCode);
                return StatusCode(500, new { success = false, message = "Unable to load product recommendations." });
            }
        }

        /// <summary>
        /// Saves the referral flag and replaces the recommended items.
        /// POST api/items/save-recommendations
        /// </summary>
        [HttpPost("save-recommendations")]
        [CompanyOperation("POST", "ERPEditItem", MaxBodyBytes = 65536)]
        public async Task<IActionResult> SaveRecommendations([FromBody] SaveProductRecommendationsRequestDto request, CancellationToken cancellationToken)
        {
            if (CompanyAssignedStores.Resolve(HttpContext)?.ErpAdministrator != true)
                return Forbid();

            if (request == null)
                return BadRequest(new { success = false, message = "A product recommendations payload is required." });

            var mainItemCode = (request.MainItemCode ?? string.Empty).Trim();
            if (string.IsNullOrWhiteSpace(mainItemCode))
                return BadRequest(new { success = false, message = "MainItemCode is required." });

            var recommendedItemCodes = (request.RecommendedItemCodes ?? new List<string>())
                .Where(code => !string.IsNullOrWhiteSpace(code))
                .Select(code => code.Trim())
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .ToList();

            if (!request.IsReferralMainItem)
                recommendedItemCodes.Clear();

            if (recommendedItemCodes.Any(code => string.Equals(code, mainItemCode, StringComparison.OrdinalIgnoreCase)))
                return BadRequest(new { success = false, message = "The main item cannot be linked to itself." });


            await using var connection = await OpenConnectionAsync(cancellationToken);
            await using var transaction = await connection.BeginTransactionAsync(IsolationLevel.ReadCommitted, cancellationToken);

            try
            {
                // Lock and validate all referenced product master records before replacing links.
                foreach (var code in recommendedItemCodes.Append(mainItemCode).OrderBy(x => x, StringComparer.OrdinalIgnoreCase))
                {
                    await using var check = new MySqlCommand(
                        "SELECT item_code FROM tblinventory WHERE item_code = @code LIMIT 2 FOR UPDATE;",
                        connection, transaction);
                    check.Parameters.AddWithValue("@code", code);
                    await using var reader = await check.ExecuteReaderAsync(cancellationToken);
                    if (!await reader.ReadAsync(cancellationToken))
                        return BadRequest(new { success = false, message = "A referenced product does not exist." });
                    if (await reader.ReadAsync(cancellationToken))
                        return Conflict(new { success = false, message = "A referenced product code is duplicated." });
                }

                const string updateFlagSql = @"UPDATE tblinventory SET referral = @referral WHERE item_code = @mainItemCode;";
                await using (var updateCommand = new MySqlCommand(updateFlagSql, connection, transaction))
                {
                    updateCommand.Parameters.AddWithValue("@referral", request.IsReferralMainItem ? 1 : 0);
                    updateCommand.Parameters.AddWithValue("@mainItemCode", mainItemCode);
                    await updateCommand.ExecuteNonQueryAsync(cancellationToken);
                }

                const string deleteSql = @"DELETE FROM tblproductattributes WHERE main_item = @mainItemCode;";
                await using (var deleteCommand = new MySqlCommand(deleteSql, connection, transaction))
                {
                    deleteCommand.Parameters.AddWithValue("@mainItemCode", mainItemCode);
                    await deleteCommand.ExecuteNonQueryAsync(cancellationToken);
                }

                const string insertSql = @"INSERT INTO tblproductattributes (main_item, item_code) VALUES (@mainItemCode, @itemCode);";
                foreach (var itemCode in recommendedItemCodes)
                {
                    await using var insertCommand = new MySqlCommand(insertSql, connection, transaction);
                    insertCommand.Parameters.AddWithValue("@mainItemCode", mainItemCode);
                    insertCommand.Parameters.AddWithValue("@itemCode", itemCode);
                    await insertCommand.ExecuteNonQueryAsync(cancellationToken);
                }

                await transaction.CommitAsync(cancellationToken);
                return Ok(new
                {
                    success = true,
                    message = "Product referrals saved successfully.",
                    mainItemCode,
                    isReferralMainItem = request.IsReferralMainItem,
                    recommendationsSaved = recommendedItemCodes.Count
                });
            }
            catch (Exception ex)
            {
                await transaction.RollbackAsync(CancellationToken.None);
                _logger.LogError(ex, "Failed to save product referrals for item {MainItemCode}.", mainItemCode);
                return StatusCode(500, new { success = false, message = "Unable to save product referrals." });
            }
        }
    }

    public sealed class SaveProductRecommendationsRequestDto
    {
        public string? MainItemCode { get; set; }
        public bool IsReferralMainItem { get; set; }
        public List<string>? RecommendedItemCodes { get; set; }
    }
}
