using FluentValidation;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using VaultraMcp.Abstractions;
using VaultraMcp.Core.Common;
using VaultraMcp.Core.Common.Mediator;
using VaultraMcp.Core.Data;
using VaultraMcp.Core.Features.Admin;
using VaultraMcp.Core.Features.Memories;
using VaultraMcp.Core.Infrastructure.Audit;
using VaultraMcp.Core.Infrastructure.Auth;
using VaultraMcp.Core.Infrastructure.Events;
using VaultraMcp.Core.Infrastructure.Mirror;
using VaultraMcp.Core.Mcp;
using VaultraMcp.Embeddings.Http;
using VaultraMcp.Embeddings.Onnx;
using VaultraMcp.Providers.Obsidian;
using VaultraMcp.Providers.Qdrant;
using VaultraMcp.Providers.Sqlite;

namespace VaultraMcp.Server;

public static class ServiceCollectionExtensions
{
    public const string QdrantHttpClientName = "vaultra-qdrant";
    public const string OllamaHttpClientName = "vaultra-ollama";
    public const string OpenAiHttpClientName = "vaultra-openai";
    public const string GeminiHttpClientName = "vaultra-gemini";

    public static VaultraOptions ResolveEffectiveOptions(IConfiguration configuration)
    {
        var opts = configuration.GetSection(VaultraOptions.SectionName).Get<VaultraOptions>() ?? new VaultraOptions();
        EmbeddingPresetCatalog.ApplyPresetIfSpecified(opts.Embedding);
        return opts;
    }

