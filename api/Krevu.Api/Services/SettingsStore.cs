using Krevu.Api.Data;
using Krevu.Api.Http;
using Krevu.Api.Secrets;
using Krevu.Contracts;

namespace Krevu.Api.Services;

/// <summary>
/// The one Settings record. It lists model keys by ID and provider; the keys
/// themselves are in the secret store under "Krevu/model-key/&lt;id&gt;".
/// </summary>
public sealed class SettingsStore(KrevuDb db, ISecretStore secrets, TimeProvider time, KrevuOptions options, Worker.WorkerLink link)
{
    private const string RowKey = "settings";

    public static readonly Settings Defaults = new()
    {
        SetupComplete = false,
        ProjectId = null,
        CostCap = 2,
        Models = new AgentModels
        {
            PromptOptimizer = "claude-haiku-5-5", Architect = "claude-opus-5-5", Developer = "claude-sonnet-5-5",
            Security = "claude-sonnet-5-5", Qa = "claude-haiku-5-5", Review = "claude-opus-5-5", Devops = "claude-haiku-5-5",
        },
        Approvals = new Approvals { GateBeforeWrite = false },
        ModelKeys = [],
        IdeCompletionEnabled = false,
        LearnFromApprovals = false,
        RetentionDays = 30,
    };

    public static string SecretName(string keyId) => $"Krevu/model-key/{keyId}";

    public async Task<Settings> GetAsync(CancellationToken ct = default)
    {
        var row = await db.Settings.FindAsync([RowKey], ct);
        var s = row is null ? Defaults : KrevuJson.Read<Settings>(row.Json);
        return s with
        {
            IdeCompletionEnabled = s.IdeCompletionEnabled ?? false,
            LearnFromApprovals = s.LearnFromApprovals ?? false,
            RetentionDays = s.RetentionDays ?? 30,
            ModelGateway = null,
            ModelImages = null,
            InrRate = null,
        };
    }

    /// <summary>
    /// The settings as the screens see them: with the gateway the real model's prompts pass through (Phase 7, from the
    /// active model config), when the real model is on and the config names one. Computed on every read, never stored.
    /// </summary>
    public Settings View(Settings s) => ViewWithModel(s, options.Model);

    public async Task<Settings> ViewAsync(Settings s, CancellationToken ct = default)
    {
        if (!options.IsRealModel) return ViewWithModel(s, options.Model);
        var key = await ModelKeyForAsync(options.Model.Provider, ct);
        return ViewWithModel(s, options.EffectiveModel(key));
    }

    private Settings ViewWithModel(Settings s, ModelConfig model) => s with
    {
        ModelGateway = options.IsRealModel && model.Gateway is { Length: > 0 } g ? g : null,
        ModelImages = model.Images,
        InrRate = model.InrPerUsd,
    };

    private async Task<Settings> SaveAsync(Settings s, CancellationToken ct)
    {
        var json = KrevuJson.Write(s with { ModelGateway = null, ModelImages = null });
        var row = await db.Settings.FindAsync([RowKey], ct);
        if (row is null) db.Settings.Add(new SettingRow { Key = RowKey, Json = json });
        else row.Json = json;
        await db.SaveChangesAsync(ct);
        return s;
    }

    public async Task<Settings> PatchAsync(SettingsPatch p, CancellationToken ct = default)
    {
        var s = await GetAsync(ct);
        var m = s.Models;
        if (p.Models is { } pm)
            m = m with
            {
                PromptOptimizer = pm.PromptOptimizer ?? m.PromptOptimizer, Architect = pm.Architect ?? m.Architect,
                Developer = pm.Developer ?? m.Developer, Security = pm.Security ?? m.Security, Qa = pm.Qa ?? m.Qa,
                Review = pm.Review ?? m.Review, Devops = pm.Devops ?? m.Devops,
            };
        return await SaveAsync(s with
        {
            SetupComplete = p.SetupComplete ?? s.SetupComplete,
            ProjectId = p.ProjectId.HasValue ? p.ProjectId.Value : s.ProjectId,
            CostCap = p.CostCap ?? s.CostCap,
            Approvals = p.Approvals ?? s.Approvals,
            GitAuthor = p.GitAuthor ?? s.GitAuthor,
            IdeCompletionEnabled = p.IdeCompletionEnabled ?? s.IdeCompletionEnabled ?? false,
            LearnFromApprovals = p.LearnFromApprovals ?? s.LearnFromApprovals ?? false,
            RetentionDays = p.RetentionDays ?? s.RetentionDays ?? 30,
            Models = m,
        }, ct);
    }

    /// <summary>Store a key in the secret store and list it in the settings. Returns its ID, never the key.</summary>
    public async Task<string> AddModelKeyAsync(string provider, string key, CancellationToken ct = default)
    {
        var id = Wire.NewId("key");
        secrets.Write(SecretName(id), key);
        var s = await GetAsync(ct);
        await SaveAsync(s with { ModelKeys = [.. s.ModelKeys, new ModelKeyInfo { Id = id, Provider = provider, AddedAt = Clock.Now(time) }] }, ct);
        KeyChanged();
        return id;
    }

    /// <summary>
    /// The key the real model uses: the newest key filed under <paramref name="provider"/>
    /// (DeepSeek). A key filed under another provider never counts. Null when there is none. Only for the worker launch and the key test.
    /// </summary>
    public async Task<string?> ModelKeyForAsync(string provider, CancellationToken ct = default)
    {
        var keys = (await GetAsync(ct)).ModelKeys;
        var pick = keys.Where(k => string.Equals(k.Provider, provider, StringComparison.OrdinalIgnoreCase)).OrderBy(k => k.AddedAt, StringComparer.Ordinal).LastOrDefault();
        if (pick is not null) return secrets.Read(SecretName(pick.Id));
        if (string.Equals(provider, "Groq", StringComparison.OrdinalIgnoreCase))
        {
            var envKey = Environment.GetEnvironmentVariable("KREVU_GROQ_API_KEY") is { Length: > 0 } k1 ? k1
                : Environment.GetEnvironmentVariable("GROQ_API_KEY");
            if (envKey is { Length: > 0 })
            {
                Logging.Redactor.AddSecret(envKey.Trim());
                return envKey.Trim();
            }
        }
        if (string.Equals(provider, "DeepSeek", StringComparison.OrdinalIgnoreCase)
            && Environment.GetEnvironmentVariable("KREVU_ALLOW_ENV_DEEPSEEK_KEY") is "1" or "true")
        {
            var envKey = Environment.GetEnvironmentVariable("KREVU_DEEPSEEK_API_KEY");
            if (envKey is { Length: > 0 })
            {
                Logging.Redactor.AddSecret(envKey.Trim());
                return envKey.Trim();
            }
        }
        return null;
    }

    /// <summary>With the real model the worker holds the key in its environment: it starts again with the new one.</summary>
    private void KeyChanged()
    {
        if (options.IsRealModel) link.RequestRestart();
    }

    public async Task<bool> RemoveModelKeyAsync(string id, CancellationToken ct = default)
    {
        var s = await GetAsync(ct);
        if (s.ModelKeys.All(k => k.Id != id)) return false;
        secrets.Delete(SecretName(id));
        await SaveAsync(s with { ModelKeys = [.. s.ModelKeys.Where(k => k.Id != id)] }, ct);
        KeyChanged();
        return true;
    }
}
