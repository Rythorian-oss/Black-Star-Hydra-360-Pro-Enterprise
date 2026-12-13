using BlackStarHydra360.Backup;
using BlackStarHydra360.Cache;
using BlackStarHydra360.Core.Caching;
using BlackStarHydra360.Mode;
using BlackStarHydra360.Model;
using System.Buffers;
using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading.Channels;

namespace BlackStarHydra360.Auditors;

/// <summary>
/// Bounded parallel regex scanner ("Grep/Scout" phase) with lock-free rule snapshots,
/// pooled line buffers, span-based matching, and zero-disk-I/O in-memory scanning for repair verification.
/// </summary>
public sealed class GrepAuditor : IDisposable
{
    private const long MaxFileSize = 10 * 1024 * 1024;
    private const long MaxRulePackSize = 5 * 1024 * 1024;
    private const int ReadBufferSize = 65_536;
    private const int InitialLineBufferSize = 1024;
    private const int MaxAnalyzableLineLength = 32_768;
    private const int MaxSnippetLength = 120;
    private const int BinaryProbeLength = 4096;

    public event Action<IssueModel>? IssueFound;

    private static readonly UTF8Encoding Utf8NoBom = new(encoderShouldEmitUTF8Identifier: false);

    private static readonly JsonSerializerOptions CachedJsonOptions = new()
    {
        PropertyNameCaseInsensitive = true,
        ReadCommentHandling = JsonCommentHandling.Skip,
        AllowTrailingCommas = true
    };

    private static readonly HttpClient SharedHttpClient = CreateSharedHttpClient();

