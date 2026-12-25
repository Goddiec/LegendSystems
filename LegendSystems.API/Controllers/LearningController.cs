using LegendSystems.API.Authentication;
using Microsoft.AspNetCore.Authorization;
using Microsoft.AspNetCore.Mvc;
using MySqlConnector;

namespace LegendSystems.API.Controllers
{
    [ApiController]
    [Route("api/learning")]
    [Authorize]
    public sealed class LearningController : ControllerBase
    {
        private readonly ILogger<LearningController> _logger;
        private readonly IWebHostEnvironment _environment;

        private CompanyScope? Scope => HttpContext.Items[OperationalCompanySessions.ScopeItem] as CompanyScope;
        private string ResourceFolder => Path.Combine(_environment.ContentRootPath, "App_Data",
            "LearningResources", Scope!.Company.Id.ToString(System.Globalization.CultureInfo.InvariantCulture));

        private const long MaxUploadBytes = 500L * 1024L * 1024L;
        private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".pdf", ".mp4", ".webm", ".png", ".jpg", ".jpeg" };

        public LearningController(ILogger<LearningController> logger, IWebHostEnvironment environment)
        {
            _logger = logger;
            _environment = environment;
        }

        [HttpGet("categories")]
        [CompanyOperation("GET", "learning-access")]
        public async Task<IActionResult> GetCategories(CancellationToken cancellationToken)
        {
            if (Scope is null) return Forbid();
            const string sql = @"SELECT category_id AS categoryId, category_code AS categoryCode,
                category_name AS categoryName, description, icon, display_order AS displayOrder
                FROM tbllearningcategory WHERE is_active=1 ORDER BY display_order, category_name;";
            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var rows = new List<Dictionary<string, object?>>();
                while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadRow(reader));
                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex) { _logger.LogError(ex, "Failed to load Learning Centre categories."); return StatusCode(500, new { success = false, message = "Unable to load learning categories." }); }
        }

        [HttpGet("resources")]
        [CompanyOperation("GET", "learning-access", "categoryId", "search")]
        public async Task<IActionResult> GetResources([FromQuery] long? categoryId, [FromQuery] string? search, CancellationToken cancellationToken)
        {
            if (Scope is null) return Forbid();
            const string sql = @"SELECT r.resource_id AS resourceId, r.resource_code AS resourceCode,
                r.category_id AS categoryId, c.category_code AS categoryCode, c.category_name AS categoryName,
                r.title, r.summary, r.resource_type AS resourceType, r.file_name AS fileName,
                r.external_url AS externalUrl, r.mime_type AS mimeType, r.file_size_bytes AS fileSizeBytes,
                r.estimated_minutes AS estimatedMinutes, r.difficulty, r.version_no AS version,
                r.is_featured AS isFeatured, r.created_at AS createdAt
                FROM tbllearningresource r
                INNER JOIN tbllearningcategory c ON c.category_id=r.category_id
                WHERE r.is_published=1 AND c.is_active=1
                  AND (@CategoryId IS NULL OR r.category_id=@CategoryId)
                  AND (@Search='' OR r.title LIKE @SearchLike OR r.summary LIKE @SearchLike OR c.category_name LIKE @SearchLike)
                ORDER BY c.display_order, r.display_order, r.title;";
            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@CategoryId", categoryId.HasValue && categoryId.Value > 0 ? categoryId.Value : DBNull.Value);
                string term = (search ?? "").Trim();
                command.Parameters.AddWithValue("@Search", term);
                command.Parameters.AddWithValue("@SearchLike", $"%{term}%");
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var rows = new List<Dictionary<string, object?>>();
                while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadRow(reader));
                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex) { _logger.LogError(ex, "Failed to load Learning Centre resources."); return StatusCode(500, new { success = false, message = "Unable to load learning resources." }); }
        }

        [HttpGet("resources/{id:long}")]
        [CompanyOperation("GET", "learning-access")]
        public async Task<IActionResult> GetResource(long id, CancellationToken cancellationToken)
        {
            if (Scope is null) return Forbid();
            const string sql = @"SELECT r.resource_id AS resourceId, r.resource_code AS resourceCode,
                r.category_id AS categoryId, c.category_name AS categoryName, r.title, r.summary,
                r.resource_type AS resourceType, r.content_html AS contentHtml, r.file_name AS fileName, r.external_url AS externalUrl,
                r.mime_type AS mimeType, r.estimated_minutes AS estimatedMinutes,
                r.difficulty, r.version_no AS version, r.is_published AS isPublished
                FROM tbllearningresource r JOIN tbllearningcategory c ON c.category_id=r.category_id
                WHERE r.resource_id=@Id AND r.is_published=1 AND c.is_active=1 LIMIT 1;";
            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@Id", id);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken)) return NotFound(new { success = false, message = "Learning resource not found." });
                return Ok(new { success = true, data = ReadRow(reader) });
            }
            catch (Exception ex) { _logger.LogError(ex, "Failed to load learning resource {ResourceId}.", id); return StatusCode(500, new { success = false, message = "Unable to load learning resource." }); }
        }

        // Multipart form fields: categoryId, title, summary, resourceType, estimatedMinutes, difficulty, file
        [HttpPost("resources/upload")]
        [CompanyOperation("POST", "learning-administration", MaxBodyBytes = 525336576)]
        [Consumes("multipart/form-data")]
        [RequestSizeLimit(525336576)]
        [RequestFormLimits(MultipartBodyLengthLimit = MaxUploadBytes)]
        public async Task<IActionResult> UploadResource([FromForm] long categoryId, [FromForm] string title,
            [FromForm] string? summary, [FromForm] string? resourceType, [FromForm] int? estimatedMinutes,
            [FromForm] string? difficulty, IFormFile? file, CancellationToken cancellationToken)
        {
            if (Scope is not { ErpAdministrator: true }) return Forbid();
            if (categoryId <= 0 || string.IsNullOrWhiteSpace(title))
                return BadRequest(new { success = false, message = "Category and resource title are required." });
            if (file == null || file.Length == 0)
                return BadRequest(new { success = false, message = "Please select a file to upload." });
            if (file.Length > MaxUploadBytes)
                return BadRequest(new { success = false, message = "The file exceeds the 500 MB upload limit." });

            string extension = Path.GetExtension(file.FileName);
            if (!AllowedExtensions.Contains(extension))
                return BadRequest(new { success = false, message = "Only PDF, MP4, WEBM, PNG and JPG files are allowed." });

            string type = (resourceType ?? "").Trim().ToUpperInvariant();
            if (string.IsNullOrWhiteSpace(type))
                type = extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? "PDF" :
                       extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || extension.Equals(".webm", StringComparison.OrdinalIgnoreCase) ? "VIDEO" : "IMAGE";
            if (type != (extension.Equals(".pdf", StringComparison.OrdinalIgnoreCase) ? "PDF" :
                extension.Equals(".mp4", StringComparison.OrdinalIgnoreCase) || extension.Equals(".webm", StringComparison.OrdinalIgnoreCase) ? "VIDEO" : "IMAGE"))
                return BadRequest(new { success = false, message = "Invalid resource type." });

            string safeName = Path.GetFileName(file.FileName);
            string storedName = $"{Guid.NewGuid():N}{extension.ToLowerInvariant()}";
            string folder = ResourceFolder;
            Directory.CreateDirectory(folder);
            string fullPath = Path.Combine(folder, storedName);

            try
            {
                await using (var output = new FileStream(fullPath, FileMode.CreateNew, FileAccess.Write, FileShare.None, 81920, useAsync: true))
                    await file.CopyToAsync(output, cancellationToken);

                const string sql = @"INSERT INTO tbllearningresource
                    (category_id, resource_code, title, summary, resource_type, file_name, file_path,
                     mime_type, file_size_bytes, estimated_minutes, difficulty, is_published, is_featured,
                     display_order, published_at)
                    VALUES (@CategoryId, @Code, @Title, @Summary, @Type, @FileName, @FilePath,
                     @MimeType, @Size, @Minutes, @Difficulty, 1, 0,
                     COALESCE((SELECT max_order FROM (SELECT COALESCE(MAX(display_order),0)+1 AS max_order FROM tbllearningresource WHERE category_id=@CategoryId) x),1), NOW());";
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@CategoryId", categoryId);
                command.Parameters.AddWithValue("@Code", "LRN-" + Guid.NewGuid().ToString("N")[..12].ToUpperInvariant());
                command.Parameters.AddWithValue("@Title", title.Trim());
                command.Parameters.AddWithValue("@Summary", (object?)summary?.Trim() ?? DBNull.Value);
                command.Parameters.AddWithValue("@Type", type);
                command.Parameters.AddWithValue("@FileName", safeName);
                command.Parameters.AddWithValue("@FilePath", storedName);
                command.Parameters.AddWithValue("@MimeType", SafeMime(extension));
                command.Parameters.AddWithValue("@Size", file.Length);
                command.Parameters.AddWithValue("@Minutes", estimatedMinutes.HasValue ? estimatedMinutes.Value : DBNull.Value);
                command.Parameters.AddWithValue("@Difficulty", string.IsNullOrWhiteSpace(difficulty) ? "BEGINNER" : difficulty.Trim().ToUpperInvariant());
                await command.ExecuteNonQueryAsync(cancellationToken);
                return Ok(new { success = true, id = command.LastInsertedId, message = "Learning resource uploaded successfully." });
            }
            catch (Exception ex)
            {
                try { if (System.IO.File.Exists(fullPath)) System.IO.File.Delete(fullPath); } catch { }
                _logger.LogError(ex, "Failed to upload Learning Centre resource {Title}.", title);
                return StatusCode(500, new { success = false, message = "Unable to upload learning resource." });
            }
        }

        [HttpGet("resources/{id:long}/download")]
        [CompanyOperation("GET", "learning-access")]
        public async Task<IActionResult> DownloadResource(long id, CancellationToken cancellationToken)
        {
            if (Scope is null) return Forbid();
            const string sql = "SELECT r.file_name, r.file_path, r.mime_type FROM tbllearningresource r JOIN tbllearningcategory c ON c.category_id=r.category_id WHERE r.resource_id=@Id AND r.is_published=1 AND c.is_active=1 LIMIT 1;";
            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@Id", id);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                if (!await reader.ReadAsync(cancellationToken)) return NotFound();
                string fileName = reader.GetString("file_name");
                string storedName = reader.GetString("file_path");
                string mimeType = reader.IsDBNull(reader.GetOrdinal("mime_type")) ? "application/octet-stream" : reader.GetString("mime_type");
                await reader.CloseAsync();
                string fullPath = Path.Combine(ResourceFolder, Path.GetFileName(storedName));
                if (!System.IO.File.Exists(fullPath)) return NotFound(new { success = false, message = "The stored file could not be found." });
                Response.Headers["X-Content-Type-Options"] = "nosniff";
                return PhysicalFile(fullPath, SafeMime(Path.GetExtension(storedName)), Path.GetFileName(fileName), enableRangeProcessing: true);
            }
            catch (Exception ex) { _logger.LogError(ex, "Failed to download learning resource {ResourceId}.", id); return StatusCode(500, new { success = false, message = "Unable to download learning resource." }); }
        }

        [HttpPost("progress")]
        [CompanyOperation("POST", "learning-access", MaxBodyBytes = 16384)]
        public async Task<IActionResult> SaveProgress([FromBody] LearningProgressRequest request, CancellationToken cancellationToken)
        {
            if (Scope is null) return Forbid();
            if (request == null || request.ResourceId <= 0 || request.LastPositionSeconds < 0) return BadRequest(new { success = false, message = "Resource ID is required." });
            string userId = GetCurrentUserId();
            if (string.IsNullOrWhiteSpace(userId)) return Unauthorized(new { success = false, message = "Unable to identify the signed-in user." });
            int percent = Math.Clamp(request.ProgressPercent, 0, 100);
            string status = percent >= 100 ? "COMPLETED" : percent > 0 ? "IN_PROGRESS" : "NOT_STARTED";
            const string sql = @"INSERT INTO tbllearningprogress
                (resource_id,user_id,status,progress_percent,last_position_seconds,started_at,completed_at,last_accessed_at)
                VALUES (@ResourceId,@UserId,@Status,@Percent,@Position,
                    IF(@Percent>0,NOW(),NULL),IF(@Percent>=100,NOW(),NULL),NOW())
                ON DUPLICATE KEY UPDATE status=VALUES(status), progress_percent=VALUES(progress_percent),
                    last_position_seconds=VALUES(last_position_seconds),
                    started_at=COALESCE(started_at,IF(VALUES(progress_percent)>0,NOW(),NULL)),
                    completed_at=IF(VALUES(progress_percent)>=100,COALESCE(completed_at,NOW()),NULL),
                    last_accessed_at=NOW();";
            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using (var check = new MySqlCommand("SELECT COUNT(*) FROM tbllearningresource r JOIN tbllearningcategory c ON c.category_id=r.category_id WHERE r.resource_id=@Id AND r.is_published=1 AND c.is_active=1", connection))
                {
                    check.Parameters.AddWithValue("@Id", request.ResourceId);
                    if (Convert.ToInt64(await check.ExecuteScalarAsync(cancellationToken)) == 0) return NotFound();
                }
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@ResourceId", request.ResourceId);
                command.Parameters.AddWithValue("@UserId", userId);
                command.Parameters.AddWithValue("@Status", status);
                command.Parameters.AddWithValue("@Percent", percent);
                command.Parameters.AddWithValue("@Position", request.LastPositionSeconds.HasValue ? request.LastPositionSeconds.Value : DBNull.Value);
                await command.ExecuteNonQueryAsync(cancellationToken);
                return Ok(new { success = true, message = "Learning progress saved.", status, progressPercent = percent });
            }
            catch (Exception ex) { _logger.LogError(ex, "Failed to save learning progress for user {UserId}.", userId); return StatusCode(500, new { success = false, message = "Unable to save learning progress." }); }
        }

        [HttpGet("progress")]
        [CompanyOperation("GET", "learning-access")]
        public async Task<IActionResult> GetProgress(CancellationToken cancellationToken)
        {
            if (Scope is null) return Forbid();
            string userId = GetCurrentUserId();
            if (string.IsNullOrWhiteSpace(userId)) return Unauthorized(new { success = false, message = "Unable to identify the signed-in user." });
            const string sql = @"SELECT p.resource_id AS resourceId, r.title, p.status,
                p.progress_percent AS progressPercent, p.last_position_seconds AS lastPositionSeconds,
                p.started_at AS startedAt, p.completed_at AS completedAt, p.last_accessed_at AS lastAccessedAt
                FROM tbllearningprogress p JOIN tbllearningresource r ON r.resource_id=p.resource_id
                JOIN tbllearningcategory c ON c.category_id=r.category_id
                WHERE p.user_id=@UserId AND r.is_published=1 AND c.is_active=1 ORDER BY p.last_accessed_at DESC;";
            try
            {
                await using var connection = await OpenConnectionAsync(cancellationToken);
                await using var command = new MySqlCommand(sql, connection);
                command.Parameters.AddWithValue("@UserId", userId);
                await using var reader = await command.ExecuteReaderAsync(cancellationToken);
                var rows = new List<Dictionary<string, object?>>();
                while (await reader.ReadAsync(cancellationToken)) rows.Add(ReadRow(reader));
                return Ok(new { success = true, data = rows });
            }
            catch (Exception ex) { _logger.LogError(ex, "Failed to load learning progress for user {UserId}.", userId); return StatusCode(500, new { success = false, message = "Unable to load learning progress." }); }
        }

        private string GetCurrentUserId() => Scope?.ErpUser.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? "";

        private Task<MySqlConnection> OpenConnectionAsync(CancellationToken cancellationToken) =>
            CompanyOperationalConnection.OpenAsync(HttpContext,
                () => throw new InvalidOperationException("A central company session is required."), cancellationToken);

        private static string SafeMime(string extension) => extension.ToLowerInvariant() switch
        {
            ".pdf" => "application/pdf",
            ".mp4" => "video/mp4",
            ".webm" => "video/webm",
            ".png" => "image/png",
            ".jpg" or ".jpeg" => "image/jpeg",
            _ => "application/octet-stream"
        };

        private static Dictionary<string, object?> ReadRow(MySqlDataReader reader)
        {
            var row = new Dictionary<string, object?>(StringComparer.OrdinalIgnoreCase);
            for (int i = 0; i < reader.FieldCount; i++) row[reader.GetName(i)] = reader.IsDBNull(i) ? null : reader.GetValue(i);
            return row;
        }

        public sealed class LearningProgressRequest
        {
            public long ResourceId { get; set; }
            public int ProgressPercent { get; set; }
            public int? LastPositionSeconds { get; set; }
        }
    }
}
