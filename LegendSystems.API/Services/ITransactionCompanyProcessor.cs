using LegendSystems.API.Models.DataProcessing;

namespace LegendSystems.API.Services;

/// <summary>
/// Implemented by the migrated transaction posting engine. It must process
/// pending documents sequentially and only mark a document posted after its
/// complete accounting transaction commits successfully.
/// </summary>
public interface ITransactionCompanyProcessor
{
    Task ProcessCompanyAsync(
        ProcessingCompany company,
        CancellationToken cancellationToken = default);
}
