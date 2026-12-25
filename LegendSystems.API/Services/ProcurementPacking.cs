namespace LegendSystems.API.Services;

public sealed record PackingEquipment(decimal Length, decimal Width, decimal Height,
    decimal PayloadKg, decimal UsableM3, decimal? DoorWidth = null, decimal? DoorHeight = null);
public sealed record PackingCarton(string Code, int Count, decimal Length, decimal Width,
    decimal Height, decimal WeightKg, bool NoRotate = false);
public sealed record PackingPlacement(string Code, decimal X, decimal Y, bool Rotated);
public sealed record PackingContainer(decimal UsedKg, decimal UsedM3, PackingPlacement[] Placements);
public sealed record PackingRemainder(string Code, int Count, string Reason);
public sealed record ProcurementPackingRequest(PackingEquipment Equipment, PackingCarton[] Cartons, string? DestinationCountry = null);
public sealed record ProcurementPackingResult(decimal EffectivePayloadKg, PackingContainer[] Containers, PackingRemainder[] Unallocated);

internal static class ProcurementPacking
{
    private const int MaximumContainers = 50;
    private const int MaximumCartons = 20_000;

    private sealed class Shelf(decimal y, decimal width)
    {
        internal decimal Y { get; } = y;
        internal decimal Width { get; } = width;
        internal decimal UsedLength { get; set; }
    }

    private sealed class Container
    {
        internal List<Shelf> Shelves { get; } = [];
        internal List<PackingPlacement> Placements { get; } = [];
        internal decimal UsedWidth { get; set; }
        internal decimal UsedKg { get; set; }
        internal decimal UsedM3 { get; set; }
    }

    internal static ProcurementPackingResult Pack(ProcurementPackingRequest request, decimal? countryLimit, CancellationToken ct)
    {
        if (request.Equipment is not { } eq || !ValidDimension(eq.Length) || !ValidDimension(eq.Width) ||
            !ValidDimension(eq.Height) || eq.PayloadKg is <= 0 or > 100_000 || eq.UsableM3 is <= 0 or > 500 ||
            eq.DoorWidth is <= 0 || eq.DoorWidth > eq.Width || eq.DoorHeight is <= 0 || eq.DoorHeight > eq.Height ||
            countryLimit is <= 0)
            throw new ArgumentException("Enter valid equipment dimensions, door opening, volume and payload.");
        if (request.Cartons is not { Length: > 0 and <= 1000 } ||
            request.Cartons.Any(c => c is null || string.IsNullOrWhiteSpace(c.Code) || c.Code.Length > 64 ||
                c.Count is <= 0 or > MaximumCartons || !ValidDimension(c.Length) || !ValidDimension(c.Width) ||
                !ValidDimension(c.Height) || c.WeightKg is <= 0 or > 100_000) ||
            request.Cartons.Select(c => c.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count() != request.Cartons.Length ||
            request.Cartons.Sum(c => (long)c.Count) > MaximumCartons)
            throw new ArgumentException("Supply up to 1,000 unique carton types and 20,000 cartons with valid dimensions and weights.");

        var payload = Math.Min(eq.PayloadKg, countryLimit ?? eq.PayloadKg);
        var bins = new List<Container>();
        var unallocated = new List<PackingRemainder>();
        foreach (var carton in request.Cartons.OrderByDescending(c => c.Length * c.Width).ThenBy(c => c.Code, StringComparer.Ordinal))
        {
            var volume = carton.Length * carton.Width * carton.Height;
            var orientations = new[] { (Length: carton.Length, Width: carton.Width, Rotated: false),
                    (Length: carton.Width, Width: carton.Length, Rotated: true) }
                .Where(o => (!o.Rotated || !carton.NoRotate) && o.Length <= eq.Length &&
                    o.Width <= (eq.DoorWidth ?? eq.Width)).ToArray();
            if (orientations.Length == 0 || carton.Height > (eq.DoorHeight ?? eq.Height) ||
                carton.WeightKg > payload || volume > eq.UsableM3)
            {
                unallocated.Add(new(carton.Code, carton.Count, "Carton exceeds equipment or payload limits."));
                continue;
            }

            for (var placed = 0; placed < carton.Count; placed++)
            {
                ct.ThrowIfCancellationRequested();
                if (bins.Any(bin => TryPlace(bin))) continue;
                if (bins.Count == MaximumContainers)
                {
                    unallocated.Add(new(carton.Code, carton.Count - placed, "The plan reached the 50-container limit."));
                    break;
                }
                var next = new Container();
                TryPlace(next);
                bins.Add(next);
            }

            bool TryPlace(Container bin)
            {
                if (bin.UsedKg + carton.WeightKg > payload || bin.UsedM3 + volume > eq.UsableM3) return false;
                foreach (var (length, width, rotated) in orientations)
                {
                    var shelf = bin.Shelves.FirstOrDefault(s => width <= s.Width && s.UsedLength + length <= eq.Length);
                    if (shelf is null)
                    {
                        if (bin.UsedWidth + width > eq.Width) continue;
                        shelf = new(bin.UsedWidth, width);
                        bin.Shelves.Add(shelf);
                        bin.UsedWidth += width;
                    }
                    bin.Placements.Add(new(carton.Code, shelf.UsedLength, shelf.Y, rotated));
                    shelf.UsedLength += length;
                    bin.UsedKg += carton.WeightKg;
                    bin.UsedM3 += volume;
                    return true;
                }
                return false;
            }
        }
        return new(payload, bins.Select(bin => new PackingContainer(bin.UsedKg, bin.UsedM3, bin.Placements.ToArray())).ToArray(),
            unallocated.ToArray());
    }

    private static bool ValidDimension(decimal value) => value is >= .001m and <= 30m;
}
