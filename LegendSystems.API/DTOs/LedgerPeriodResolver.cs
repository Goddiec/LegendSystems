using LegendSystems.API.DTOs;

namespace LegendSystems.API.Helpers
{
    public static class LedgerPeriodResolver
    {
        public static int Resolve(
            DateTime saleDate,
            LedgerPeriodDto p,
            bool lastYear)
        {
            var ranges = lastYear
                ? new (DateTime s, DateTime e)[]
                {
                (p.PeriodStart01Last, p.PeriodEnd01Last),
                (p.PeriodStart02Last, p.PeriodEnd02Last),
                (p.PeriodStart03Last, p.PeriodEnd03Last),
                (p.PeriodStart04Last, p.PeriodEnd04Last),
                (p.PeriodStart05Last, p.PeriodEnd05Last),
                (p.PeriodStart06Last, p.PeriodEnd06Last),
                (p.PeriodStart07Last, p.PeriodEnd07Last),
                (p.PeriodStart08Last, p.PeriodEnd08Last),
                (p.PeriodStart09Last, p.PeriodEnd09Last),
                (p.PeriodStart10Last, p.PeriodEnd10Last),
                (p.PeriodStart11Last, p.PeriodEnd11Last),
                (p.PeriodStart12Last, p.PeriodEnd12Last),
                (p.PeriodStart13Last, p.PeriodEnd13Last)
                }
                : new (DateTime s, DateTime e)[]
                {
                (p.PeriodStart01This, p.PeriodEnd01This),
                (p.PeriodStart02This, p.PeriodEnd02This),
                (p.PeriodStart03This, p.PeriodEnd03This),
                (p.PeriodStart04This, p.PeriodEnd04This),
                (p.PeriodStart05This, p.PeriodEnd05This),
                (p.PeriodStart06This, p.PeriodEnd06This),
                (p.PeriodStart07This, p.PeriodEnd07This),
                (p.PeriodStart08This, p.PeriodEnd08This),
                (p.PeriodStart09This, p.PeriodEnd09This),
                (p.PeriodStart10This, p.PeriodEnd10This),
                (p.PeriodStart11This, p.PeriodEnd11This),
                (p.PeriodStart12This, p.PeriodEnd12This),
                (p.PeriodStart13This, p.PeriodEnd13This)
                };

            for (int i = 0; i < ranges.Length; i++)
            {
                if (saleDate.Date >= ranges[i].s.Date &&
                    saleDate.Date <= ranges[i].e.Date)
                {
                    return i + 1;
                }
            }

            throw new InvalidOperationException(
                $"Date {saleDate:yyyy-MM-dd} does not fall into any ledger period");
        }
    }
}
