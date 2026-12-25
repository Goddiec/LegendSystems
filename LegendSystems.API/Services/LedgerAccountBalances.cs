namespace LegendSystems.API.Services;

internal static class LedgerAccountBalances
{
    internal const string Current = @"
(
    COALESCE(l.BalanceThis01,0) + COALESCE(l.BalanceThis02,0) +
    COALESCE(l.BalanceThis03,0) + COALESCE(l.BalanceThis04,0) +
    COALESCE(l.BalanceThis05,0) + COALESCE(l.BalanceThis06,0) +
    COALESCE(l.BalanceThis07,0) + COALESCE(l.BalanceThis08,0) +
    COALESCE(l.BalanceThis09,0) + COALESCE(l.BalanceThis10,0) +
    COALESCE(l.BalanceThis11,0) + COALESCE(l.BalanceThis12,0) +
    COALESCE(l.BalanceThis13,0)
)";

    internal const string Previous = @"
(
    COALESCE(l.BalanceLast01,0) + COALESCE(l.BalanceLast02,0) +
    COALESCE(l.BalanceLast03,0) + COALESCE(l.BalanceLast04,0) +
    COALESCE(l.BalanceLast05,0) + COALESCE(l.BalanceLast06,0) +
    COALESCE(l.BalanceLast07,0) + COALESCE(l.BalanceLast08,0) +
    COALESCE(l.BalanceLast09,0) + COALESCE(l.BalanceLast10,0) +
    COALESCE(l.BalanceLast11,0) + COALESCE(l.BalanceLast12,0) +
    COALESCE(l.BalanceLast13,0)
)";
}
