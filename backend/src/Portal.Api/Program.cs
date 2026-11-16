var builder = WebApplication.CreateBuilder(args);
var app = builder.Build();

app.Run();

// Makes the implicit Program type visible as a public entry point so that
// WebApplicationFactory<Program> resolves in integration tests (Task 6).
public partial class Program { }
