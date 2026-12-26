namespace VaultraMcp.Core.Common;

public static class VaultraConstants
{
    public const string DefaultNamespace = "default";
    public const string LegacyQdrantPrimaryCollection = "agent_hub_memory";
    public const string DefaultEmbeddingModelName = "BAAI/bge-small-en-v1.5";
    public const int DefaultEmbeddingDimensions = 384;
    public const string DefaultVectorDistance = "Cosine";
    public const string DefaultScope = "mcp:tools";
    public const string DefaultRepoName = "global";
    public const string DefaultSubdir = ".";
    public const string DefaultStoredBy = "vaultra";
    public const string AllowRemoteDeleteSettingKey = "allow_remote_delete";

    public const string NamespaceModeFull = "full";
    public const string NamespaceModeBrowseOnly = "browse_only";

    public const string McpBearerScheme = "VaultraMcpBearer";
    public const string McpBearerPolicy = "VaultraMcpBearerPolicy";
    public const string AdminCookieName = "vlt_admin_session";
    public const string OAuthPollCookieName = "vlt_oauth_poll";
    public const string DirectPeerIsLoopbackItemKey = "Vaultra.DirectPeerIsLoopback";
    public const string DirectPeerRemoteIpItemKey = "Vaultra.DirectPeerRemoteIp";
    public const string AdminSessionItemKey = "Vaultra.AdminSession";
    public const string McpRateLimitedItemKey = "vaultra.mcp.rate_limited";

    public static class TokenPrefixes
    {
        public const string ClientId = "vlt_client_";
        public const string ClientSecret = "vlt_sec_";
        public const string AuthCode = "vlt_code_";
        public const string AccessToken = "vlt_at_";
        public const string RefreshToken = "vlt_rt_";
        public const string PersonalAccessToken = "vlt_live_";
        public const string AdminSession = "vlt_sess_";
        public const string PollToken = "vlt_poll_";
    }

    public static class StorageProviders
    {
        public const string Sqlite = "sqlite";
        public const string Qdrant = "qdrant";
        public const string Obsidian = "obsidian";
    }

    public static class QdrantProfiles
    {
        public const string Standard = "standard";
        public const string LegacyQdrantFlat = "legacy-qdrant-flat";
    }

    public static class EmbeddingProviders
    {
        public const string Onnx = "onnx";
        public const string Ollama = "ollama";
        public const string OpenAi = "openai";
        public const string Gemini = "gemini";
        public const string None = "none";
    }

    public static class SearchModes
    {
        public const string Auto = "auto";
        public const string Hybrid = "hybrid";
        public const string Semantic = "semantic";
        public const string Lexical = "lexical";

        public static readonly IReadOnlySet<string> Valid = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Auto,
            Hybrid,
            Semantic,
            Lexical
        };
    }

    public static class MemoryCategories
    {
        public const string Blueprint = "blueprint";
        public const string Decision = "decision";
        public const string Pattern = "pattern";
        public const string Note = "note";
        public const string Reference = "reference";
        public const string Any = "any";

        public static readonly IReadOnlyList<string> DefaultAllowed =
        [
            Blueprint,
            Decision,
            Pattern,
            Note,
            Reference
        ];

        public static readonly IReadOnlyList<string> LegacyQdrantAllowed =
        [
            Blueprint,
            Decision,
            Pattern
        ];
    }

    public static class AuditCategories
    {
        public const string McpTools = "MCP Tools";
        public const string OAuth = "OAuth";
        public const string Admin = "Admin";
        public const string Mirror = "Mirror";
        public const string DeniedError = "Denied/Error";
    }

    public static class AuditOutcomes
    {
        public const string Success = "Success";
        public const string Pending = "Pending";
        public const string Denied = "Denied";
        public const string Blocked = "Blocked";
        public const string Revoked = "Revoked";
        public const string Error = "Error";
    }

    public static class SseEvents
    {
        public const string Connected = "connected";
        public const string MemoryChanged = "memory_changed";
        public const string OAuthConsentPending = "oauth_consent_pending";
        public const string OAuthConsentResolved = "oauth_consent_resolved";
        public const string TokensChanged = "tokens_changed";
        public const string SettingsChanged = "settings_changed";
        public const string MirrorSynced = "mirror_synced";
        public const string AuditEntry = "audit_entry";
    }

    public static class MemorySortModes
    {
        public const string Newest = "newest";
        public const string Oldest = "oldest";
        public const string ScoreDesc = "score_desc";
        public const string RepoAsc = "repo_asc";

        public static readonly IReadOnlySet<string> ValidListSorts = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            Newest,
            Oldest,
            RepoAsc
        };
    }

    public static class AuditSortModes
    {
        public const string Newest = "newest";
        public const string Oldest = "oldest";
        public const string LatencyDesc = "latency_desc";
        public const string LatencyAsc = "latency_asc";
    }

    public static class ErrorCodes
    {
        public const string ValidationFailed = "VALIDATION_FAILED";
        public const string SecretBlocked = "SECRET_BLOCKED";
        public const string RemoteDeleteDisabled = "REMOTE_DELETE_DISABLED";
        public const string NamespaceBrowseOnly = "NAMESPACE_BROWSE_ONLY";
        public const string NotFound = "NOT_FOUND";
        public const string Unauthorized = "UNAUTHORIZED";
        public const string Forbidden = "FORBIDDEN";
        public const string RateLimited = "RATE_LIMITED";
        public const string EmbeddingUnavailable = "EMBEDDING_UNAVAILABLE";
        public const string StorageError = "STORAGE_ERROR";
        public const string MirrorError = "MIRROR_ERROR";
        public const string Conflict = "CONFLICT";
        public const string UnsupportedOperation = "UNSUPPORTED_OPERATION";
        public const string InternalError = "INTERNAL_ERROR";
    }
}