    public static IServiceCollection AddVaultraCoreServices(
        this IServiceCollection services,
        IConfiguration configuration)
    {
        services.Configure<VaultraOptions>(configuration.GetSection(VaultraOptions.SectionName));
        services.PostConfigure<VaultraOptions>(opts => EmbeddingPresetCatalog.ApplyPresetIfSpecified(opts.Embedding));

        // Built-in embedding presets for /admin/api/providers
        foreach (var preset in EmbeddingPresetCatalog.Presets)
        {
            services.AddSingleton(preset);
        }

        // --- DB-First SQLite Control Plane (EF Core + Pragma Interceptor) ---
        services.AddSingleton<SqlitePragmaConnectionInterceptor>();
        services.AddDbContextFactory<ControlPlaneDbContext>((sp, dbOpts) =>
        {
            var opts = sp.GetRequiredService<IOptions<VaultraOptions>>().Value;
            var interceptor = sp.GetRequiredService<SqlitePragmaConnectionInterceptor>();
            var connectionString = $"Data Source={opts.ControlPlaneSqlitePath};Mode=ReadWriteCreate";
            dbOpts.UseSqlite(connectionString)
                .AddInterceptors(interceptor);
        });
        services.AddSingleton<DbFirstSchemaInitializer>();
        services.AddSingleton<ControlPlaneCleanupService>();
        services.AddHostedService(sp => sp.GetRequiredService<ControlPlaneCleanupService>());

        // --- Custom Lightweight Mediator + FluentValidation ---
        services.AddScoped<IMediator, Mediator>();
        services.AddScoped(typeof(IPipelineBehavior<,>), typeof(ValidationBehavior<,>));
        services.AddValidatorsFromAssemblyContaining<SearchMemoryQueryValidator>();

        // Memory VSA Handlers
        services.AddScoped<IRequestHandler<SearchMemoryQuery, Result<MemorySearchResponseDto>>, SearchMemoryHandler>();
        services.AddScoped<IRequestHandler<ListAdminMemoriesQuery, Result<MemorySearchResponseDto>>, ListAdminMemoriesHandler>();
        services.AddScoped<IRequestHandler<StoreMemoryCommand, Result<MemoryStoreResponseDto>>, StoreMemoryHandler>();
        services.AddScoped<IRequestHandler<ForgetMemoryCommand, Result<MemoryForgetResponseDto>>, ForgetMemoryHandler>();
        services.AddScoped<IRequestHandler<DeleteAdminMemoryCommand, Result<MemoryForgetResponseDto>>, DeleteAdminMemoryHandler>();
        services.AddScoped<IRequestHandler<GetMemoryStatusQuery, Result<MemoryStatusDto>>, GetMemoryStatusHandler>();
        services.AddScoped<IRequestHandler<ListMcpMemoriesQuery, Result<MemoryListResponseDto>>, ListMcpMemoriesHandler>();
        services.AddScoped<IRequestHandler<GetMemoryByIdQuery, Result<MemoryGetResponseDto>>, GetMemoryByIdHandler>();
        services.AddScoped<IRequestHandler<ForgetMemoryBatchCommand, Result<MemoryForgetBatchResponseDto>>, ForgetMemoryBatchHandler>();
        services.AddScoped<IRequestHandler<ListMcpNamespacesQuery, Result<MemoryNamespacesResponseDto>>, ListMcpNamespacesHandler>();
        services.AddScoped<IRequestHandler<EnsureNamespaceCommand, Result<MemoryNamespaceCreateResponseDto>>, EnsureNamespaceHandler>();

        // Admin VSA Handlers
        services.AddScoped<IRequestHandler<GetOverviewQuery, Result<OverviewDto>>, GetOverviewHandler>();
        services.AddScoped<IRequestHandler<ListNamespacesQuery, Result<IReadOnlyList<MemoryNamespaceInfo>>>, ListNamespacesHandler>();
        services.AddScoped<IRequestHandler<GetProvidersSummaryQuery, Result<ProvidersSummaryDto>>, GetProvidersSummaryHandler>();
        services.AddScoped<IRequestHandler<TriggerMirrorSyncCommand, Result<MirrorSyncSummaryDto>>, TriggerMirrorSyncHandler>();
        services.AddScoped<IRequestHandler<GetClientSnippetsQuery, Result<ClientSnippetsDto>>, GetClientSnippetsHandler>();
        services.AddScoped<IRequestHandler<GetOAuthConnectorQuery, Result<OAuthConnectorDto>>, GetOAuthConnectorHandler>();
        services.AddScoped<IRequestHandler<RotateOAuthSecretCommand, Result<RotateSecretResultDto>>, RotateOAuthSecretHandler>();
        services.AddScoped<IRequestHandler<ResolveOAuthConsentCommand, Result<string>>, ResolveOAuthConsentHandler>();
        services.AddScoped<IRequestHandler<SetRemoteDeleteSettingCommand, Result<bool>>, SetRemoteDeleteSettingHandler>();
        services.AddScoped<IRequestHandler<GetTokensQuery, Result<IReadOnlyList<TokenListItemDto>>>, GetTokensHandler>();
        services.AddScoped<IRequestHandler<CreatePatCommand, Result<CreatePatResultDto>>, CreatePatHandler>();
        services.AddScoped<IRequestHandler<RevokeTokenByIdCommand, Result<Unit>>, RevokeTokenByIdHandler>();
        services.AddScoped<IRequestHandler<GetAuditLogsQuery, Result<IReadOnlyList<AuditLogItemDto>>>, GetAuditLogsHandler>();

        // --- Core Infrastructure ---
        services.AddSingleton<ISseEventBroadcaster, SseEventHub>();
        services.AddSingleton<IAuditService, AuditService>();
        services.AddSingleton<IpRateLimiter>();
        services.AddScoped<IAdminAuthService, AdminAuthService>();
        services.AddScoped<IOAuth21Service, OAuth21Service>();
        services.AddScoped<VaultraMcpTools>();

        // --- Named HttpClients with PooledConnectionLifetime & AllowAutoRedirect=false for Singleton Providers ---
        services.AddHttpClient(QdrantHttpClientName, (sp, client) =>
        {
            var qdrant = sp.GetRequiredService<IOptions<VaultraOptions>>().Value.Storage.Qdrant;
            var baseUrl = string.IsNullOrWhiteSpace(qdrant.Url) ? "http://127.0.0.1:6333" : qdrant.Url.Trim().TrimEnd('/');
            client.BaseAddress = new Uri(baseUrl + "/");
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(qdrant.TimeoutSeconds, 5, 120));
            if (!string.IsNullOrWhiteSpace(qdrant.ApiKey))
            {
                client.DefaultRequestHeaders.TryAddWithoutValidation("api-key", qdrant.ApiKey.Trim());
            }
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AllowAutoRedirect = false
        });

