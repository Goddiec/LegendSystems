var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

// Redirect the root URL to the existing login page.
app.MapGet("/", () => Results.Redirect("/login.html"));

// Serve HTML, CSS, JavaScript and other static files.
app.UseStaticFiles();

app.Run();