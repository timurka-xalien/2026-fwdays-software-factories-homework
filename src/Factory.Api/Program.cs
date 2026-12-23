using Factory.Api;
using Factory.Infrastructure.Persistence;
using Factory.Module.Execution;
using Factory.Module.Projects;
using Factory.Module.Verification;
using Factory.Module.Workflow;

var app = FactoryHost.Build(args);
await app.RunAsync();

namespace Factory.Api
{
    public static class FactoryHost
    {
        public static WebApplication Build(string[] args)
        {
            var builder = WebApplication.CreateBuilder(args);
            builder.Services.AddHealthChecks();

            var connectionString = builder.Configuration.GetConnectionString("Factory");
            builder.Services.AddInfrastructure(connectionString);
            builder.Services.AddProjects(connectionString);
            builder.Services.AddExecution(connectionString);
            builder.Services.AddVerification(connectionString);
            builder.Services.AddWorkflow(connectionString);
            if (!string.IsNullOrWhiteSpace(connectionString))
            {
                builder.Services.AddHostedService<OutboxWorker>();
                if (builder.Configuration.GetValue<bool>("Factory:EnableMockExecution"))
                    builder.Services.AddHostedService<MockExecutionWorker>();
            }

            var app = builder.Build();
            app.MapHealthChecks("/health");
            return app;
        }
    }
}
