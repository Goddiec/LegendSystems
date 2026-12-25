using LegendSystems.API.Authentication;
using LegendSystems.API.Controllers;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using LegendSystems.API.Services;

internal static class ProcurementCostChecks
{
    internal static void Run()
    {
        var item = new ProcurementCostItem("A", 12500m, 149506.39m / 12500m, 1m, 0m, 0m);
        var charges = new[] { new ProcurementCharge("Freight", 750m, 2m, "QUANTITY"),
            new ProcurementCharge("Unloading", 2000m, 1m, "VALUE"),
            new ProcurementCharge("Recoverable VAT", 400m, 1m, "EQUAL", RecoverableVat: true),
            new ProcurementCharge("Covered by product price", 20m, 1m, "EQUAL", IncludedInGoods: true) };
        var result = ProcurementCosting.Calculate(new([item], charges));
        Check(result is { Goods: 149506.39m, Charges: 3500m, LandedCost: 153006.39m, CashRequirement: 153406.39m } &&
            decimal.Round(result.BlendedUnitCost, 2) == 12.24m, "sample reconciliation, FX, recoverable VAT and included charge");
        var context = new DefaultHttpContext();
        var endpoint = new ProcurementCostingController { ControllerContext = new() { HttpContext = context } };
        Check(endpoint.Preview(new([item], charges)) is ForbidResult, "missing company scope is denied");
        var permissions = new Dictionary<string, int> { ["ERPPurchaseOrder"] = 1, ["ERPHideCostPrice"] = 1 };
        var company = new AssignmentCompany(1, "Fixture", "active", "company.invalid", 3306, "backup", "erp", null);
        context.Items[OperationalCompanySessions.ScopeItem] = new CompanyScope(company, 1, 1, 1, "operator", "ERP",
            permissions, ["001"], 1, false, false);
        Check(endpoint.Preview(new([item], charges)) is ForbidResult, "hidden costs are denied");
        permissions["ERPHideCostPrice"] = 0;
        Check(endpoint.Preview(new([item], charges)) is OkObjectResult, "authorized purchase request calculates a preview");
        var penny = ProcurementCosting.Calculate(new([item with { Code = "B" }, item], [new("Freight", .01m, 1m, "EQUAL")]));
        Check(penny.Charges == .01m && penny.Lines.Single(line => line.Code == "A").AllocatedCharges == .01m,
            "rounding residual is deterministic by item code");
        Reject(new([item], [new("Freight", 200m, 1m, "VALUE_WEIGHT")]), "mixed basis rejects a missing weight denominator");
        Reject(new([item with { Quantity = 0 }], []), "zero quantity is rejected");
        Reject(new([item], [new("Freight", 200m, 0m, "EQUAL")]), "invalid FX is rejected");
        var packing = ProcurementPacking.Pack(new(new(4, 2, 2, 100, 16, 2, 1.5m),
            [new("A", 5, 2, 1, 1, 20), new("Too tall", 1, 1, 1, 1.7m, 5)]), 70, default);
        Check(packing.EffectivePayloadKg == 70 && packing.Containers.Length == 2 &&
            packing.Containers.Sum(container => container.Placements.Length) == 5 &&
            packing.Containers.All(container => container.UsedKg <= 70 && container.UsedM3 <= 16) &&
            packing.Unallocated is [{ Code: "Too tall", Count: 1 }], "floor packing enforces country load and door constraints");
        foreach (var container in packing.Containers)
        {
            for (var i = 0; i < container.Placements.Length; i++)
            {
                var a = container.Placements[i];
                var al = a.Rotated ? 1m : 2m;
                var aw = a.Rotated ? 2m : 1m;
                Check(a.X >= 0 && a.Y >= 0 && a.X + al <= 4 && a.Y + aw <= 2, "floor placement stays in bounds");
                foreach (var b in container.Placements.Skip(i + 1))
                {
                    var bl = b.Rotated ? 1m : 2m;
                    var bw = b.Rotated ? 2m : 1m;
                    Check(a.X + al <= b.X || b.X + bl <= a.X || a.Y + aw <= b.Y || b.Y + bw <= a.Y,
                        "floor placements do not overlap");
                }
            }
        }
        var large = ProcurementPacking.Pack(new(new(4, 2, 2, 100, 16),
            [new("A", 20000, 4, 2, 1, 1)]), null, default);
        Check(large.Containers.Length == 50 && large.Unallocated is [{ Count: 19950 }],
            "20,000-carton trial reports all quantities beyond the planning limit");
        var demandWindow = new ProcurementDemandRequest("001", "A", new(2026, 12, 14), 30, 3, 2, 5);
        Check(ProcurementDemand.Valid(demandWindow) &&
            ProcurementDemand.Calculate(demandWindow, 4, 60, null) is
            { DailyDemand: 2, CoverageDays: 2, Forecast30: 60, ReorderPoint: 10, TargetStock: 20, GrossShortage: 16, Status: "Critical" },
            "demand uses calendar days and produces coverage and reorder thresholds");
        Check(ProcurementDemand.Calculate(demandWindow, 4, -1, null) is { CoverageDays: null, GrossShortage: 0, Status: "No movement" },
            "no net movement produces no shortage");
        var direct = ProcurementCosting.Calculate(new([item], [new("Charge", 10m, 1m, "DIRECT",
            ItemWeights: new() { ["A"] = 1 })]));
        Check(direct.Lines[0].AllocatedCharges == 10m, "direct allocation");
    }

    private static void Reject(ProcurementCostRequest request, string label)
    {
        try { ProcurementCosting.Calculate(request); }
        catch (ArgumentException) { Check(true, label); return; }
        Check(false, label);
    }

    private static void Check(bool valid, string description)
    {
        if (!valid) throw new InvalidOperationException("Procurement cost: " + description);
        Console.WriteLine("Passed Procurement cost: " + description);
    }
}
