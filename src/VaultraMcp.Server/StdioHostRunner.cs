using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Data;
using VaultraMcp.Core.Mcp;

namespace VaultraMcp.Server;

/// <summary>
/// Local <c>--stdio</c> MCP transport runner for Claude Desktop, Cursor, Windsurf, and Antigravity.
/// Routes all diagnostics strictly to <c>stderr</c> and suppresses host lifetime status banners
/// so <c>stdout</c> remains 100% pure MCP JSON-RPC.
/// </summary>
public static class StdioHostRunner
{
    public static async Task<int> RunAsync(string[] args, CancellationToken ct = default)
    {
        using var host = BuildHost(args, configureConfig: null, inputStream: null, outputStream: null);
        var initializer = host.Services.GetRequiredService<DbFirstSchemaInitializer>();
        await initializer.InitializeAsync(ct).ConfigureAwait(false);
        await host.RunAsync(ct).ConfigureAwait(false);
        return 0;
    }

    public static IHost BuildHost(
        string[] args,
        Action<IConfigurationBuilder>? configureConfig = null,
        Stream? inputStream = null,
        Stream? outputStream = null)
    {
        var filteredArgs = ServiceCollectionExtensions.StripCustomCliFlags(args);
        var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
        {
            Args = filteredArgs
        });

        ServiceCollectionExtensions.AddOptionalConfigFile(builder.Configuration, args);
        configureConfig?.Invoke(builder.Configuration);

        // CRITICAL: Strictly redirect ALL logs to stderr and silence ConsoleLifetime stdout banners.
        builder.Logging.ClearProviders();
        builder.Logging.AddConsole(consoleOptions =>
        {
            consoleOptions.LogToStandardErrorThreshold = LogLevel.Trace;
        });
        builder.Services.Configure<ConsoleLifetimeOptions>(o => o.SuppressStatusMessages = true);

        builder.Services.AddVaultraCoreServices(builder.Configuration);

        var mcpBuilder = builder.Services
            .AddMcpServer(options =>
            {
                options.ServerInfo = new() { Name = "vaultra", Version = VaultraVersion.Current };
                options.ServerInstructions = VaultraMcpTools.ServerInstructions;
            })
            .AddVaultraMcpTools();

        if (inputStream is not null && outputStream is not null)
        {
            mcpBuilder.WithStreamServerTransport(inputStream, outputStream);
        }
        else
        {
            mcpBuilder.WithStdioServerTransport();
        }

        return builder.Build();
    }
}
