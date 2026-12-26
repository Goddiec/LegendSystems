using System;
using System.Linq;
using LegendSystems.API.DataProcessing.DTOs;

namespace LegendSystems.API.DTOs
{
    /// <summary>
    /// Converts the database projection into the existing application DTO.
    /// The four list properties are populated here; they are not SQL columns.
    /// </summary>
    public static class LedgerPeriodDtoMapper
    {
        public static LedgerPeriodDto ToApplicationDto(LedgerPeriodDbDto source)
        {
            ArgumentNullException.ThrowIfNull(source);

            var result = new LedgerPeriodDto
            {
                PeriodStart01This = Required(source.PeriodStart01This, nameof(source.PeriodStart01This)),
                PeriodEnd01This = Required(source.PeriodEnd01This, nameof(source.PeriodEnd01This)),
                PeriodStart02This = Required(source.PeriodStart02This, nameof(source.PeriodStart02This)),
                PeriodEnd02This = Required(source.PeriodEnd02This, nameof(source.PeriodEnd02This)),
                PeriodStart03This = Required(source.PeriodStart03This, nameof(source.PeriodStart03This)),
                PeriodEnd03This = Required(source.PeriodEnd03This, nameof(source.PeriodEnd03This)),
                PeriodStart04This = Required(source.PeriodStart04This, nameof(source.PeriodStart04This)),
                PeriodEnd04This = Required(source.PeriodEnd04This, nameof(source.PeriodEnd04This)),
                PeriodStart05This = Required(source.PeriodStart05This, nameof(source.PeriodStart05This)),
                PeriodEnd05This = Required(source.PeriodEnd05This, nameof(source.PeriodEnd05This)),
                PeriodStart06This = Required(source.PeriodStart06This, nameof(source.PeriodStart06This)),
                PeriodEnd06This = Required(source.PeriodEnd06This, nameof(source.PeriodEnd06This)),
                PeriodStart07This = Required(source.PeriodStart07This, nameof(source.PeriodStart07This)),
                PeriodEnd07This = Required(source.PeriodEnd07This, nameof(source.PeriodEnd07This)),
                PeriodStart08This = Required(source.PeriodStart08This, nameof(source.PeriodStart08This)),
                PeriodEnd08This = Required(source.PeriodEnd08This, nameof(source.PeriodEnd08This)),
                PeriodStart09This = Required(source.PeriodStart09This, nameof(source.PeriodStart09This)),
                PeriodEnd09This = Required(source.PeriodEnd09This, nameof(source.PeriodEnd09This)),
                PeriodStart10This = Required(source.PeriodStart10This, nameof(source.PeriodStart10This)),
                PeriodEnd10This = Required(source.PeriodEnd10This, nameof(source.PeriodEnd10This)),
                PeriodStart11This = Required(source.PeriodStart11This, nameof(source.PeriodStart11This)),
                PeriodEnd11This = Required(source.PeriodEnd11This, nameof(source.PeriodEnd11This)),
                PeriodStart12This = Required(source.PeriodStart12This, nameof(source.PeriodStart12This)),
                PeriodEnd12This = Required(source.PeriodEnd12This, nameof(source.PeriodEnd12This)),
                PeriodStart13This = Required(source.PeriodStart13This, nameof(source.PeriodStart13This)),
                PeriodEnd13This = Required(source.PeriodEnd13This, nameof(source.PeriodEnd13This)),
                PeriodStart01Last = Required(source.PeriodStart01Last, nameof(source.PeriodStart01Last)),
                PeriodEnd01Last = Required(source.PeriodEnd01Last, nameof(source.PeriodEnd01Last)),
                PeriodStart02Last = Required(source.PeriodStart02Last, nameof(source.PeriodStart02Last)),
                PeriodEnd02Last = Required(source.PeriodEnd02Last, nameof(source.PeriodEnd02Last)),
                PeriodStart03Last = Required(source.PeriodStart03Last, nameof(source.PeriodStart03Last)),
                PeriodEnd03Last = Required(source.PeriodEnd03Last, nameof(source.PeriodEnd03Last)),
                PeriodStart04Last = Required(source.PeriodStart04Last, nameof(source.PeriodStart04Last)),
                PeriodEnd04Last = Required(source.PeriodEnd04Last, nameof(source.PeriodEnd04Last)),
                PeriodStart05Last = Required(source.PeriodStart05Last, nameof(source.PeriodStart05Last)),
                PeriodEnd05Last = Required(source.PeriodEnd05Last, nameof(source.PeriodEnd05Last)),
                PeriodStart06Last = Required(source.PeriodStart06Last, nameof(source.PeriodStart06Last)),
                PeriodEnd06Last = Required(source.PeriodEnd06Last, nameof(source.PeriodEnd06Last)),
                PeriodStart07Last = Required(source.PeriodStart07Last, nameof(source.PeriodStart07Last)),
                PeriodEnd07Last = Required(source.PeriodEnd07Last, nameof(source.PeriodEnd07Last)),
                PeriodStart08Last = Required(source.PeriodStart08Last, nameof(source.PeriodStart08Last)),
                PeriodEnd08Last = Required(source.PeriodEnd08Last, nameof(source.PeriodEnd08Last)),
                PeriodStart09Last = Required(source.PeriodStart09Last, nameof(source.PeriodStart09Last)),
                PeriodEnd09Last = Required(source.PeriodEnd09Last, nameof(source.PeriodEnd09Last)),
                PeriodStart10Last = Required(source.PeriodStart10Last, nameof(source.PeriodStart10Last)),
                PeriodEnd10Last = Required(source.PeriodEnd10Last, nameof(source.PeriodEnd10Last)),
                PeriodStart11Last = Required(source.PeriodStart11Last, nameof(source.PeriodStart11Last)),
                PeriodEnd11Last = Required(source.PeriodEnd11Last, nameof(source.PeriodEnd11Last)),
                PeriodStart12Last = Required(source.PeriodStart12Last, nameof(source.PeriodStart12Last)),
                PeriodEnd12Last = Required(source.PeriodEnd12Last, nameof(source.PeriodEnd12Last)),
                PeriodStart13Last = Required(source.PeriodStart13Last, nameof(source.PeriodStart13Last)),
                PeriodEnd13Last = Required(source.PeriodEnd13Last, nameof(source.PeriodEnd13Last)),
            };

            result.ThisYearStarts = new[]
            {
                result.PeriodStart01This,
                result.PeriodStart02This,
                result.PeriodStart03This,
                result.PeriodStart04This,
                result.PeriodStart05This,
                result.PeriodStart06This,
                result.PeriodStart07This,
                result.PeriodStart08This,
                result.PeriodStart09This,
                result.PeriodStart10This,
                result.PeriodStart11This,
                result.PeriodStart12This,
                result.PeriodStart13This
            }.ToList();

            result.ThisYearEnds = new[]
            {
                result.PeriodEnd01This,
                result.PeriodEnd02This,
                result.PeriodEnd03This,
                result.PeriodEnd04This,
                result.PeriodEnd05This,
                result.PeriodEnd06This,
                result.PeriodEnd07This,
                result.PeriodEnd08This,
                result.PeriodEnd09This,
                result.PeriodEnd10This,
                result.PeriodEnd11This,
                result.PeriodEnd12This,
                result.PeriodEnd13This
            }.ToList();

            result.LastYearStarts = new[]
            {
                result.PeriodStart01Last,
                result.PeriodStart02Last,
                result.PeriodStart03Last,
                result.PeriodStart04Last,
                result.PeriodStart05Last,
                result.PeriodStart06Last,
                result.PeriodStart07Last,
                result.PeriodStart08Last,
                result.PeriodStart09Last,
                result.PeriodStart10Last,
                result.PeriodStart11Last,
                result.PeriodStart12Last,
                result.PeriodStart13Last
            }.ToList();

            result.LastYearEnds = new[]
            {
                result.PeriodEnd01Last,
                result.PeriodEnd02Last,
                result.PeriodEnd03Last,
                result.PeriodEnd04Last,
                result.PeriodEnd05Last,
                result.PeriodEnd06Last,
                result.PeriodEnd07Last,
                result.PeriodEnd08Last,
                result.PeriodEnd09Last,
                result.PeriodEnd10Last,
                result.PeriodEnd11Last,
                result.PeriodEnd12Last,
                result.PeriodEnd13Last
            }.ToList();

            return result;
        }

        private static DateTime Required(DateTime? value, string columnName)
        {
            if (!value.HasValue)
                throw new InvalidOperationException(
                    $"tblledgerparameters.{columnName} is NULL. Configure the financial-year period dates before posting transactions.");

            return value.Value;
        }
    }
}
