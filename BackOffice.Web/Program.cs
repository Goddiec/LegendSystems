
var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// HTTPS redirection
app.UseHttpsRedirection();

var centralWebEnabled = builder.Configuration.GetValue<bool>("CentralWeb:Enabled");
app.Use(async (context, next) =>
{
    var request = context.Request;
    if (HttpMethods.IsGet(request.Method) || HttpMethods.IsHead(request.Method))
    {
        var host = request.Host.Host;
        string? destination = null;
        if (request.Path == "/" && string.Equals(host, "admin.iqora.co.za", StringComparison.OrdinalIgnoreCase))
            destination = "/central-admin-login.html";
        else if ((request.Path == "/" || request.Path == "/login.html") &&
            (centralWebEnabled || string.Equals(host, "erp.iqora.co.za", StringComparison.OrdinalIgnoreCase)))
            destination = "/central-login.html";

        if (destination is not null)
        {
            context.Response.Headers.CacheControl = "no-store";
            context.Response.Redirect(destination);
            return;
        }
    }
    await next(context);
});

// Serve default files such as index.html
app.UseDefaultFiles();

// Serve static HTML, CSS, JavaScript, images
app.UseStaticFiles(new StaticFileOptions
{
    OnPrepareResponse = context =>
    {
        if (context.Context.Request.Path == "/js/api-config.js")
            context.Context.Response.Headers.CacheControl = "no-cache, must-revalidate";
    }
});

app.Run();
