using System.Drawing;
using Windows.Data.Pdf;
using Windows.Storage.Streams;
using System.Drawing.Printing;
using Microsoft.AspNetCore.Server.Kestrel.Core;

var builder = WebApplication.CreateBuilder(args);
builder.WebHost.ConfigureKestrel(o => { o.Listen(System.Net.IPAddress.Loopback, 18865); o.Limits.MaxRequestBodySize = 30 * 1024 * 1024; });
var origins = builder.Configuration.GetSection("AllowedOrigins").Get<string[]>() ?? [];


builder.Services.AddCors(o => o.AddDefaultPolicy(p => p.WithOrigins(origins).WithMethods("GET", "POST").WithHeaders("Content-Type", "X-BackOffice-Print")));
var app = builder.Build();
app.Use(async (ctx, next) => {
    if (ctx.Request.Host.Host != "127.0.0.1" || !origins.Contains(ctx.Request.Headers.Origin.ToString(), StringComparer.Ordinal)) { ctx.Response.StatusCode = 403; return; }
    if (HttpMethods.IsOptions(ctx.Request.Method) && ctx.Request.Headers["Access-Control-Request-Private-Network"] == "true") ctx.Response.Headers["Access-Control-Allow-Private-Network"] = "true";
    await next();
});
app.UseCors();
app.Use(async (ctx, next) => {
    if (ctx.Request.Path == "/print" && (!HttpMethods.IsPost(ctx.Request.Method) || ctx.Request.Headers["X-BackOffice-Print"] != "1" || !ctx.Request.HasJsonContentType())) { ctx.Response.StatusCode = 403; return; }
    await next();
});
app.MapGet("/printers", () => {
    var defaultName = new PrinterSettings().PrinterName;
    return PrinterSettings.InstalledPrinters.Cast<string>().Select(n => new { name = n, displayName = n, isDefault = n == defaultName }).ToArray();
});
var gate = new SemaphoreSlim(1);
app.MapPost("/print", async (PrintJob job) => {
    if (job.Copies is < 1 or > 99 || !PrinterSettings.InstalledPrinters.Cast<string>().Contains(job.Printer, StringComparer.Ordinal)) return Results.BadRequest(new { message = "Invalid printer or copies." });

    byte[] pdf;
    try { pdf = Convert.FromBase64String(job.PdfBase64 ?? ""); } catch (FormatException) { return Results.BadRequest(new { message = "Invalid PDF encoding." }); }
    if (pdf.Length > 20 * 1024 * 1024 || !pdf.AsSpan().StartsWith("%PDF-"u8)) return Results.BadRequest(new { message = "Invalid or oversized PDF." });
    if (!await gate.WaitAsync(0)) return Results.Conflict(new { message = "Another print job is running." });
    try
    {
        using var stream = new InMemoryRandomAccessStream();
        using (var writer = new DataWriter(stream))
        {
            writer.WriteBytes(pdf);
            await writer.StoreAsync();
            await writer.FlushAsync();
            writer.DetachStream();
        }
        stream.Seek(0);
        var document = await PdfDocument.LoadFromStreamAsync(stream);
        if (document.PageCount == 0 || document.PageCount > 200)
            return Results.BadRequest(new { message = "PDF must contain 1 to 200 pages." });
        // Render one page at a time; print copies in document order.
        using var print = new PrintDocument();
        print.PrinterSettings.PrinterName = job.Printer;
        if (!print.PrinterSettings.IsValid) return Results.BadRequest(new { message = "Printer unavailable." });
        print.PrinterSettings.Copies = 1;
        print.DocumentName = "Legend Systems Customer Document";
        print.PrintController = new StandardPrintController();
        uint index = 0;
        int copy = 0;
        print.PrintPage += (_, e) => {
            using var page = document.GetPage(index);
            using var imageStream = new InMemoryRandomAccessStream();
            // Windows PDF rendering is asynchronous; run it on a worker to avoid blocking a UI context.
            Task.Run(async () => {
                var size = page.Size;
                double scale = Math.Min(300.0 / 96.0, 3500.0 / Math.Max(size.Width, size.Height));
                await page.RenderToStreamAsync(imageStream, new PdfPageRenderOptions
                {
                    DestinationWidth = (uint)Math.Max(1, Math.Round(size.Width * scale)),
                    DestinationHeight = (uint)Math.Max(1, Math.Round(size.Height * scale))
                });
            }).GetAwaiter().GetResult();
            imageStream.Seek(0);
            using var managed = imageStream.AsStreamForRead();
            using var image = Image.FromStream(managed);
            var area = e.PageSettings.PrintableArea;
            float scale = Math.Min(area.Width / image.Width, area.Height / image.Height);
            float width = image.Width * scale, height = image.Height * scale;
            // Graphics origin is the printer's hard margin when OriginAtMargins is false.
            e.Graphics!.DrawImage(image, new RectangleF((area.Width - width) / 2, (area.Height - height) / 2, width, height));
            if (++index == document.PageCount) { index = 0; copy++; }
            e.HasMorePages = copy < job.Copies;
        };
        await Task.Run(() => print.Print());
        return Results.Ok(new { success = true });
    }
    catch (Exception ex)
    {
        app.Logger.LogError(ex, "Local print submission failed");
        return Results.Problem("Print submission failed. Check the Windows printer queue before retrying.");
    }
    finally { gate.Release(); }
});
Console.WriteLine("Legend Systems Print Agent ready. Printer discovery is automatic for approved ERP origins.");
app.Run();
record PrintJob(string Printer, int Copies, string PdfBase64);
