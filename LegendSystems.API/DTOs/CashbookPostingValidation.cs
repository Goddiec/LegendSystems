using System.Text.RegularExpressions;
using LegendSystems.API.DTOs;

namespace LegendSystems.API.Services
{
    internal static class CashbookPostingValidation
    {
        private static readonly Regex LedgerColumn =
            new("^Balance(This|Last)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex SupplierColumn =
            new("^(Balance|LastBalance)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        private static readonly Regex CustomerColumn =
            new("^(Balance|LastBal)$", RegexOptions.Compiled | RegexOptions.CultureInvariant);

        public static void ValidateRequest(PostPaymentBatchRequestDto request)
        {
            if (request == null)
                throw new ArgumentNullException(nameof(request));

            if (string.IsNullOrWhiteSpace(request.CashbookAccount) ||
                string.IsNullOrWhiteSpace(request.Store) ||
                string.IsNullOrWhiteSpace(request.UserId))
            {
                throw new ArgumentException("CashbookAccount, Store and UserId are required.");
            }

            if (request.CashbookAccount.Length != 7 ||
                !request.CashbookAccount.All(char.IsLetterOrDigit))
            {
                throw new ArgumentException(
                    "CashbookAccount must be a normalized 7-character ledger number (for example 8400000).");
            }

            // tblledger: BalanceThis01..13 / BalanceLast01..13
            ValidateColumn(
                request.gl_column_name,
                request.IsLastYear ? "BalanceLast" : "BalanceThis",
                LedgerColumn,
                nameof(request.gl_column_name));

            // tblsuppliers: Balance01..13 / LastBalance01..13
            ValidateColumn(
                request.sup_column_name,
                request.IsLastYear ? "LastBalance" : "Balance",
                SupplierColumn,
                nameof(request.sup_column_name));

            // tblcustomers: Balance01..13 / LastBal01..13
            ValidateColumn(
                request.cus_column_name,
                request.IsLastYear ? "LastBal" : "Balance",
                CustomerColumn,
                nameof(request.cus_column_name));
        }

        private static void ValidateColumn(
            string column,
            string expected,
            Regex allowedPattern,
            string name)
        {
            if (!allowedPattern.IsMatch(column ?? string.Empty) ||
                !string.Equals(column, expected, StringComparison.Ordinal))
            {
                throw new ArgumentException($"{name} must be '{expected}'.");
            }
        }
    }
}
