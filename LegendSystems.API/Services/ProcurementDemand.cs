namespace LegendSystems.API.Services;

public sealed record ProcurementDemandRequest(string Store, string ItemCode, DateOnly Through, int HistoryDays,
    int LeadDays, int SafetyDays, int PlanningDays);
public sealed record ProcurementDemandResult(string Store, string ItemCode, string? Description, DateOnly From, DateOnly Through,
    decimal Available, decimal NetUnitsSold, decimal DailyDemand, decimal? CoverageDays, decimal Forecast30,
    decimal Forecast60, decimal Forecast90, decimal ReorderPoint, decimal TargetStock, decimal GrossShortage, string Status);

internal static class ProcurementDemand
{
    internal static bool Valid(ProcurementDemandRequest request) =>
        !string.IsNullOrWhiteSpace(request.Store) && request.Store.Length <= 64 &&
        !string.IsNullOrWhiteSpace(request.ItemCode) && request.ItemCode.Length <= 64 &&
        request.Through.Year is >= 2000 and <= 2100 && request.HistoryDays is >= 7 and <= 365 &&
        request.LeadDays is >= 0 and <= 365 && request.SafetyDays is >= 0 and <= 365 &&
        request.PlanningDays is >= 1 and <= 365;

    internal static ProcurementDemandResult Calculate(ProcurementDemandRequest request, decimal available, decimal netUnits, string? description)
    {
        var daily = Math.Max(0, netUnits) / request.HistoryDays;
        var point = daily * (request.LeadDays + request.SafetyDays);
        var target = point + daily * request.PlanningDays;
        return new(request.Store, request.ItemCode, description, request.Through.AddDays(1 - request.HistoryDays), request.Through,
            available, netUnits, daily, daily == 0 ? null : Math.Max(0, available) / daily, daily * 30, daily * 60, daily * 90,
            point, target, daily == 0 ? 0 : Math.Max(0, target - available),
            daily == 0 ? "No movement" : available <= 0 ? "Stockout" :
                available < daily * request.LeadDays ? "Critical" : available < point ? "Low" :
                available > target ? "Excess" : "OK");
    }
}
