using System.Buffers;
using System.Diagnostics;
using System.IO.Compression;
using System.Security.Cryptography;
using LegendSystems.API.Authentication;
using MySqlConnector;

namespace LegendSystems.API.Services;

internal sealed class CompanyBackupException(string message) : InvalidOperationException(message);

internal static class CompanyBackupExport
{
    internal const long DefaultMaximumBytes = 8L * 1024 * 1024 * 1024;

    internal static async Task<(FileStream Archive, string Sha256)> CreateAsync(
        string executable, MySqlConnectionStringBuilder installation, string database,
        long maximumBytes, CancellationToken ct)
    {
        if (maximumBytes <= 0 || !Path.IsPathFullyQualified(executable) || !File.Exists(executable) ||
            Path.GetFileName(executable) is not ("mysqldump" or "mysqldump.exe"))
            throw new CompanyBackupException("Configure a trusted mysqldump executable and a positive backup size limit.");
        if (!System.Text.RegularExpressions.Regex.IsMatch(database, @"\A[A-Za-z0-9_]{1,64}\z") ||
            database.ToLowerInvariant() is "mysql" or "sys" or "information_schema" or "performance_schema" or "backoffice_auth" or "dataprocessingcentre")
            throw new CompanyBackupException("The selected database is unavailable for company backup.");
        if (installation.Server is not ("127.0.0.1" or "::1" or "localhost") && installation.SslMode != MySqlSslMode.VerifyFull)
            throw new CompanyBackupException("Remote company backups require verified MySQL TLS.");
        if (!string.IsNullOrEmpty(installation.CertificateFile) ||
            !string.IsNullOrEmpty(installation.CertificateThumbprint) ||
            !string.IsNullOrEmpty(installation.TlsCipherSuites))
            throw new CompanyBackupException("The backup client requires PEM client certificates and supported TLS settings.");

        string tlsMode = installation.SslMode switch
        {
            MySqlSslMode.Disabled => "DISABLED",
            MySqlSslMode.Preferred => "PREFERRED",
            MySqlSslMode.Required => "REQUIRED",
            MySqlSslMode.VerifyCA => "VERIFY_CA",
            MySqlSslMode.VerifyFull => "VERIFY_IDENTITY",
            _ => throw new CompanyBackupException("The installation TLS mode is unsupported by the backup client.")
        };
        string temporaryId = Guid.NewGuid().ToString("N");
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true
        };
        foreach (string argument in new[]
        {
            "--no-defaults", "--protocol=TCP", $"--host={installation.Server}", $"--port={installation.Port}",
            $"--user={installation.UserID}", $"--ssl-mode={tlsMode}", "--single-transaction", "--quick",
            "--skip-lock-tables", "--no-tablespaces", "--set-gtid-purged=OFF", "--hex-blob",
            "--skip-column-statistics", "--routines", "--events", "--triggers"
        })
            start.ArgumentList.Add(argument);
        if (!string.IsNullOrEmpty(installation.SslCa)) start.ArgumentList.Add($"--ssl-ca={installation.SslCa}");
        if (!string.IsNullOrEmpty(installation.SslCert)) start.ArgumentList.Add($"--ssl-cert={installation.SslCert}");
        if (!string.IsNullOrEmpty(installation.SslKey)) start.ArgumentList.Add($"--ssl-key={installation.SslKey}");
        if (!string.IsNullOrEmpty(installation.TlsVersion)) start.ArgumentList.Add($"--tls-version={installation.TlsVersion}");
        start.ArgumentList.Add("--");
        start.ArgumentList.Add(database);
        start.Environment.Clear();
        foreach (string name in new[] { "SystemRoot", "WINDIR", "TEMP", "TMP", "TMPDIR", "LANG" })
            if (Environment.GetEnvironmentVariable(name) is { } value)
                start.Environment[name] = value;
        start.Environment["MYSQL_PWD"] = installation.Password;
        start.Environment["MYSQL_TEST_LOGIN_FILE"] = Path.Combine(Path.GetTempPath(), "bo-no-login-" + temporaryId);

        var file = new FileStream(Path.Combine(Path.GetTempPath(), "bo-backup-" + temporaryId),
            FileMode.CreateNew, FileAccess.ReadWrite, FileShare.None, 64 * 1024,
            FileOptions.Asynchronous | FileOptions.SequentialScan | FileOptions.DeleteOnClose);
        try
        {
            using var process = Process.Start(start)
                ?? throw new CompanyBackupException("The backup client could not be started.");
            start.Environment.Remove("MYSQL_PWD");
            // Drain diagnostics without retaining them. Client errors can contain server-side details.
            var drain = process.StandardError.BaseStream.CopyToAsync(Stream.Null, ct);
            try
            {
                long bytes;
                await using (var archive = new GZipStream(file, CompressionLevel.Fastest, leaveOpen: true))
                    bytes = await CopyBoundedAsync(process.StandardOutput.BaseStream, archive, maximumBytes, ct);
                await process.WaitForExitAsync(ct);
                await drain;
                if (process.ExitCode != 0 || bytes == 0)
                    throw new CompanyBackupException("The backup client failed. Check the configured MySQL privileges and TLS settings.");
            }
            finally
            {
                if (!process.HasExited)
                {
                    process.Kill(entireProcessTree: true);
                    await process.WaitForExitAsync(CancellationToken.None);
                }
                try { await drain; }
                catch (OperationCanceledException) when (ct.IsCancellationRequested) { }
            }
            file.Position = 0;
            string sha256 = Convert.ToHexString(await SHA256.HashDataAsync(file, ct));
            file.Position = 0;
            return (file, sha256);
        }
        catch
        {
            await file.DisposeAsync();
            throw;
        }
    }

    private static async Task<long> CopyBoundedAsync(Stream source, Stream destination, long limit, CancellationToken ct)
    {
        byte[] buffer = ArrayPool<byte>.Shared.Rent(64 * 1024);
        long total = 0;
        try
        {
            int read;
            while ((read = await source.ReadAsync(buffer.AsMemory(), ct)) != 0)
            {
                if (read > limit - total)
                    throw new CompanyBackupException("The backup exceeded the configured size limit.");
                await destination.WriteAsync(buffer.AsMemory(0, read), ct);
                total += read;
            }
            return total;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }
}