        services.AddHttpClient(OllamaHttpClientName, (sp, client) =>
        {
            var ollama = sp.GetRequiredService<IOptions<VaultraOptions>>().Value.Embedding.Ollama;
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(ollama.TimeoutSeconds, 5, 120));
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AllowAutoRedirect = false
        });

        services.AddHttpClient(OpenAiHttpClientName, (sp, client) =>
        {
            var openAi = sp.GetRequiredService<IOptions<VaultraOptions>>().Value.Embedding.OpenAi;
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(openAi.TimeoutSeconds, 5, 120));
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AllowAutoRedirect = false
        });

        services.AddHttpClient(GeminiHttpClientName, (sp, client) =>
        {
            var gemini = sp.GetRequiredService<IOptions<VaultraOptions>>().Value.Embedding.Gemini;
            client.Timeout = TimeSpan.FromSeconds(Math.Clamp(gemini.TimeoutSeconds, 5, 120));
        }).ConfigurePrimaryHttpMessageHandler(() => new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(2),
            AllowAutoRedirect = false
        });

        // --- Pluggable Embedding Provider (Singleton) ---
        services.AddSingleton<IEmbeddingProvider>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<VaultraOptions>>();
            var httpFactory = sp.GetRequiredService<IHttpClientFactory>();
            var loggerFactory = sp.GetRequiredService<ILoggerFactory>();

            return opts.Value.Embedding.GetNormalizedProvider() switch
            {
                VaultraConstants.EmbeddingProviders.Onnx => new OnnxLocalEmbeddingProvider(
                    opts,
                    loggerFactory.CreateLogger<OnnxLocalEmbeddingProvider>()),

                VaultraConstants.EmbeddingProviders.Ollama => new OllamaEmbeddingProvider(
                    httpFactory.CreateClient(OllamaHttpClientName),
                    opts,
                    loggerFactory.CreateLogger<OllamaEmbeddingProvider>()),

                VaultraConstants.EmbeddingProviders.OpenAi => new OpenAiCompatibleEmbeddingProvider(
                    httpFactory.CreateClient(OpenAiHttpClientName),
                    opts,
                    loggerFactory.CreateLogger<OpenAiCompatibleEmbeddingProvider>()),

                VaultraConstants.EmbeddingProviders.Gemini => new GeminiEmbeddingProvider(
                    httpFactory.CreateClient(GeminiHttpClientName),
                    opts,
                    loggerFactory.CreateLogger<GeminiEmbeddingProvider>()),

                _ => new NoneEmbeddingProvider()
            };
        });

        // --- Pluggable Primary Memory Store (Singleton) ---
        services.AddSingleton<IMemoryStore>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<VaultraOptions>>();
            var loggerFactory = sp.GetRequiredService<ILoggerFactory>();

            return opts.Value.Storage.GetNormalizedProvider() switch
            {
                VaultraConstants.StorageProviders.Qdrant => new QdrantMemoryStore(
                    sp.GetRequiredService<IHttpClientFactory>().CreateClient(QdrantHttpClientName),
                    opts,
                    loggerFactory.CreateLogger<QdrantMemoryStore>()),

                VaultraConstants.StorageProviders.Obsidian => new ObsidianMemoryStore(
                    opts,
                    sp.GetRequiredService<IEmbeddingProvider>(),
                    loggerFactory.CreateLogger<ObsidianMemoryStore>()),

                _ => new SqliteMemoryStore(
                    opts,
                    loggerFactory.CreateLogger<SqliteMemoryStore>())
            };
        });

        // --- Pluggable One-Way Mirror (Singleton) ---
        services.AddSingleton<IMemoryMirror>(sp =>
        {
            var opts = sp.GetRequiredService<IOptions<VaultraOptions>>();
            var obsidianMirror = opts.Value.Mirror.Obsidian;
            if (obsidianMirror.Enabled && !string.IsNullOrWhiteSpace(obsidianMirror.TargetPath))
            {
                return new ObsidianMemoryMirror(
                    opts,
                    sp.GetRequiredService<ILoggerFactory>().CreateLogger<ObsidianMemoryMirror>());
            }

            return new NullMemoryMirror();
        });

        return services;
    }

    public static void AddOptionalConfigFile(IConfigurationBuilder configBuilder, string[] args)
    {
        var explicitConfigPath = ExtractConfigArg(args);
        if (!string.IsNullOrWhiteSpace(explicitConfigPath))
        {
            var fullPath = Path.GetFullPath(explicitConfigPath);
            if (!File.Exists(fullPath))
            {
                throw new FileNotFoundException($"Specified config file was not found: '{fullPath}'.", fullPath);
            }

            configBuilder.AddJsonFile(fullPath, optional: false, reloadOnChange: false);
            return;
        }

        var defaultConfigPath = Path.Combine(Directory.GetCurrentDirectory(), "vaultra.json");
        if (File.Exists(defaultConfigPath))
        {
            configBuilder.AddJsonFile(defaultConfigPath, optional: true, reloadOnChange: false);
        }
    }

    public static string? ExtractConfigArg(string[] args)
    {
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--config", StringComparison.OrdinalIgnoreCase) && i + 1 < args.Length)
            {
                return args[i + 1];
            }

            if (args[i].StartsWith("--config=", StringComparison.OrdinalIgnoreCase))
            {
                return args[i]["--config=".Length..];
            }
        }

        return null;
    }

    public static string[] StripCustomCliFlags(string[] args)
    {
        var result = new List<string>(args.Length);
        for (var i = 0; i < args.Length; i++)
        {
            if (string.Equals(args[i], "--stdio", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (string.Equals(args[i], "--config", StringComparison.OrdinalIgnoreCase))
            {
                i++; // skip value
                continue;
            }

            if (args[i].StartsWith("--config=", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            result.Add(args[i]);
        }

        return result.ToArray();
    }
}