    private static readonly Regex StringLiteralExtractor = new(
        @"""([^""\\]*(?:\\.[^""\\]*)*)""|'([^'\\]*(?:\\.[^'\\]*)*)'",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex PcreNamedGroupRegex = new(
        @"\(\?P<([A-Za-z_][A-Za-z0-9_]*)>",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex PcreNamedBackrefRegex = new(
        @"\(\?P=([A-Za-z_][A-Za-z0-9_]*)\)",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    private static readonly Regex TomlBlockSplitter = new(
        @"(?m)^\s*\[\[rules\]\]\s*$",
        RegexOptions.Compiled | RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    private static readonly FrozenSet<string> ExcludedDirs =
        new[] { "bin", "obj", ".git", ".vs", ".idea", "packages", "node_modules", "TestResults" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> SkippedMinifiedSuffixes =
        new[] { ".min.js", ".min.css", ".bundle.js", ".map" }
            .ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> NonEventIdentifierSuffixes =
        new[]
        {
            "Count", "Total", "Index", "Length", "Size", "Offset", "Duration",
            "Elapsed", "Score", "Amount", "Sum", "Balance", "Bytes", "Text",
            "Output", "Result", "Capacity", "Position", "Width", "Height",
            "Counter", "Value", "Progress", "Step", "Delay", "Timeout",
            "Weight", "Price", "Cost", "Rate"
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly FrozenSet<string> PlaceholderSecretMarkers =
        new[]
        {
            "changeme", "example", "placeholder", "your_api_key", "your-api-key",
            "your_secret", "your-secret", "your_token", "your-token", "dummy",
            "sample", "replace_me", "replace-me", "todo", "redacted", "xxxxxxxx", "********"
        }.ToFrozenSet(StringComparer.OrdinalIgnoreCase);

    private static readonly Regex SecretAssignmentRegex = new(
        """(?i)["']?(?<key>[A-Za-z_][A-Za-z0-9_.-]*)["']?\s*(?:=|:)\s*["'](?<value>[^"']+)["']""",
        RegexOptions.CultureInvariant,
        TimeSpan.FromMilliseconds(250));

    private static readonly StringComparison PathComparison =
        OperatingSystem.IsWindows() || OperatingSystem.IsMacOS()
            ? StringComparison.OrdinalIgnoreCase
            : StringComparison.Ordinal;

    private static readonly StringComparer PathComparer =
        StringComparer.FromComparison(PathComparison);

    private readonly AuditCacheManager _cache;
    private readonly HydraLayeredCache? _layeredCache;
    private readonly bool _ownsCache;
    private readonly object _rulesSync = new();
    private readonly List<AuditRule> _activeRules = [];
    private AuditRule[] _rulesSnapshot = [];
    private bool _hasPathRules;
    private string _rulesFingerprint = string.Empty;
    private int _disposed;

    private static readonly AuditRule[] BuiltInRules =
    [
        // Security
        new("SEC001", "Hardcoded credential candidate", "Security Risk", IssueSeverity.Critical,
            @"(?i)\b(password|passwd|pwd|secret|client_secret|api[_-]?key|access[_-]?token|refresh[_-]?token|auth[_-]?token|private[_-]?key|signing[_-]?key|encryption[_-]?key)\b\s*(=|:)\s*[""'][^""']{6,}[""']",
            "Replace hardcoded credential with secure configuration or environment variable.", true),
        new("SEC002", "Connection string with credential", "Security Risk", IssueSeverity.Critical,
            @"(?i)(Server|Data Source|Host)\s*=.*?(Password|Pwd)\s*=\s*[^;""'\s]+",
            "Move connection string to appsettings or environment variable.", true),
        new("SEC003", "AWS access key candidate", "Security Risk", IssueSeverity.Critical,
            @"\b(AKIA|ASIA)[0-9A-Z]{16}\b",
            "Remove AWS access key from source code.", true),
        new("SEC004", "Private key embedded", "Security Risk", IssueSeverity.Critical,
            @"-----BEGIN (RSA |EC |OPENSSH |DSA |PGP )?PRIVATE KEY-----",
            "Remove embedded private key — load from secure store.", true),
        new("SEC005", "JWT token candidate", "Security Risk", IssueSeverity.Critical,
            @"\beyJ[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\.[A-Za-z0-9_-]{10,}\b",
            "Remove JWT token from source code.", true),
        new("SEC013", "Process execution candidate", "Security Risk", IssueSeverity.Warning,
            @"(?i)\b(Process\.Start|ProcessStartInfo|cmd\.exe|powershell\.exe|pwsh\.exe)\b",
            "Validate and sanitize all process execution inputs.", false),
        new("SEC014", "Dynamic SQL candidate", "Security Risk", IssueSeverity.Warning,
            @"(?i)\b(SELECT\s+.+\s+FROM|INSERT\s+INTO|UPDATE\s+\w+\s+SET|DELETE\s+FROM)\b.{0,120}(\+|\$\{|string\.Concat)",
            "Use parameterized queries instead of string concatenation.", true),
        // Code Quality
        new("QUAL001", "TODO marker", "Unfinished Code", IssueSeverity.Warning,
            @"(?i)(?://|/\*+)\s*.*?\bTODO\b", "Complete or remove TODO marker.", false),
        new("QUAL002", "FIXME marker", "Unfinished Code", IssueSeverity.Warning,
            @"(?i)(?://|/\*+)\s*.*?\bFIXME\b", "Fix or remove FIXME marker.", false),
        new("QUAL003", "HACK marker", "Unfinished Code", IssueSeverity.Warning,
            @"(?i)(?://|/\*+)\s*.*?\bHACK\b", "Remove hack and implement proper solution.", false),
        new("QUAL004", "NotImplementedException", "Unfinished Code", IssueSeverity.Critical,
            @"\bthrow\s+new\s+(?:System\.)?NotImplementedException\b", "Implement the method or use NotSupportedException.", false),
        new("QUAL005", "Console.WriteLine in production", "Debug Code", IssueSeverity.Warning,
            @"(?i)\bConsole\.WriteLine\b", "Remove Console.WriteLine or wrap in #if DEBUG.", true),
        new("QUAL006", "Debug.WriteLine in production", "Debug Code", IssueSeverity.Info,
            @"(?i)\bDebug\.WriteLine\b", "Remove debug output or use proper logger.", true),
        // Error Handling
        new("QUAL007", "Empty catch block", "Error Handling", IssueSeverity.Critical,
            @"\bcatch(?:\s*\([^)]*\))?\s*\{\s*\}", "Add proper error handling or logging in catch block.", true),
        new("QUAL008", "Catch with silent swallow", "Error Handling", IssueSeverity.Warning,
            @"\bcatch(?:\s*\([^)]*\))?\s*\{\s*(?:/\*.*?\*/|//.*)\s*\}", "Log the exception instead of silently swallowing.", true),
        // Memory Leaks & Performance
        new("LEAK001", "Event handler subscription without unsubscribe", "Memory Leak", IssueSeverity.Warning,
            @"(?i)(?:\.|this\.)([A-Za-z_]\w*)\s*\+=\s*(?!\s*(?:[0-9""'+\-\[(]|true\b|false\b|null\b))",
            "Unsubscribe event handler in Dispose to prevent memory leaks.", false),
        new("LEAK002", "Timer created without Dispose", "Memory Leak", IssueSeverity.Warning,
            @"(?i)\bnew\s+(?:System\.(?:Windows\.Forms|Timers|Threading)\.)?Timer\s*(?:\(|\{)",
            "Dispose timer in container's Dispose method.", false),
        new("LEAK003", "Bitmap created without using/Dispose", "Memory Leak", IssueSeverity.Warning,
            @"(?i)\bnew\s+(?:System\.Drawing\.)?Bitmap\s*\(",
            "Wrap Bitmap in using statement or dispose explicitly.", false),
        new("PERF010", "Forced GC.Collect() call", "Memory Heap", IssueSeverity.Warning,
            @"\bGC\.Collect\s*\(", "Remove forced GC.Collect() and let generational GC manage collection.", true),
        new("PERF011", "Blocking Thread.Sleep call", "Performance Bottleneck", IssueSeverity.Warning,
            @"\bThread\.Sleep\s*\(", "Use Task.Delay() in async workflows to avoid thread starvation.", false),
    ];

    /// <summary><!-- scaffold -->Scaffold documentation for property LoadedRuleCount.</summary>
    public int LoadedRuleCount => Volatile.Read(ref _rulesSnapshot).Length;

    /// <summary><!-- scaffold -->Scaffold documentation for property Cache.</summary>
    public AuditCacheManager Cache => _cache;

    private static HttpClient CreateSharedHttpClient()
    {
        var handler = new SocketsHttpHandler
        {
            PooledConnectionLifetime = TimeSpan.FromMinutes(5),
            PooledConnectionIdleTimeout = TimeSpan.FromMinutes(2),
            MaxConnectionsPerServer = 8
        };

        var client = new HttpClient(handler, disposeHandler: true)
        {
            Timeout = TimeSpan.FromSeconds(45),
            MaxResponseContentBufferSize = MaxRulePackSize
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd("BlackStarHydra360/1.0");
        return client;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for constructor GrepAuditor.</summary>
    /// <param name="sharedCache"><!-- scaffold -->Scaffold documentation for AuditCacheManager? parameter sharedCache.</param>
    /// <param name="externalRulesDirectory"><!-- scaffold -->Scaffold documentation for string? parameter externalRulesDirectory.</param>
    /// <param name="sharedLayeredCache"><!-- scaffold -->Scaffold documentation for HydraLayeredCache? parameter sharedLayeredCache.</param>
    public GrepAuditor(
        AuditCacheManager? sharedCache = null,
        string? externalRulesDirectory = null,
        HydraLayeredCache? sharedLayeredCache = null)
    {
        _layeredCache = sharedLayeredCache;
        if (sharedCache is not null)
        {
            _cache = sharedCache;
            _ownsCache = false;
        }
        else
        {
            _cache = new AuditCacheManager();
            _ownsCache = true;
        }

        _activeRules.AddRange(BuiltInRules);
        PublishRuleSnapshotLocked();

        string rulesDir = externalRulesDirectory
            ?? Path.Combine(AppContext.BaseDirectory, "Rules", "Grep");

        if (Directory.Exists(rulesDir))
        {
            LoadRulesFromDirectory(rulesDir);
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method SyncOnlineRulePackAsync.</summary>
    /// <param name="rawRuleFileUrl"><!-- scaffold -->Scaffold documentation for string parameter rawRuleFileUrl.</param>
    /// <param name="localFileName"><!-- scaffold -->Scaffold documentation for string parameter localFileName.</param>
    /// <param name="rulesDirectory"><!-- scaffold -->Scaffold documentation for string? parameter rulesDirectory.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;int&gt; result.</returns>
    public async Task<int> SyncOnlineRulePackAsync(
        string rawRuleFileUrl,
        string localFileName,
        string? rulesDirectory = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(rawRuleFileUrl);
        ArgumentException.ThrowIfNullOrWhiteSpace(localFileName);

        if (!Uri.TryCreate(rawRuleFileUrl, UriKind.Absolute, out Uri? ruleUri) ||
            (ruleUri.Scheme != Uri.UriSchemeHttps && ruleUri.Scheme != Uri.UriSchemeHttp))
        {
            throw new ArgumentException($"Rule pack URL must be an absolute HTTP or HTTPS URI: '{rawRuleFileUrl}'", nameof(rawRuleFileUrl));
        }

        string safeFileName = Path.GetFileName(localFileName);
        if (string.IsNullOrWhiteSpace(safeFileName) ||
            !string.Equals(safeFileName, localFileName, StringComparison.Ordinal))
        {
            throw new ArgumentException($"Local rule pack file name must not contain directory segments: '{localFileName}'", nameof(localFileName));
        }

        string targetDir = PathHelper.SanitizePath(
            rulesDirectory ?? Path.Combine(AppContext.BaseDirectory, "Rules", "Grep"));
        Directory.CreateDirectory(targetDir);

        string content = await SharedHttpClient.GetStringAsync(ruleUri, ct).ConfigureAwait(false);
        if (Encoding.UTF8.GetByteCount(content) > MaxRulePackSize)
            throw new InvalidDataException($"Downloaded Grep rule pack '{rawRuleFileUrl}' exceeds maximum allowed size ({MaxRulePackSize} bytes).");

        string savePath = Path.Combine(targetDir, safeFileName);
        string tempFileName = string.Concat(
            Path.GetFileNameWithoutExtension(safeFileName),
            ".",
            Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture),
            ".tmp",
            Path.GetExtension(safeFileName));
        string tempPath = Path.Combine(targetDir, tempFileName);

        try
        {
            await File.WriteAllTextAsync(tempPath, content, Utf8NoBom, ct).ConfigureAwait(false);
            ct.ThrowIfCancellationRequested();

            int loaded = LoadRulesFromFile(tempPath);
            if (loaded == 0)
                throw new InvalidDataException($"Downloaded Grep rule pack '{rawRuleFileUrl}' did not contain any valid rules.");

            _cache.Clear();
            File.Move(tempPath, savePath, overwrite: true);
            return loaded;
        }
        finally
        {
            try
            {
                if (File.Exists(tempPath))
                    File.Delete(tempPath);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warning($"Could not remove temporary Grep rule pack '{tempPath}'.", ex);
            }
        }
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method LoadRulesFromDirectory.</summary>
    /// <param name="directoryPath"><!-- scaffold -->Scaffold documentation for string parameter directoryPath.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the int result.</returns>
    public int LoadRulesFromDirectory(string directoryPath)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(directoryPath);

        string cleanDir = PathHelper.SanitizePath(directoryPath);
        if (!Directory.Exists(cleanDir))
            return 0;

        List<string> ruleFiles =
        [
            .. Directory.EnumerateFiles(cleanDir, "*.*", SearchOption.AllDirectories)
                .Where(static f => f.EndsWith(".json", StringComparison.OrdinalIgnoreCase) ||
                                   f.EndsWith(".toml", StringComparison.OrdinalIgnoreCase))
        ];
        ruleFiles.Sort(PathComparer);

        int added = 0;
        foreach (string file in ruleFiles)
        {
            added += LoadRulesFromFile(file);
        }

        AppLogger.Info(string.Create(
            CultureInfo.InvariantCulture,
            $"GrepAuditor total active rules: {LoadedRuleCount} ({added} rules loaded from external packs)"));
        return added;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method LoadRulesFromFile.</summary>
    /// <param name="filePath"><!-- scaffold -->Scaffold documentation for string parameter filePath.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the int result.</returns>
    public int LoadRulesFromFile(string filePath)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(filePath);

        string cleanFile = PathHelper.SanitizePath(filePath);
        FileInfo info = new(cleanFile);
        if (!info.Exists || info.Length is 0 or > MaxRulePackSize)
            return 0;

        int loaded = 0;
        try
        {
            string text = File.ReadAllText(cleanFile);

            if (cleanFile.EndsWith(".json", StringComparison.OrdinalIgnoreCase))
            {
                List<ExternalRuleDto>? dtos = DeserializeExternalRuleDtos(text);
                if (dtos is not null)
                {
                    foreach (ExternalRuleDto dto in dtos)
                    {
                        if (TryAddRule(
                            dto.RuleId ?? dto.Id,
                            dto.Name,
                            dto.Category,
                            dto.Severity,
                            dto.Pattern ?? dto.Regex,
                            dto.SuggestedFix,
                            dto.IsFixable,
                            dto.Path))
                        {
                            loaded++;
                        }
                    }
                }
            }
            else if (cleanFile.EndsWith(".toml", StringComparison.OrdinalIgnoreCase))
            {
                string[] blocks = TomlBlockSplitter.Split(text);
                for (int i = 1; i < blocks.Length; i++)
                {
                    ReadOnlySpan<char> block = blocks[i].AsSpan();
                    string id = ExtractTomlValue(block, "id");
                    string desc = ExtractTomlValue(block, "description");
                    string regex = ExtractTomlValue(block, "regex");
                    string pathPattern = ExtractTomlValue(block, "path");
                    string severity = ExtractTomlValue(block, "severity");

                    if (!string.IsNullOrWhiteSpace(id) &&
                        TryAddRule(
                            id.ToUpperInvariant(),
                            desc,
                            "Secret / Security",
                            string.IsNullOrWhiteSpace(severity) ? "Critical" : severity,
                            regex,
                            "Remove exposed secret and rotate credentials immediately.",
                            false,
                            pathPattern))
                    {
                        loaded++;
                    }
                }
            }
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or JsonException or RegexMatchTimeoutException)
        {
            AppLogger.Warning($"Failed to load external rule pack: {cleanFile}", ex);
        }

        return loaded;
    }

    private static List<ExternalRuleDto>? DeserializeExternalRuleDtos(string json)
    {
        using JsonDocument doc = JsonDocument.Parse(json, new JsonDocumentOptions
        {
            CommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        });

        if (doc.RootElement.ValueKind is JsonValueKind.Array)
        {
            return doc.RootElement.Deserialize<List<ExternalRuleDto>>(CachedJsonOptions);
        }

        if (doc.RootElement.ValueKind is JsonValueKind.Object &&
            doc.RootElement.TryGetProperty("rules", out JsonElement rulesElem) &&
            rulesElem.ValueKind is JsonValueKind.Array)
        {
            return rulesElem.Deserialize<List<ExternalRuleDto>>(CachedJsonOptions);
        }

        return null;
    }

    private static string NormalizeRegexPattern(string rawPattern)
    {
        string normalized = PcreNamedGroupRegex.Replace(rawPattern, "(?<$1>");
        normalized = PcreNamedBackrefRegex.Replace(normalized, "\\k<$1>");
        normalized = normalized
            .Replace("[[:alnum:]]", "[\\p{L}\\p{N}]", StringComparison.Ordinal)
            .Replace("[[:alpha:]]", "[\\p{L}]", StringComparison.Ordinal)
            .Replace("[[:digit:]]", "[0-9]", StringComparison.Ordinal)
            .Replace("[[:lower:]]", "[\\p{Ll}]", StringComparison.Ordinal)
            .Replace("[[:upper:]]", "[\\p{Lu}]", StringComparison.Ordinal)
            .Replace("[[:space:]]", "[\\s]", StringComparison.Ordinal)
            .Replace("[[:blank:]]", "[ \\t]", StringComparison.Ordinal)
            .Replace("[[:xdigit:]]", "[A-Fa-f0-9]", StringComparison.Ordinal)
            .Replace("[[:word:]]", "[\\w]", StringComparison.Ordinal);
        return normalized;
    }

    private bool TryAddRule(
        string? id,
        string? name,
        string? category,
        string? severity,
        string? pattern,
        string? suggestedFix,
        bool isFixable,
        string? pathPattern = null)
    {
        if (string.IsNullOrWhiteSpace(id) ||
            (string.IsNullOrWhiteSpace(pattern) && string.IsNullOrWhiteSpace(pathPattern)))
        {
            return false;
        }

        try
        {
            IssueSeverity parsedSeverity = severity?.Trim() switch
            {
                { } s when s.Equals("critical", StringComparison.OrdinalIgnoreCase) ||
                           s.Equals("high", StringComparison.OrdinalIgnoreCase) ||
                           s.Equals("error", StringComparison.OrdinalIgnoreCase) => IssueSeverity.Critical,
                { } s when s.Equals("warning", StringComparison.OrdinalIgnoreCase) ||
                           s.Equals("medium", StringComparison.OrdinalIgnoreCase) => IssueSeverity.Warning,
                _ => IssueSeverity.Info
            };

            const RegexOptions externalRegexOptions = RegexOptions.Compiled | RegexOptions.CultureInvariant;

            Regex? compiledPattern = string.IsNullOrWhiteSpace(pattern)
                ? null
                : _cache.GetOrAddRegex(NormalizeRegexPattern(pattern), externalRegexOptions);
            Regex? compiledPathPattern = string.IsNullOrWhiteSpace(pathPattern)
                ? null
                : _cache.GetOrAddRegex(NormalizeRegexPattern(pathPattern), externalRegexOptions);

            AuditRule rule = new(
                id,
                string.IsNullOrWhiteSpace(name) ? id : name,
                string.IsNullOrWhiteSpace(category) ? "External Rule" : category,
                parsedSeverity,
                compiledPattern,
                compiledPathPattern,
                string.IsNullOrWhiteSpace(suggestedFix) ? "Review and remediate flagged pattern." : suggestedFix,
                isFixable);

            lock (_rulesSync)
            {
                int existingIndex = _activeRules.FindIndex(
                    existing => existing.RuleId.Equals(id, StringComparison.OrdinalIgnoreCase));
                if (existingIndex >= 0)
                    _activeRules[existingIndex] = rule;
                else
                    _activeRules.Add(rule);

                PublishRuleSnapshotLocked();
            }

            return true;
        }
        catch (ArgumentException ex)
        {
            AppLogger.Warning($"Skipping invalid Grep rule '{id}': {ex.Message}", ex);
            return false;
        }
    }

    private void PublishRuleSnapshotLocked()
    {
        AuditRule[] snapshot = [.. _activeRules];
        bool hasPathRules = false;
        for (int i = 0; i < snapshot.Length; i++)
        {
            if (snapshot[i].PathRegex is not null)
            {
                hasPathRules = true;
                break;
            }
        }

        Volatile.Write(ref _hasPathRules, hasPathRules);
        Volatile.Write(ref _rulesSnapshot, snapshot);

        StringBuilder ruleSet = new();
        foreach (AuditRule rule in snapshot.OrderBy(static item => item.RuleId, StringComparer.Ordinal))
        {
            ruleSet.Append(rule.RuleId).Append('\0')
                .Append(rule.Name).Append('\0')
                .Append(rule.Category).Append('\0')
                .Append((int)rule.Severity).Append('\0')
                .Append(rule.Regex?.ToString()).Append('\0')
                .Append(rule.PathRegex?.ToString()).Append('\0')
                .Append(rule.SuggestedFix).Append('\0')
                .Append(rule.IsFixable).Append('\n');
        }

        string fingerprint = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(ruleSet.ToString())));
        Volatile.Write(ref _rulesFingerprint, fingerprint);
    }

    private static string ExtractTomlValue(ReadOnlySpan<char> block, string key)
    {
        int lineStart = 0;
        while (lineStart <= block.Length)
        {
            int relNewline = block[lineStart..].IndexOf('\n');
            int lineEnd = relNewline >= 0 ? lineStart + relNewline : block.Length;
            ReadOnlySpan<char> line = TrimTrailingCarriageReturn(block[lineStart..lineEnd]).TrimStart();

            if (line.StartsWith(key, StringComparison.Ordinal))
            {
                ReadOnlySpan<char> afterKey = line[key.Length..].TrimStart();
                if (!afterKey.IsEmpty && afterKey[0] == '=')
                {
                    int eqOffsetInBlock = lineEnd - afterKey.Length + 1;
                    ReadOnlySpan<char> valueTail = block[eqOffsetInBlock..].TrimStart();

                    if (valueTail.StartsWith("'''", StringComparison.Ordinal))
                    {
                        ReadOnlySpan<char> inner = valueTail[3..];
                        int closeIdx = inner.IndexOf("'''", StringComparison.Ordinal);
                        return closeIdx >= 0 ? inner[..closeIdx].ToString() : string.Empty;
                    }

                    if (valueTail.StartsWith("\"\"\"", StringComparison.Ordinal))
                    {
                        ReadOnlySpan<char> inner = valueTail[3..];
                        int closeIdx = FindUnescapedTripleDoubleQuoteIndex(inner);
                        return closeIdx >= 0 ? inner[..closeIdx].ToString() : string.Empty;
                    }

                    if (!valueTail.IsEmpty && valueTail[0] == '"')
                    {
                        ReadOnlySpan<char> inner = valueTail[1..];
                        int closeIdx = FindUnescapedDoubleQuoteIndex(inner);
                        return closeIdx >= 0 ? inner[..closeIdx].ToString() : string.Empty;
                    }

                    if (!valueTail.IsEmpty && valueTail[0] == '\'')
                    {
                        ReadOnlySpan<char> inner = valueTail[1..];
                        int closeIdx = inner.IndexOf('\'');
                        return closeIdx >= 0 ? inner[..closeIdx].ToString() : string.Empty;
                    }
                }
            }

            if (relNewline < 0)
                break;
            lineStart = lineEnd + 1;
        }

        return string.Empty;
    }

    private static int FindUnescapedDoubleQuoteIndex(ReadOnlySpan<char> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (c is '\r' or '\n')
                return -1;
            if (c == '\\')
            {
                i++;
                continue;
            }
            if (c == '"')
                return i;
        }

        return -1;
    }

    private static int FindUnescapedTripleDoubleQuoteIndex(ReadOnlySpan<char> span)
    {
        for (int i = 0; i < span.Length; i++)
        {
            char c = span[i];
            if (c == '\\')
            {
                i++;
                continue;
            }
            if (c == '"' && i + 2 < span.Length && span[i + 1] == '"' && span[i + 2] == '"')
                return i;
        }

        return -1;
    }

    /// <summary>
    /// Fast in-memory text scan without disk I/O or event broadcasting (used by RepairEngine).
    /// </summary>
    public List<IssueModel> ScanTextInMemory(string virtualFilePath, string content, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);
        if (string.IsNullOrEmpty(content))
            return [];

        AuditRule[] rules = Volatile.Read(ref _rulesSnapshot);
        List<IssueModel> issues = [];
        ReadOnlySpan<char> span = content.AsSpan();
        int lineNumber = 0;
        LineScanState state = new();

        int lineStart = 0;
        for (int i = 0; i <= span.Length; i++)
        {
            if (i < span.Length && span[i] != '\n')
                continue;

            ct.ThrowIfCancellationRequested();
            lineNumber++;
            ReadOnlySpan<char> currentLine = TrimTrailingCarriageReturn(span.Slice(lineStart, i - lineStart));
            ScanLineWithState(currentLine, virtualFilePath, lineNumber, rules, issues, ref state, emitEvents: false, ct);
            lineStart = i + 1;
        }

        return issues;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ScanTargetAsync.</summary>
    /// <param name="rawTargetPath"><!-- scaffold -->Scaffold documentation for string parameter rawTargetPath.</param>
    /// <param name="mode"><!-- scaffold -->Scaffold documentation for AuditMode parameter mode.</param>
    /// <param name="progress"><!-- scaffold -->Scaffold documentation for IProgress&lt;(string file, int processed, int total)&gt;? parameter progress.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;IssueModel&gt;&gt; result.</returns>
    public async Task<List<IssueModel>> ScanTargetAsync(
        string rawTargetPath,
        AuditMode mode,
        IProgress<(string file, int processed, int total)>? progress = null,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(rawTargetPath);

        string cleanPath = PathHelper.SanitizePath(rawTargetPath);

        if (File.Exists(cleanPath))
        {
            if (IsGeneratedSourceFile(cleanPath))
                return [];

            progress?.Report((cleanPath, 0, 1));
            List<IssueModel> issues = await ScanFileAsync(cleanPath, ct).ConfigureAwait(false);
            progress?.Report((cleanPath, 1, 1));
            return issues;
        }

        if (Directory.Exists(cleanPath))
        {
            return await ScanDirectoryAsync(cleanPath, mode, progress, ct).ConfigureAwait(false);
        }

        throw new FileNotFoundException($"Target path does not exist: '{cleanPath}'");
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ScanFileAsync.</summary>
    /// <param name="rawFilePath"><!-- scaffold -->Scaffold documentation for string parameter rawFilePath.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;IssueModel&gt;&gt; result.</returns>
    public Task<List<IssueModel>> ScanFileAsync(string rawFilePath, CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);
        ArgumentException.ThrowIfNullOrWhiteSpace(rawFilePath);

        string filePath = PathHelper.SanitizePath(rawFilePath);
        return Task.Run(() => ScanFileCoreAsync(filePath, ct), ct);
    }

    private async Task<List<IssueModel>> ScanFileCoreAsync(string filePath, CancellationToken ct)
    {
        AuditRule[] rules = Volatile.Read(ref _rulesSnapshot);
        string optionsHash = Volatile.Read(ref _rulesFingerprint);
        string cacheTag = $"GrepScan:{optionsHash}";
        if (_cache.TryGetCachedIssues(filePath, cacheTag, out List<IssueModel> cached))
        {
            Action<IssueModel>? cachedHandler = IssueFound;
            if (cachedHandler is not null)
            {
                foreach (IssueModel issue in cached)
                    cachedHandler(issue);
            }
            return cached;
        }

        FileAuditCacheLookup persistentLookup = new(string.Empty, null);
        if (_layeredCache is not null)
        {
            persistentLookup = await _layeredCache.TryGetFileIssuesAsync(
                filePath,
                "GrepScan",
                optionsHash,
                ct).ConfigureAwait(false);
            if (persistentLookup.Issues is { } persistentIssues)
            {
                List<IssueModel> restoredIssues = [.. persistentIssues];
                _cache.SetCachedIssues(filePath, cacheTag, restoredIssues);
                Action<IssueModel>? cachedHandler = IssueFound;
                if (cachedHandler is not null)
                {
                    foreach (IssueModel issue in restoredIssues)
                        cachedHandler(issue);
                }
                return restoredIssues;
            }
        }

        List<IssueModel> issues = [];
        try
        {
            FileInfo info = new(filePath);
            if (!info.Exists)
                return issues;

            if (Volatile.Read(ref _hasPathRules))
            {
                string normalizedPath = filePath.Replace('\\', '/');
                Action<IssueModel>? pathHandler = IssueFound;

                foreach (AuditRule rule in rules)
                {
                    if (rule.PathRegex is not { } pathRegex)
                        continue;

                    try
                    {
                        if (!pathRegex.IsMatch(normalizedPath))
                            continue;
                    }
                    catch (RegexMatchTimeoutException ex)
                    {
                        AppLogger.Warning($"Path regex timed out for rule '{rule.RuleId}' on '{filePath}'.", ex);
                        continue;
                    }

                    IssueModel pathIssue = new()
                    {
                        RuleId = rule.RuleId,
                        FilePath = filePath,
                        LineNumber = 1,
                        Column = 1,
                        Category = rule.Category,
                        Description = $"{rule.Name}: file path matches the configured rule.",
                        Severity = rule.Severity,
                        CodeSnippet = Path.GetFileName(filePath),
                        SuggestedFix = rule.SuggestedFix,
                        IsFixable = rule.IsFixable,
                        IssueType = "Grep"
                    };
                    issues.Add(pathIssue);
                    pathHandler?.Invoke(pathIssue);
                }
            }

            if (info.Length is 0 or > MaxFileSize || IsSkippedMinifiedFile(filePath))
            {
                _cache.SetCachedIssues(filePath, cacheTag, issues);
                await PersistFileIssuesAsync(filePath, optionsHash, persistentLookup, issues, ct).ConfigureAwait(false);
                return issues;
            }

            using FileStream stream = new(
                filePath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.ReadWrite,
                bufferSize: ReadBufferSize,
                FileOptions.SequentialScan);

            if (IsBinaryOrMinifiedStream(stream))
            {
                _cache.SetCachedIssues(filePath, cacheTag, issues);
                await PersistFileIssuesAsync(filePath, optionsHash, persistentLookup, issues, ct).ConfigureAwait(false);
                return issues;
            }

            stream.Position = 0;
            using StreamReader reader = new(
                stream,
                Encoding.UTF8,
                detectEncodingFromByteOrderMarks: true,
                bufferSize: ReadBufferSize,
                leaveOpen: true);

            ScanReaderLines(reader, filePath, rules, issues, ct);
            _cache.SetCachedIssues(filePath, cacheTag, issues);
            await PersistFileIssuesAsync(filePath, optionsHash, persistentLookup, issues, ct).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        {
            AppLogger.Warning($"GrepAuditor could not scan {filePath}", ex);
        }

        return issues;
    }

    private ValueTask PersistFileIssuesAsync(
        string filePath,
        string optionsHash,
        FileAuditCacheLookup lookup,
        IReadOnlyList<IssueModel> issues,
        CancellationToken ct) =>
        _layeredCache is not null && !string.IsNullOrWhiteSpace(lookup.ContentHash)
            ? _layeredCache.SetFileIssuesAsync(filePath, "GrepScan", optionsHash, lookup.ContentHash, issues, ct)
            : ValueTask.CompletedTask;

    private void ScanReaderLines(
        StreamReader reader,
        string filePath,
        AuditRule[] rules,
        List<IssueModel> issues,
        CancellationToken ct)
    {
        char[] readBuffer = ArrayPool<char>.Shared.Rent(ReadBufferSize);
        char[] lineBuffer = ArrayPool<char>.Shared.Rent(InitialLineBufferSize);
        int lineLength = 0;
        bool lineTruncated = false;
        int lineNumber = 0;
        LineScanState state = new();

        try
        {
            int charsRead;
            while ((charsRead = reader.Read(readBuffer, 0, readBuffer.Length)) > 0)
            {
                ct.ThrowIfCancellationRequested();
                int segmentStart = 0;

                for (int i = 0; i < charsRead; i++)
                {
                    if (readBuffer[i] != '\n')
                        continue;

                    if (!lineTruncated)
                    {
                        AppendLineSegment(
                            readBuffer.AsSpan(segmentStart, i - segmentStart),
                            ref lineBuffer,
                            ref lineLength,
                            ref lineTruncated);
                    }

                    lineNumber++;
                    ReadOnlySpan<char> currentLine = TrimTrailingCarriageReturn(lineBuffer.AsSpan(0, lineLength));
                    ScanLineWithState(currentLine, filePath, lineNumber, rules, issues, ref state, emitEvents: true, ct);

                    lineLength = 0;
                    lineTruncated = false;
                    segmentStart = i + 1;
                }

                if (!lineTruncated)
                {
                    AppendLineSegment(
                        readBuffer.AsSpan(segmentStart, charsRead - segmentStart),
                        ref lineBuffer,
                        ref lineLength,
                        ref lineTruncated);
                }
            }

            if (lineLength > 0)
            {
                lineNumber++;
                ReadOnlySpan<char> currentLine = TrimTrailingCarriageReturn(lineBuffer.AsSpan(0, lineLength));
                ScanLineWithState(currentLine, filePath, lineNumber, rules, issues, ref state, emitEvents: true, ct);
            }
        }
        finally
        {
            ArrayPool<char>.Shared.Return(readBuffer, clearArray: true);
            ArrayPool<char>.Shared.Return(lineBuffer, clearArray: true);
        }
    }

    private static void AppendLineSegment(
        ReadOnlySpan<char> segment,
        ref char[] lineBuffer,
        ref int lineLength,
        ref bool lineTruncated)
    {
        if (segment.IsEmpty || lineTruncated)
            return;

        int remainingBudget = MaxAnalyzableLineLength - lineLength;
        if (remainingBudget <= 0)
        {
            lineTruncated = true;
            return;
        }

        ReadOnlySpan<char> slice = segment;
        if (slice.Length > remainingBudget)
        {
            slice = slice[..remainingBudget];
            lineTruncated = true;
        }

        int requiredLength = lineLength + slice.Length;
        if (requiredLength > lineBuffer.Length)
        {
            int nextSize = Math.Min(MaxAnalyzableLineLength, Math.Max(requiredLength, lineBuffer.Length * 2));
            char[] expandedBuffer = ArrayPool<char>.Shared.Rent(nextSize);
            lineBuffer.AsSpan(0, lineLength).CopyTo(expandedBuffer);
            ArrayPool<char>.Shared.Return(lineBuffer, clearArray: true);
            lineBuffer = expandedBuffer;
        }

        slice.CopyTo(lineBuffer.AsSpan(lineLength));
        lineLength = requiredLength;
    }

    private static ReadOnlySpan<char> TrimTrailingCarriageReturn(ReadOnlySpan<char> line) =>
        !line.IsEmpty && line[^1] == '\r' ? line[..^1] : line;

    private void ScanLineWithState(
        ReadOnlySpan<char> lineSpan,
        string filePath,
        int lineNumber,
        AuditRule[] rules,
        List<IssueModel> issues,
        ref LineScanState state,
        bool emitEvents,
        CancellationToken ct)
    {
        if (lineSpan.Length > MaxAnalyzableLineLength)
            lineSpan = lineSpan[..MaxAnalyzableLineLength];

        bool lineStartsInBlockComment = state.InsideBlockComment;
        UpdateBlockCommentState(lineSpan, ref state.InsideBlockComment);

        ReadOnlySpan<char> trimmedSpan = lineSpan.Trim();
        if (trimmedSpan.IsEmpty)
            return;

        if (!lineStartsInBlockComment)
        {
            UpdateConditionalCompilationState(trimmedSpan, ref state);
        }

        if (IsRuleDefinitionLine(trimmedSpan))
            return;

        string? trimmedLine = null;
        string? sourceLine = null;
        MatchCollection? stringLiterals = null;
        int? unquotedLineCommentIndex = null;
        Action<IssueModel>? issueHandler = emitEvents ? IssueFound : null;

        foreach (AuditRule rule in rules)
        {
            ct.ThrowIfCancellationRequested();
            if (state.InsideDebugOnlyBlock && rule.RuleId.Equals("QUAL005", StringComparison.OrdinalIgnoreCase))
                continue;

            if (rule.Regex is not { } regex)
                continue;

            try
            {
                var matches = regex.EnumerateMatches(lineSpan);
                while (matches.MoveNext())
                {
                    var match = matches.Current;

                    if (IsCodePatternRule(rule.RuleId))
                    {
                        sourceLine ??= lineSpan.ToString();
                        stringLiterals ??= StringLiteralExtractor.Matches(sourceLine);
                        if (IsMatchInsideStringLiteral(stringLiterals, match.Index))
                            continue;
                    }

                    if (!IsCommentMarkerRule(rule.RuleId))
                    {
                        if (IsIndexInsideBlockComment(lineSpan, lineStartsInBlockComment, match.Index))
                            continue;

                        unquotedLineCommentIndex ??= FindUnquotedLineCommentIndex(lineSpan);
                        if (unquotedLineCommentIndex.Value >= 0 && unquotedLineCommentIndex.Value < match.Index)
                            break;
                    }

                    trimmedLine ??= trimmedSpan.ToString();
                    if (IsVerifiedFalsePositive(rule, trimmedLine))
                        continue;

                    string matchText = lineSpan.Slice(match.Index, match.Length).Trim().ToString();
                    string snippet = BuildContextSnippet(trimmedLine, matchText);

                    IssueModel issue = new()
                    {
                        RuleId = rule.RuleId,
                        FilePath = filePath,
                        LineNumber = lineNumber,
                        Column = match.Index + 1,
                        Category = rule.Category,
                        Description = string.Create(CultureInfo.InvariantCulture, $"{rule.Name}: '{matchText}'"),
                        Severity = rule.Severity,
                        CodeSnippet = snippet,
                        SuggestedFix = rule.SuggestedFix,
                        IsFixable = rule.IsFixable,
                        IssueType = "Grep"
                    };
                    issues.Add(issue);
                    issueHandler?.Invoke(issue);
                    break;
                }
            }
            catch (RegexMatchTimeoutException ex)
            {
                AppLogger.Warning($"Regex timed out for rule '{rule.RuleId}' at {filePath}:{lineNumber}.", ex);
            }
        }
    }

    private static bool IsCommentMarkerRule(string ruleId) =>
        ruleId.Equals("QUAL001", StringComparison.OrdinalIgnoreCase) ||
        ruleId.Equals("QUAL002", StringComparison.OrdinalIgnoreCase) ||
        ruleId.Equals("QUAL003", StringComparison.OrdinalIgnoreCase);

    private static bool IsCodePatternRule(string ruleId) =>
        ruleId is "QUAL004" or "QUAL005" or "QUAL006" or "LEAK001" or
            "PERF010" or "PERF011" or "SEC013";

    private static bool IsMatchInsideStringLiteral(MatchCollection stringLiterals, int matchIndex)
    {
        foreach (Match literal in stringLiterals)
        {
            if (matchIndex >= literal.Index && matchIndex < literal.Index + literal.Length)
                return true;
        }

        return false;
    }

    private static string BuildContextSnippet(string trimmedLine, string matchText)
    {
        if (trimmedLine.Length <= MaxSnippetLength)
            return trimmedLine;

        int matchPos = trimmedLine.IndexOf(matchText, StringComparison.Ordinal);
        if (matchPos < 0)
            return string.Concat(trimmedLine.AsSpan(0, MaxSnippetLength), "...");

        int start = Math.Max(0, matchPos - 24);
        int length = Math.Min(MaxSnippetLength, trimmedLine.Length - start);
        ReadOnlySpan<char> window = trimmedLine.AsSpan(start, length);
        return start > 0
            ? string.Concat("...", window, start + length < trimmedLine.Length ? "..." : string.Empty)
            : string.Concat(window, "...");
    }

    private static void UpdateConditionalCompilationState(
        ReadOnlySpan<char> trimmed,
        ref LineScanState state)
    {
        if (trimmed.IsEmpty || trimmed[0] != '#')
            return;

        if (HasDirectiveKeyword(trimmed, "#if"))
        {
            ReadOnlySpan<char> condition = StripDirectiveComment(trimmed[3..]).Trim();
            bool debugCondition = condition.Equals("DEBUG", StringComparison.Ordinal);
            state.PushConditionalFrame(state.InsideDebugOnlyBlock);
            state.InsideDebugOnlyBlock |= debugCondition;
            return;
        }

        if (HasDirectiveKeyword(trimmed, "#elif"))
        {
            if (state.TryPeekParentDebugOnly(out bool parentDebugOnly))
            {
                ReadOnlySpan<char> condition = StripDirectiveComment(trimmed[5..]).Trim();
                bool debugCondition = condition.Equals("DEBUG", StringComparison.Ordinal);
                state.InsideDebugOnlyBlock = parentDebugOnly || debugCondition;
            }
            return;
        }

        if (HasDirectiveKeyword(trimmed, "#else"))
        {
            if (state.TryPeekParentDebugOnly(out bool parentDebugOnly))
                state.InsideDebugOnlyBlock = parentDebugOnly;
            return;
        }

        if (HasDirectiveKeyword(trimmed, "#endif") &&
            state.TryPopParentDebugOnly(out bool restoredDebugOnly))
        {
            state.InsideDebugOnlyBlock = restoredDebugOnly;
        }
    }

    private static bool HasDirectiveKeyword(ReadOnlySpan<char> trimmed, ReadOnlySpan<char> keyword)
    {
        if (!trimmed.StartsWith(keyword, StringComparison.Ordinal))
            return false;

        if (trimmed.Length == keyword.Length)
            return true;

        char next = trimmed[keyword.Length];
        return char.IsWhiteSpace(next) || next is '(' or '/';
    }

    private static ReadOnlySpan<char> StripDirectiveComment(ReadOnlySpan<char> directiveTail)
    {
        int lineCommentIndex = directiveTail.IndexOf("//", StringComparison.Ordinal);
        if (lineCommentIndex >= 0)
            directiveTail = directiveTail[..lineCommentIndex];

        int blockCommentIndex = directiveTail.IndexOf("/*", StringComparison.Ordinal);
        if (blockCommentIndex >= 0)
            directiveTail = directiveTail[..blockCommentIndex];

        return directiveTail;
    }

    private static void UpdateBlockCommentState(ReadOnlySpan<char> line, ref bool insideBlockComment)
    {
        bool inString = false;
        bool inChar = false;
        bool isVerbatim = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];

            if (insideBlockComment)
            {
                if (c == '*' && i + 1 < line.Length && line[i + 1] == '/')
                {
                    insideBlockComment = false;
                    i++;
                }
                continue;
            }

            if (inString)
            {
                if (isVerbatim)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                            i++;
                        else
                            inString = false;
                    }
                }
                else if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (inChar)
            {
                if (c == '\\')
                    i++;
                else if (c == '\'')
                    inChar = false;
                continue;
            }

            if (c == '@' && i + 1 < line.Length && line[i + 1] == '"')
            {
                inString = true;
                isVerbatim = true;
                i++;
            }
            else if (c == '"')
            {
                inString = true;
                isVerbatim = false;
            }
            else if (c == '\'')
            {
                inChar = true;
            }
            else if (c == '/' && i + 1 < line.Length)
            {
                char next = line[i + 1];
                if (next == '/')
                    return;
                if (next == '*')
                {
                    insideBlockComment = true;
                    i++;
                }
            }
        }
    }

