using System;

namespace LegendSystems.API.DataProcessing.DTOs
{
    /// <summary>
    /// Database-only projection of the actual date columns in tblledgerparameters.
    /// Keep this separate from LedgerPeriodDto, which also contains application lists.
    /// </summary>
    public sealed class LedgerPeriodDbDto
    {
        // CURRENT FINANCIAL YEAR
        public DateTime? PeriodStart01This { get; set; }
        public DateTime? PeriodEnd01This { get; set; }
        public DateTime? PeriodStart02This { get; set; }
        public DateTime? PeriodEnd02This { get; set; }
        public DateTime? PeriodStart03This { get; set; }
        public DateTime? PeriodEnd03This { get; set; }
        public DateTime? PeriodStart04This { get; set; }
        public DateTime? PeriodEnd04This { get; set; }
        public DateTime? PeriodStart05This { get; set; }
        public DateTime? PeriodEnd05This { get; set; }
        public DateTime? PeriodStart06This { get; set; }
        public DateTime? PeriodEnd06This { get; set; }
        public DateTime? PeriodStart07This { get; set; }
        public DateTime? PeriodEnd07This { get; set; }
        public DateTime? PeriodStart08This { get; set; }
        public DateTime? PeriodEnd08This { get; set; }
        public DateTime? PeriodStart09This { get; set; }
        public DateTime? PeriodEnd09This { get; set; }
        public DateTime? PeriodStart10This { get; set; }
        public DateTime? PeriodEnd10This { get; set; }
        public DateTime? PeriodStart11This { get; set; }
        public DateTime? PeriodEnd11This { get; set; }
        public DateTime? PeriodStart12This { get; set; }
        public DateTime? PeriodEnd12This { get; set; }
        public DateTime? PeriodStart13This { get; set; }
        public DateTime? PeriodEnd13This { get; set; }
        // PREVIOUS FINANCIAL YEAR
        public DateTime? PeriodStart01Last { get; set; }
        public DateTime? PeriodEnd01Last { get; set; }
        public DateTime? PeriodStart02Last { get; set; }
        public DateTime? PeriodEnd02Last { get; set; }
        public DateTime? PeriodStart03Last { get; set; }
        public DateTime? PeriodEnd03Last { get; set; }
        public DateTime? PeriodStart04Last { get; set; }
        public DateTime? PeriodEnd04Last { get; set; }
        public DateTime? PeriodStart05Last { get; set; }
        public DateTime? PeriodEnd05Last { get; set; }
        public DateTime? PeriodStart06Last { get; set; }
        public DateTime? PeriodEnd06Last { get; set; }
        public DateTime? PeriodStart07Last { get; set; }
        public DateTime? PeriodEnd07Last { get; set; }
        public DateTime? PeriodStart08Last { get; set; }
        public DateTime? PeriodEnd08Last { get; set; }
        public DateTime? PeriodStart09Last { get; set; }
        public DateTime? PeriodEnd09Last { get; set; }
        public DateTime? PeriodStart10Last { get; set; }
        public DateTime? PeriodEnd10Last { get; set; }
        public DateTime? PeriodStart11Last { get; set; }
        public DateTime? PeriodEnd11Last { get; set; }
        public DateTime? PeriodStart12Last { get; set; }
        public DateTime? PeriodEnd12Last { get; set; }
        public DateTime? PeriodStart13Last { get; set; }
        public DateTime? PeriodEnd13Last { get; set; }
    }
}
