using Factory.Infrastructure.Persistence;
using Factory.Module.Execution;
using Factory.Module.Projects;
using Factory.Module.Verification;
using Factory.Module.Workflow;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddHealthChecks();

var connectionString = builder.Configuration.GetConnectionString("Factory");
builder.Services.AddInfrastructure(connectionString);
builder.Services.AddProjects(connectionString);
builder.Services.AddExecution(connectionString);
builder.Services.AddVerification(connectionString);
builder.Services.AddWorkflow(connectionString);

var app = builder.Build();
app.MapHealthChecks("/health");

app.Run();
