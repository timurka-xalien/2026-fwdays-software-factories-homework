using Factory.Module.Execution.Contracts;

namespace Factory.Api;

// Settings of the controller itself, shared by the server and the commands.
internal static class FactoryConfiguration
{
    // appsettings.json is read from beside the controller, so it works from any current directory.
    public static HostApplicationBuilderSettings HostSettings() => new() { ContentRootPath = AppContext.BaseDirectory };

    public static string DataDirectory(IConfiguration configuration) =>
        configuration["Factory:DataDirectory"] ?? Path.Combine(
            Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData,
                Environment.SpecialFolderOption.Create), "factory");

    // Only for an agent installed somewhere unusual.
    public static AgentExecutables Agents(IConfiguration configuration) =>
        new(configuration["Factory:ClaudeCodeExecutable"]);
}
