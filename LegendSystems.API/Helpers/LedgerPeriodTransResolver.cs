using LegendSystems.API.DataProcessing.DTOs;
using LegendSystems.API.DTOs;

namespace LegendSystems.API.DataProcessing
{
    public static class LedgerPeriodTransResolver
    {
        public static int Resolve(
            DateTime date,
            LedgerPeriodDto p,
            bool isLastYear)
        {
            if (!isLastYear)
            {
                if (date >= p.PeriodStart01This && date <= p.PeriodEnd01This) return 1;
                if (date >= p.PeriodStart02This && date <= p.PeriodEnd02This) return 2;
                if (date >= p.PeriodStart03This && date <= p.PeriodEnd03This) return 3;
                if (date >= p.PeriodStart04This && date <= p.PeriodEnd04This) return 4;
                if (date >= p.PeriodStart05This && date <= p.PeriodEnd05This) return 5;
                if (date >= p.PeriodStart06This && date <= p.PeriodEnd06This) return 6;
                if (date >= p.PeriodStart07This && date <= p.PeriodEnd07This) return 7;
                if (date >= p.PeriodStart08This && date <= p.PeriodEnd08This) return 8;
                if (date >= p.PeriodStart09This && date <= p.PeriodEnd09This) return 9;
                if (date >= p.PeriodStart10This && date <= p.PeriodEnd10This) return 10;
                if (date >= p.PeriodStart11This && date <= p.PeriodEnd11This) return 11;
                if (date >= p.PeriodStart12This && date <= p.PeriodEnd12This) return 12;
                if (date >= p.PeriodStart13This && date <= p.PeriodEnd13This) return 13;
            }

            throw new Exception("Date does not fall in any ledger period");
        }
    }

}
