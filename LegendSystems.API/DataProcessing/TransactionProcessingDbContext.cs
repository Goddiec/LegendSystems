
using Microsoft.EntityFrameworkCore;

namespace LegendSystems.API.DataProcessing;

public sealed class TransactionProcessingDbContext
    : Microsoft.EntityFrameworkCore.DbContext
{
    public TransactionProcessingDbContext(
        DbContextOptions<TransactionProcessingDbContext> options)
        : base(options)
    {
    }
}
