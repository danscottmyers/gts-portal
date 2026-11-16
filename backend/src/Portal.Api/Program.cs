using Microsoft.EntityFrameworkCore;
using Portal.Api.Middleware;
using Portal.Core.Data;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddDbContext<PortalDbContext>(options =>
    options.UseNpgsql(builder.Configuration.GetConnectionString("Portal")));

var app = builder.Build();

// First in the pipeline: nothing later can throw past it, so no unhandled
// failure ever escapes as a bare 500 (design.md §9). Unmatched routes still
// fall through to the framework's plain 404 — endpoints wrap themselves in
// the envelope as they arrive (Tasks 7/9).
app.UseMiddleware<GlobalErrorMiddleware>();

app.Run();

// Makes the implicit Program type visible as a public entry point so that
// WebApplicationFactory<Program> resolves in integration tests (Task 6).
public partial class Program { }
