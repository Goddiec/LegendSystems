
using LegendSystems.API.Authentication;
using LegendSystems.API.Services;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using System;
using System.Text.Json;

namespace LegendSystems.API.Controllers.POS
{
    [ApiController]
    [Route("api/pos/smartcall")]
    [Authorize]
    public sealed class POSSmartcallController : ControllerBase
    {
        private readonly SmartcallService _smartcall;
        private readonly IConfiguration _configuration;
        private readonly ILogger<POSSmartcallController> _logger;

        public POSSmartcallController(
            SmartcallService smartcall,
            IConfiguration configuration,
            ILogger<POSSmartcallController> logger)
        {
            _smartcall = smartcall;
            _configuration = configuration;
            _logger = logger;
        }

        [HttpGet("networks")]
        [CompanyOperation("GET", "ERPAirTime")]
        public async Task<IActionResult> GetNetworks(
    CancellationToken cancellationToken)
        {
            var companyAccessError = ValidateCompanyAccess();
            if (companyAccessError != null)
                return companyAccessError;

            try
            {
                var result = await _smartcall.GetNetworksAsync(
                    cancellationToken);

                return Ok(new
                {
                    success = true,
                    data = result
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Smartcall network loading failed.");

                return StatusCode(502, new
                {
                    success = false,
                    message = "Unable to load Smartcall networks."
                });
            }
        }

        [HttpGet("products/{productId}")]
        [CompanyOperation("GET", "ERPAirTime")]
        public async Task<IActionResult> GetProducts(
            string productId,
            CancellationToken cancellationToken)
        {
            var companyAccessError = ValidateCompanyAccess();
            if (companyAccessError != null)
                return companyAccessError;

            try
            {
                var result = await _smartcall.GetProductsAsync(
                    productId,
                    cancellationToken);

                return Ok(new
                {
                    success = true,
                    data = result
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to load Smartcall product {ProductId}.",
                    productId);

                return StatusCode(502, new
                {
                    success = false,
                    message = "Unable to load product information."
                });
            }
        }

        [HttpGet("balance")]
        public IActionResult GetBalance(CancellationToken cancellationToken)
        {
            return StatusCode(403, new { success = false, message = "This Smartcall operation is temporarily restricted." });
        }

        private async Task<IActionResult> GetBalanceCore(
            CancellationToken cancellationToken)
        {
            var companyAccessError = ValidateCompanyAccess();
            if (companyAccessError != null)
                return companyAccessError;

            try
            {
                var result = await _smartcall.GetBalanceAsync(
                    cancellationToken);

                return Ok(new
                {
                    success = true,
                    data = result
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to retrieve Smartcall balance.");

                return StatusCode(502, new
                {
                    success = false,
                    message = "Unable to retrieve Smartcall balance."
                });
            }
        }

        [HttpGet("registered")]
        public IActionResult CheckRegistration(CancellationToken cancellationToken)
        {
            return StatusCode(403, new { success = false, message = "This Smartcall operation is temporarily restricted." });
        }

        private async Task<IActionResult> CheckRegistrationCore(
            CancellationToken cancellationToken)
        {
            var companyAccessError = ValidateCompanyAccess();
            if (companyAccessError != null)
                return companyAccessError;

            try
            {
                var result = await _smartcall.GetDealerRegistrationAsync(
                    cancellationToken);

                return Ok(new
                {
                    success = true,
                    data = result
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to check Smartcall dealer registration.");

                return StatusCode(502, new
                {
                    success = false,
                    message = "Unable to check Smartcall registration."
                });
            }
        }

        [HttpPost("recharge")]
        public IActionResult Recharge([FromBody] JsonElement request, [FromQuery] bool synchronous = false, CancellationToken cancellationToken = default)
        {
            return StatusCode(403, new { success = false, message = "This Smartcall operation is temporarily restricted." });
        }

        private async Task<IActionResult> RechargeCore(
            [FromBody] JsonElement request,
            [FromQuery] bool synchronous = false,
            CancellationToken cancellationToken = default)
        {
            var companyAccessError = ValidateCompanyAccess();
            if (companyAccessError != null)
                return companyAccessError;

            if (request.ValueKind != JsonValueKind.Object)
            {
                return BadRequest(new
                {
                    success = false,
                    message = "A valid recharge request is required."
                });
            }

            try
            {
                var result = await _smartcall.RechargeAsync(
                    request,
                    synchronous,
                    cancellationToken);

                return Ok(new
                {
                    success = true,
                    data = result
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Smartcall recharge request failed.");

                return StatusCode(502, new
                {
                    success = false,
                    message = "Unable to process the Smartcall recharge. Check the transaction status before retrying."
                });
            }
        }

        [HttpGet("transaction/{clientReference}")]
        public IActionResult QueryTransaction(string clientReference, CancellationToken cancellationToken)
        {
            return StatusCode(403, new { success = false, message = "This Smartcall operation is temporarily restricted." });
        }

        private async Task<IActionResult> QueryTransactionCore(
            string clientReference,
            CancellationToken cancellationToken)
        {
            var companyAccessError = ValidateCompanyAccess();
            if (companyAccessError != null)
                return companyAccessError;

            try
            {
                var result = await _smartcall.QueryTransactionAsync(
                    clientReference,
                    cancellationToken);

                return Ok(new
                {
                    success = true,
                    data = result
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to query Smartcall transaction {ClientReference}.",
                    clientReference);

                return StatusCode(502, new
                {
                    success = false,
                    message = "Unable to retrieve the transaction status."
                });
            }
        }


        [HttpGet("health")]
        [CompanyOperation("GET", "ERPAirTime")]
        public async Task<IActionResult> GetNetworkHealth(
    CancellationToken cancellationToken)
        {
            var companyAccessError = ValidateCompanyAccess();
            if (companyAccessError != null)
                return companyAccessError;

            try
            {
                var result = await _smartcall.GetNetworkHealthAsync(
                    cancellationToken);

                return Ok(new
                {
                    success = true,
                    data = result
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to retrieve Smartcall network health.");

                return StatusCode(502, new
                {
                    success = false,
                    message = "Unable to retrieve Smartcall network health."
                });
            }
        }

        [HttpGet("networks/{networkId}")]
        [CompanyOperation("GET", "ERPAirTime")]
        public async Task<IActionResult> GetNetworkProducts(
    string networkId,
    CancellationToken cancellationToken)
        {
            var companyAccessError = ValidateCompanyAccess();
            if (companyAccessError != null)
                return companyAccessError;

            try
            {
                var result = await _smartcall.GetNetworkProductsAsync(
                    networkId,
                    cancellationToken);

                return Ok(new
                {
                    success = true,
                    data = result
                });
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.LogError("Failed to load Smartcall network products: {NetworkId}",
                    networkId);

                return StatusCode(502, new
                {
                    success = false,
                    message = "Unable to load network products."
                });
            }
        }


        private IActionResult? ValidateCompanyAccess()
        {
            var scope = CompanyAssignedStores.Resolve(HttpContext);
            if (scope is null || !scope.Permissions.TryGetValue("ERPAirTime", out var permission) || permission != 1)
                return StatusCode(403, new { success = false, message = "Smartcall access is not authorized." });

            // The existing service uses a single dealer account and a shared token cache.
            // Bind it to exactly one registered company; no default or header fallback.
            var configuredCompany = _configuration["Smartcall:Company"]?.Trim();
            if (string.IsNullOrWhiteSpace(configuredCompany) ||
                !string.Equals(configuredCompany, scope.Company.Database, StringComparison.Ordinal))
                return StatusCode(403, new { success = false, message = "Smartcall is not configured for this company." });

            return null;
        }
    }
}
