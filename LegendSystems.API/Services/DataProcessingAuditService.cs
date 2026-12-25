using LegendSystems.API.Models.DataProcessing;
using MySqlConnector;

namespace LegendSystems.API.Services;

/// <summary>Writes company-cycle and posting-batch results to dataprocessingcentre.</summary>
public sealed class DataProcessingAuditService
{
    private readonly DataProcessingCentreService _centre;

    public DataProcessingAuditService(DataProcessingCentreService centre)
    {
        _centre = centre;
    }

    public async Task StartCompanyAsync(ProcessingCompany company, CancellationToken cancellationToken)
    {
        const string sql = @"
INSERT INTO tblprocessingstatus
    (company_id, company_name, database_name, current_status, last_started_at, last_error)
VALUES
    (@companyId, @companyName, @databaseName, 'Processing', UTC_TIMESTAMP(), NULL)
ON DUPLICATE KEY UPDATE
    company_name = VALUES(company_name),
    database_name = VALUES(database_name),
    current_status = 'Processing',
    last_started_at = UTC_TIMESTAMP(),
    last_error = NULL;";

        await using var connection = _centre.CreateCentralConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        AddCompanyParameters(command, company);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    public async Task RecordBatchAsync(
        ProcessingCompany company,
        string batchName,
        bool succeeded,
        string message,
        long durationMs,
        CancellationToken cancellationToken)
    {
        var status = succeeded ? "Succeeded" : "Failed";
        const string insertSql = @"
INSERT INTO tblprocessinglogs
    (company_id, company_name, database_name, document_type, document_number,
     status, message, started_at, completed_at, duration_ms)
VALUES
    (@companyId, @companyName, @databaseName, @documentType, NULL,
     @status, @message, DATE_SUB(UTC_TIMESTAMP(), INTERVAL @durationMs MICROSECOND),
     UTC_TIMESTAMP(), @durationMs);";

        const string updateSql = @"
UPDATE tblprocessingstatus
SET processed_count = processed_count + @processed,
    failed_count = failed_count + @failed,
    last_error = CASE WHEN @failed = 1 THEN @message ELSE last_error END
WHERE company_id = @companyId;";

        await using var connection = _centre.CreateCentralConnection();
        await connection.OpenAsync(cancellationToken);
        await using var transaction = await connection.BeginTransactionAsync(cancellationToken);

        await using (var insert = new MySqlCommand(insertSql, connection, transaction))
        {
            AddCompanyParameters(insert, company);
            insert.Parameters.AddWithValue("@documentType", batchName);
            insert.Parameters.AddWithValue("@status", status);
            insert.Parameters.AddWithValue("@message", Limit(message, 60000));
            insert.Parameters.AddWithValue("@durationMs", Math.Max(0, durationMs));
            await insert.ExecuteNonQueryAsync(cancellationToken);
        }

        await using (var update = new MySqlCommand(updateSql, connection, transaction))
        {
            update.Parameters.AddWithValue("@processed", succeeded ? 1 : 0);
            update.Parameters.AddWithValue("@failed", succeeded ? 0 : 1);
            update.Parameters.AddWithValue("@message", Limit(message, 60000));
            update.Parameters.AddWithValue("@companyId", company.Idx);
            await update.ExecuteNonQueryAsync(cancellationToken);
        }

        await transaction.CommitAsync(cancellationToken);
    }

    public async Task FinishCompanyAsync(
        ProcessingCompany company,
        bool succeeded,
        string? error,
        CancellationToken cancellationToken)
    {
        const string sql = @"
UPDATE tblprocessingstatus
SET current_status = @status,
    last_completed_at = UTC_TIMESTAMP(),
    last_success_at = CASE WHEN @success = 1 THEN UTC_TIMESTAMP() ELSE last_success_at END,
    last_error = @error
WHERE company_id = @companyId;";

        await using var connection = _centre.CreateCentralConnection();
        await connection.OpenAsync(cancellationToken);
        await using var command = new MySqlCommand(sql, connection);
        command.Parameters.AddWithValue("@status", succeeded ? "Completed" : "Failed");
        command.Parameters.AddWithValue("@success", succeeded ? 1 : 0);
        command.Parameters.AddWithValue("@error", (object?)Limit(error, 60000) ?? DBNull.Value);
        command.Parameters.AddWithValue("@companyId", company.Idx);
        await command.ExecuteNonQueryAsync(cancellationToken);
    }

    private static void AddCompanyParameters(MySqlCommand command, ProcessingCompany company)
    {
        command.Parameters.AddWithValue("@companyId", company.Idx);
        command.Parameters.AddWithValue("@companyName", company.CompanyName);
        command.Parameters.AddWithValue("@databaseName", company.DatabaseName);
    }

    private static string? Limit(string? value, int maxLength)
        => string.IsNullOrEmpty(value) || value.Length <= maxLength
            ? value
            : value[..maxLength];
}
