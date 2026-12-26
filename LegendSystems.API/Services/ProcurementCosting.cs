namespace LegendSystems.API.Services;

public sealed record ProcurementCostItem(string Code, decimal Quantity, decimal UnitPrice, decimal Fx,
    decimal WeightKg, decimal VolumeM3);
public sealed record ProcurementCharge(string Name, decimal Amount, decimal Fx, string Basis,
    bool RecoverableVat = false, bool IncludedInGoods = false, decimal FirstBasisPercent = 50,
    Dictionary<string, decimal>? ItemWeights = null);
public sealed record ProcurementCostRequest(ProcurementCostItem[] Items, ProcurementCharge[] Charges);
public sealed record ProcurementCostLine(string Code, decimal Quantity, decimal Goods, decimal AllocatedCharges,
    decimal LandedCost, decimal UnitCost);
public sealed record ProcurementCostResult(decimal Goods, decimal Charges, decimal RecoverableVat, decimal LandedCost,
    decimal CashRequirement, decimal BlendedUnitCost, ProcurementCostLine[] Lines);

internal static class ProcurementCosting
{
    internal static ProcurementCostResult Calculate(ProcurementCostRequest request)
    {
        if (request.Items is not { Length: > 0 and <= 1000 } || request.Charges is not { Length: <= 100 })
            throw new ArgumentException("Supply 1–1,000 items and up to 100 charges.");

        var items = request.Items;
        if (items.Any(item => item is null || string.IsNullOrWhiteSpace(item.Code) || item.Code.Length > 64 ||
            item.Quantity <= 0 || item.Fx <= 0 || item.UnitPrice < 0 || item.WeightKg < 0 || item.VolumeM3 < 0) ||
            items.Select(item => item.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() != items.Length)
            throw new ArgumentException("Each item needs a unique code, positive quantity and FX, and nonnegative price and measurements.");

        var goods = items.Select(item => Money(item.Quantity * item.UnitPrice * item.Fx)).ToArray();
        var allocated = new decimal[items.Length];
        decimal vat = 0;
        foreach (var charge in request.Charges)
        {
            if (charge is null || string.IsNullOrWhiteSpace(charge.Name) || charge.Name.Length > 120 ||
                charge.Fx <= 0 || charge.Amount < 0 || charge.FirstBasisPercent is < 0 or > 100 ||
                charge.RecoverableVat && charge.IncludedInGoods)
                throw new ArgumentException("Each charge needs a name, valid FX and allocation percentage, and a nonnegative amount.");
            if (charge.IncludedInGoods) continue;
            var amount = Money(charge.Amount * charge.Fx);
            if (charge.RecoverableVat)
            {
                vat += amount;
                continue;
            }
            if (amount == 0) continue;
            var weights = Weights(charge, items, goods);
            var cents = amount * 100;
            var shares = weights.Select(weight => weight * cents).ToArray();
            var centsPerItem = shares.Select(decimal.Floor).ToArray();
            var residual = checked((int)(cents - centsPerItem.Sum()));
            if (residual < 0 || residual > items.Length)
                throw new ArgumentException("The allocation exceeds the supported precision.");
            var priority = Enumerable.Range(0, items.Length).OrderByDescending(i => shares[i] - centsPerItem[i])
                .ThenBy(i => items[i].Code, StringComparer.Ordinal);
            foreach (var i in priority.Take(residual)) centsPerItem[i]++;
            for (var i = 0; i < items.Length; i++) allocated[i] += centsPerItem[i] / 100;
        }
        var lines = items.Select((item, i) => new ProcurementCostLine(item.Code, item.Quantity, goods[i], allocated[i],
            goods[i] + allocated[i], Unit((goods[i] + allocated[i]) / item.Quantity))).ToArray();
        var goodsTotal = goods.Sum();
        var charges = allocated.Sum();
        var total = goodsTotal + charges;
        return new(goodsTotal, charges, vat, total, total + vat, Unit(total / items.Sum(item => item.Quantity)), lines);
    }

    private static decimal[] Weights(ProcurementCharge charge, ProcurementCostItem[] items, decimal[] goods)
    {
        if (charge.Basis is "MANUAL" or "DIRECT")
        {
            var manual = charge.ItemWeights ?? [];
            if (manual.Any(pair => pair.Value < 0 || !items.Any(item => item.Code == pair.Key)) ||
                charge.Basis == "DIRECT" && manual.Count(pair => pair.Value > 0) != 1)
                throw new ArgumentException($"Invalid item weights for {charge.Name}.");
            return Normalize(items.Select(item => manual.GetValueOrDefault(item.Code)).ToArray(), charge.Name);
        }
        if (charge.Basis is not ("VALUE" or "QUANTITY" or "WEIGHT" or "VOLUME" or "EQUAL" or
            "VALUE_WEIGHT" or "VALUE_VOLUME" or "WEIGHT_VOLUME"))
            throw new ArgumentException($"Unsupported allocation basis for {charge.Name}.");
        var bases = charge.Basis.Split('_');
        decimal[] Values(string basis) => basis switch
        {
            "VALUE" => goods,
            "QUANTITY" => items.Select(item => item.Quantity).ToArray(),
            "WEIGHT" => items.Select(item => item.WeightKg).ToArray(),
            "VOLUME" => items.Select(item => item.VolumeM3).ToArray(),
            _ => items.Select(_ => 1m).ToArray()
        };
        if (bases.Length == 1) return Normalize(Values(bases[0]), charge.Name);
        var fraction = charge.FirstBasisPercent / 100;
        if (fraction == 0) return Normalize(Values(bases[1]), charge.Name);
        if (fraction == 1) return Normalize(Values(bases[0]), charge.Name);
        var first = Normalize(Values(bases[0]), charge.Name);
        var second = Normalize(Values(bases[1]), charge.Name);
        return first.Zip(second, (left, right) => left * fraction + right * (1 - fraction)).ToArray();
    }

    private static decimal[] Normalize(decimal[] values, string charge)
    {
        var sum = values.Sum();
        if (sum <= 0) throw new ArgumentException($"No eligible allocation basis for {charge}.");
        return values.Select(value => value / sum).ToArray();
    }

    private static decimal Money(decimal value) => decimal.Round(value, 2, MidpointRounding.AwayFromZero);
    private static decimal Unit(decimal value) => decimal.Round(value, 6, MidpointRounding.AwayFromZero);
}