    private static bool IsIndexInsideBlockComment(
        ReadOnlySpan<char> line,
        bool startsInsideBlockComment,
        int targetIndex)
    {
        bool insideBlockComment = startsInsideBlockComment;
        bool inString = false;
        bool inChar = false;
        bool isVerbatim = false;
        int limit = Math.Min(targetIndex, line.Length);

        for (int i = 0; i < limit; i++)
        {
            char c = line[i];

            if (insideBlockComment)
            {
                if (c == '*' && i + 1 < line.Length && line[i + 1] == '/')
                {
                    insideBlockComment = false;
                    i++;
                }
                continue;
            }

            if (inString)
            {
                if (isVerbatim)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                            i++;
                        else
                            inString = false;
                    }
                }
                else if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (inChar)
            {
                if (c == '\\')
                    i++;
                else if (c == '\'')
                    inChar = false;
                continue;
            }

            if (c == '@' && i + 1 < line.Length && line[i + 1] == '"')
            {
                inString = true;
                isVerbatim = true;
                i++;
            }
            else if (c == '"')
            {
                inString = true;
                isVerbatim = false;
            }
            else if (c == '\'')
            {
                inChar = true;
            }
            else if (c == '/' && i + 1 < line.Length)
            {
                char next = line[i + 1];
                if (next == '/')
                    return false;
                if (next == '*')
                {
                    insideBlockComment = true;
                    i++;
                }
            }
        }

