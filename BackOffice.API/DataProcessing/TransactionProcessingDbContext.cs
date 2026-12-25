
using Microsoft.EntityFrameworkCore;

namespace BackOffice.API.DataProcessing;

public sealed class TransactionProcessingDbContext
    : Microsoft.EntityFrameworkCore.DbContext
{
    public TransactionProcessingDbContext(
        DbContextOptions<TransactionProcessingDbContext> options)
        : base(options)
    {
    }
}