        return insideBlockComment;
    }

    private static int FindUnquotedLineCommentIndex(ReadOnlySpan<char> line)
    {
        bool inString = false;
        bool inChar = false;
        bool isVerbatim = false;

        for (int i = 0; i < line.Length; i++)
        {
            char c = line[i];

            if (inString)
            {
                if (isVerbatim)
                {
                    if (c == '"')
                    {
                        if (i + 1 < line.Length && line[i + 1] == '"')
                            i++;
                        else
                            inString = false;
                    }
                }
                else if (c == '\\')
                {
                    i++;
                }
                else if (c == '"')
                {
                    inString = false;
                }
                continue;
            }

            if (inChar)
            {
                if (c == '\\')
                    i++;
                else if (c == '\'')
                    inChar = false;
                continue;
            }

            if (c == '@' && i + 1 < line.Length && line[i + 1] == '"')
            {
                inString = true;
                isVerbatim = true;
                i++;
            }
            else if (c == '"')
            {
                inString = true;
                isVerbatim = false;
            }
            else if (c == '\'')
            {
                inChar = true;
            }
            else if (c == '/' && i + 1 < line.Length)
            {
                char next = line[i + 1];
                if (next == '/')
                    return i;
                if (next == '*')
                {
                    int closeOffset = line[(i + 2)..].IndexOf("*/", StringComparison.Ordinal);
                    if (closeOffset < 0)
                        return -1;
                    i += 2 + closeOffset + 1;
                }
            }
        }

        return -1;
    }

    private struct LineScanState
    {
        private Stack<bool>? _conditionalFrames;
        public bool InsideBlockComment;
        public bool InsideDebugOnlyBlock;

        public void PushConditionalFrame(bool parentIsDebugOnly)
        {
            _conditionalFrames ??= new Stack<bool>(4);
            _conditionalFrames.Push(parentIsDebugOnly);
        }

        public readonly bool TryPeekParentDebugOnly(out bool parentIsDebugOnly)
        {
            if (_conditionalFrames is { Count: > 0 })
            {
                parentIsDebugOnly = _conditionalFrames.Peek();
                return true;
            }

            parentIsDebugOnly = false;
            return false;
        }

        public readonly bool TryPopParentDebugOnly(out bool restoredDebugOnly)
        {
            if (_conditionalFrames is { Count: > 0 })
            {
                restoredDebugOnly = _conditionalFrames.Pop();
                return true;
            }

            restoredDebugOnly = false;
            return false;
        }
    }

    private static bool IsVerifiedFalsePositive(AuditRule rule, string trimmedLine)
    {
        if ((rule.RuleId.Equals("GENERIC-API-KEY", StringComparison.OrdinalIgnoreCase) ||
             rule.RuleId.Equals("HASHICORP-TF-PASSWORD", StringComparison.OrdinalIgnoreCase) ||
             rule.RuleId.Equals("KUBERNETES-SECRET-YAML", StringComparison.OrdinalIgnoreCase)) &&
            !LooksLikeHighEntropyCredentialAssignment(trimmedLine))
        {
            return true;
        }

        if (rule.RuleId.Equals("GENERIC-API-KEY", StringComparison.OrdinalIgnoreCase) ||
            rule.Category.Contains("Secret", StringComparison.OrdinalIgnoreCase) ||
            rule.Category.Contains("Security", StringComparison.OrdinalIgnoreCase))
        {
            if (trimmedLine.StartsWith("using ", StringComparison.Ordinal) ||
                trimmedLine.StartsWith("//", StringComparison.Ordinal) ||
                trimmedLine.Contains("stackalloc ", StringComparison.Ordinal) ||
                trimmedLine.Contains("CancellationToken", StringComparison.Ordinal))
            {
                return true;
            }

            if (rule.RuleId.StartsWith("SEC00", StringComparison.OrdinalIgnoreCase) ||
                rule.RuleId.Equals("GENERIC-API-KEY", StringComparison.OrdinalIgnoreCase))
            {
                MatchCollection literals = StringLiteralExtractor.Matches(trimmedLine);
                if (literals.Count > 0)
                {
                    bool hasRealSecretLiteral = false;
                    foreach (Match lit in literals)
                    {
                        string val = lit.Groups[1].Success ? lit.Groups[1].Value : lit.Groups[2].Value;
                        if (val.Length >= 8 &&
                            !val.Contains(' ') &&
                            !val.StartsWith("http://", StringComparison.OrdinalIgnoreCase) &&
                            !val.StartsWith("https://", StringComparison.OrdinalIgnoreCase) &&
                            !val.StartsWith("${", StringComparison.Ordinal) &&
                            !val.StartsWith("{{", StringComparison.Ordinal) &&
                            !val.Contains("[REDACTED", StringComparison.OrdinalIgnoreCase) &&
                            !IsPlaceholderSecret(val))
                        {
                            hasRealSecretLiteral = true;
                            break;
                        }
                    }

                    if (!hasRealSecretLiteral)
                        return true;
                }
            }
        }

        if (rule.RuleId.Equals("SEC014", StringComparison.OrdinalIgnoreCase))
        {
            if (trimmedLine.StartsWith("//", StringComparison.Ordinal) ||
                trimmedLine.Contains(".Select(", StringComparison.Ordinal) ||
                trimmedLine.Contains("Select-Object", StringComparison.OrdinalIgnoreCase) ||
                trimmedLine.StartsWith("@\"", StringComparison.Ordinal))
            {
                return true;
            }
        }

        if (rule.RuleId.Equals("LEAK001", StringComparison.OrdinalIgnoreCase))
        {
            if (trimmedLine.StartsWith("//", StringComparison.Ordinal) ||
                trimmedLine.StartsWith("/*", StringComparison.Ordinal) ||
                trimmedLine.StartsWith('*'))
            {
                return true;
            }

            int plusEqualsIdx = trimmedLine.IndexOf("+=", StringComparison.Ordinal);
            if (plusEqualsIdx > 0)
            {
                ReadOnlySpan<char> lhs = trimmedLine.AsSpan(0, plusEqualsIdx).TrimEnd();
                int lastDot = lhs.LastIndexOf('.');
                ReadOnlySpan<char> memberName = lastDot >= 0 ? lhs[(lastDot + 1)..] : lhs;
                if (IsLikelyNonEventMemberName(memberName))
                    return true;
            }
        }

        if (rule.RuleId.Equals("LEAK002", StringComparison.OrdinalIgnoreCase) ||
            rule.RuleId.Equals("LEAK003", StringComparison.OrdinalIgnoreCase))
        {
            if (trimmedLine.StartsWith("//", StringComparison.Ordinal) ||
                trimmedLine.StartsWith("using ", StringComparison.Ordinal) ||
                trimmedLine.StartsWith("await using ", StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    private static bool LooksLikeHighEntropyCredentialAssignment(string line)
    {
        if (line.Contains("x:Key", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("PasswordChanged", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("KeyProvider", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("token_type_ids", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("keyLength", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("keySize", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("KeyLength", StringComparison.OrdinalIgnoreCase) ||
            line.Contains("KeySize", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        Match assignment = SecretAssignmentRegex.Match(line);
        if (!assignment.Success)
            return false;

        string key = assignment.Groups["key"].Value;
        string value = assignment.Groups["value"].Value;
        if (!ContainsCredentialTerm(key) ||
            key.EndsWith("Name", StringComparison.OrdinalIgnoreCase) ||
            key.EndsWith("Type", StringComparison.OrdinalIgnoreCase) ||
            key.EndsWith("Id", StringComparison.OrdinalIgnoreCase) ||
            key.EndsWith("Ids", StringComparison.OrdinalIgnoreCase) ||
            key.EndsWith("Provider", StringComparison.OrdinalIgnoreCase) ||
            IsPlaceholderSecret(value) ||
            value.Length < 20)
        {
            return false;
        }

        Span<int> frequencies = stackalloc int[128];
        foreach (char character in value)
        {
            if (character >= frequencies.Length)
                return false;
            frequencies[character]++;
        }

        double entropy = 0;
        foreach (int frequency in frequencies)
        {
            if (frequency == 0)
                continue;

            double probability = (double)frequency / value.Length;
            entropy -= probability * Math.Log2(probability);
        }

        return entropy >= 3.25;
    }

    private static bool ContainsCredentialTerm(string key) =>
        key.Contains("api", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("secret", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("token", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("password", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("passwd", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("credential", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("privatekey", StringComparison.OrdinalIgnoreCase) ||
        key.Contains("accesskey", StringComparison.OrdinalIgnoreCase);

    private static bool IsPlaceholderSecret(string value)
    {
        if (PlaceholderSecretMarkers.Contains(value))
            return true;

        foreach (string marker in PlaceholderSecretMarkers)
        {
            if (value.Contains(marker, StringComparison.OrdinalIgnoreCase))
                return true;
        }

        char first = value[0];
        for (int i = 1; i < value.Length; i++)
        {
            if (value[i] != first)
                return false;
        }

        return true;
    }

    private static bool IsLikelyNonEventMemberName(ReadOnlySpan<char> memberName)
    {
        if (memberName.IsEmpty)
            return true;

        foreach (string suffix in NonEventIdentifierSuffixes)
        {
            if (memberName.EndsWith(suffix, StringComparison.Ordinal))
                return true;
        }

        return false;
    }

    private static bool IsRuleDefinitionLine(ReadOnlySpan<char> trimmedLine) =>
        trimmedLine.StartsWith("new(\"QUAL", StringComparison.Ordinal) ||
        trimmedLine.StartsWith("new(\"SEC", StringComparison.Ordinal) ||
        trimmedLine.StartsWith("new(\"LEAK", StringComparison.Ordinal) ||
        trimmedLine.StartsWith("new(\"PERF", StringComparison.Ordinal) ||
        trimmedLine.StartsWith("new(\"CONC", StringComparison.Ordinal) ||
        trimmedLine.StartsWith("new(\"MEM", StringComparison.Ordinal) ||
        trimmedLine.StartsWith("new(\"STUB", StringComparison.Ordinal) ||
        trimmedLine.StartsWith("new(\"MOD", StringComparison.Ordinal) ||
        trimmedLine.StartsWith("@\"(?i)", StringComparison.Ordinal);

    private static bool IsSkippedMinifiedFile(string filePath)
    {
        foreach (string suffix in SkippedMinifiedSuffixes)
        {
            if (filePath.EndsWith(suffix, StringComparison.OrdinalIgnoreCase))
                return true;
        }
        return false;
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method ScanDirectoryAsync.</summary>
    /// <param name="rawDirPath"><!-- scaffold -->Scaffold documentation for string parameter rawDirPath.</param>
    /// <param name="mode"><!-- scaffold -->Scaffold documentation for AuditMode parameter mode.</param>
    /// <param name="progress"><!-- scaffold -->Scaffold documentation for IProgress&lt;(string file, int processed, int total)&gt;? parameter progress.</param>
    /// <param name="ct"><!-- scaffold -->Scaffold documentation for CancellationToken parameter ct.</param>
    /// <returns><!-- scaffold -->Scaffold documentation for the Task&lt;List&lt;IssueModel&gt;&gt; result.</returns>
    public async Task<List<IssueModel>> ScanDirectoryAsync(
        string rawDirPath,
        AuditMode mode,
        IProgress<(string file, int processed, int total)>? progress,
        CancellationToken ct = default)
    {
        ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposed) is not 0, this);
        string dirPath = PathHelper.SanitizePath(rawDirPath);
        if (!Directory.Exists(dirPath))
            throw new DirectoryNotFoundException($"Directory not found: '{dirPath}'");

        int workerCount = Math.Max(1, Environment.ProcessorCount);
        Channel<string> workChannel = Channel.CreateBounded<string>(new BoundedChannelOptions(workerCount * 8)
        {
            FullMode = BoundedChannelFullMode.Wait,
            SingleWriter = true,
            SingleReader = workerCount == 1
        });

        using CancellationTokenSource linkedCts = CancellationTokenSource.CreateLinkedTokenSource(ct);
        CancellationToken linkedToken = linkedCts.Token;

        ConcurrentBag<IssueModel> findings = [];
        int discoveredCount = 0;
        int processedCount = 0;

        AppLogger.Info($"GrepAuditor scanning '{dirPath}' with {LoadedRuleCount} rules using {workerCount} workers (mode={mode})");

        Task producer = Task.Run(async () =>
        {
            Exception? completionError = null;
            try
            {
                foreach (string file in EnumerateScannableFiles(dirPath, linkedToken))
                {
                    linkedToken.ThrowIfCancellationRequested();
                    Interlocked.Increment(ref discoveredCount);
                    await workChannel.Writer.WriteAsync(file, linkedToken).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                // Worker faulted and canceled linkedCts; let worker exception surface cleanly.
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                AppLogger.Warning($"Failed to enumerate files in '{dirPath}'.", ex);
            }
            catch (Exception ex)
            {
                completionError = ex;
                throw;
            }
            finally
            {
                workChannel.Writer.TryComplete(completionError);
            }
        }, CancellationToken.None);

        Task[] workers = new Task[workerCount];
        for (int workerIndex = 0; workerIndex < workers.Length; workerIndex++)
        {
            workers[workerIndex] = Task.Run(async () =>
            {
                try
                {
                    await foreach (string file in workChannel.Reader.ReadAllAsync(linkedToken).ConfigureAwait(false))
                    {
                        List<IssueModel> fileIssues = await ScanFileCoreAsync(file, linkedToken).ConfigureAwait(false);
                        foreach (IssueModel issue in fileIssues)
                            findings.Add(issue);

                        int completed = Interlocked.Increment(ref processedCount);
                        progress?.Report((file, completed, -1));
                    }
                }
                catch
                {
                    await linkedCts.CancelAsync().ConfigureAwait(false);
                    throw;
                }
            }, CancellationToken.None);
        }

        await Task.WhenAll(workers.Append(producer)).ConfigureAwait(false);
        int total = Volatile.Read(ref discoveredCount);
        progress?.Report((dirPath, total, total));

        List<IssueModel> allIssues =
        [
            .. findings
                .OrderBy(static issue => issue.FilePath, PathComparer)
                .ThenBy(static issue => issue.LineNumber)
                .ThenBy(static issue => issue.RuleId, StringComparer.OrdinalIgnoreCase)
        ];
        AppLogger.Info($"GrepAuditor found {allIssues.Count} issues across {total} files.");
        return allIssues;
    }

    private static IEnumerable<string> EnumerateScannableFiles(string root, CancellationToken ct)
    {
        EnumerationOptions options = new()
        {
            IgnoreInaccessible = true,
            RecurseSubdirectories = false,
            AttributesToSkip = FileAttributes.ReparsePoint | FileAttributes.System
        };

        Stack<string> pending = new();
        pending.Push(root);

        while (pending.Count > 0)
        {
            ct.ThrowIfCancellationRequested();
            string current = pending.Pop();

            IEnumerable<string> entries;
            try
            {
                entries = Directory.EnumerateFileSystemEntries(current, "*", options);
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                continue;
            }

            foreach (string entry in entries)
            {
                string name = Path.GetFileName(entry);
                if (Directory.Exists(entry))
                {
                    if (!ExcludedDirs.Contains(name))
                        pending.Push(entry);
                }
                else
                {
                    if (!IsGeneratedSourceFile(name))
                    {
                        yield return entry;
                    }
                }
            }
        }
    }

    private static bool IsGeneratedSourceFile(string path)
    {
        string name = Path.GetFileName(path);
        return name.EndsWith(".g.cs", StringComparison.OrdinalIgnoreCase) ||
               name.EndsWith(".generated.cs", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBinaryOrMinifiedStream(Stream stream)
    {
        Span<byte> probe = stackalloc byte[BinaryProbeLength];
        int bytesRead = stream.Read(probe);
        if (bytesRead == 0)
            return false;

        ReadOnlySpan<byte> slice = probe[..bytesRead];
        if (slice.Contains((byte)0))
            return true;

        // If a full 4 KB probe contains zero line breaks, treat as minified/unstructured blob.
        return bytesRead == BinaryProbeLength && !slice.Contains((byte)'\n');
    }

    /// <summary><!-- scaffold -->Scaffold documentation for method Dispose.</summary>
    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) is not 0)
            return;

        if (_ownsCache)
            _cache.Dispose();

        GC.SuppressFinalize(this);
    }

    private sealed record AuditRule(
        string RuleId,
        string Name,
        string Category,
        IssueSeverity Severity,
        Regex? Regex,
        Regex? PathRegex,
        string SuggestedFix,
        bool IsFixable)
    {
        public AuditRule(
            string ruleId,
            string name,
            string category,
            IssueSeverity severity,
            string pattern,
            string suggestedFix,
            bool isFixable)
            : this(
                ruleId,
                name,
                category,
                severity,
                new Regex(pattern, RegexOptions.Compiled | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(500)),
                null,
                suggestedFix,
                isFixable)
        {
        }
    }

    private sealed class ExternalRuleDto
    {
        public string? Id { get; set; }
        public string? RuleId { get; set; }
        public string? Name { get; set; }
        public string? Category { get; set; }
        public string? Severity { get; set; }
        public string? Pattern { get; set; }
        public string? Regex { get; set; }
        public string? Path { get; set; }
        public string? SuggestedFix { get; set; }
        public bool IsFixable { get; set; }
    }
}