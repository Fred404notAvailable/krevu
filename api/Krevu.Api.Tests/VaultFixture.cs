using Microsoft.Data.Sqlite;

namespace Krevu.Api.Tests;

/// <summary>
/// A small skill registry in a temp folder, with the real tables (skills, skills_fts, skill_modules)
/// and one skill for each rule the tool gate applies (docs/vault-access.md).
/// </summary>
public sealed class VaultFixture : IDisposable
{
    public string DataDir { get; } = Path.Combine(Path.GetTempPath(), "krevu-vault-" + Guid.NewGuid().ToString("N")[..10]);

    /// <summary>(slug, description, body, license, validation, module status, quarantined)</summary>
    public static readonly (string Slug, string Description, string Body, string License, string Validation, string Status, bool Quarantined)[] Skills =
    [
        ("api-design-principles", "REST API design: resources, status codes and errors.", "# API design\nUse nouns for REST resources.\n", "MIT", "valid", "selected", false),
        ("owasp-audit", "Check a web API's auth against the OWASP list.", "# OWASP audit\n" + new string('x', 40_000), "Apache-2.0", "valid-with-warnings", "selected", false),
        ("rest-quarantined", "A REST API skill that is quarantined.", "# quarantined REST API skill", "MIT", "valid", "selected", true),
        ("rest-unlicensed", "A REST API skill without an allowed licence.", "# unlicensed REST API skill", "AGPL-3.0", "valid", "selected", false),
        ("rest-no-license", "A REST API skill with no licence at all.", "# no licence REST API skill", "", "valid", "selected", false),
        ("rest-invalid", "A REST API skill that failed validation.", "# invalid REST API skill", "MIT", "invalid", "selected", false),
        ("rest-candidate", "A REST API skill that is only a candidate.", "# candidate REST API skill", "MIT", "valid", "candidate", false),
    ];

    public VaultFixture()
    {
        Directory.CreateDirectory(Path.Combine(DataDir, "_quarantine"));
        using var c = new SqliteConnection($"Data Source={Path.Combine(DataDir, "registry.db")};Pooling=False");
        c.Open();
        Exec(c, """
            CREATE TABLE skills (id INTEGER PRIMARY KEY, slug TEXT UNIQUE NOT NULL, name TEXT NOT NULL, description TEXT NOT NULL,
              body TEXT NOT NULL, frontmatter_json TEXT NOT NULL DEFAULT '{}', license TEXT, path TEXT NOT NULL DEFAULT '',
              content_sha256 TEXT NOT NULL DEFAULT '', validation_status TEXT NOT NULL);
            CREATE VIRTUAL TABLE skills_fts USING fts5(name, description, body, content='skills', content_rowid='id');
            CREATE TABLE skill_modules (slug TEXT NOT NULL, module_id INTEGER NOT NULL, rank REAL DEFAULT 0, score REAL DEFAULT 0,
              status TEXT DEFAULT 'candidate', PRIMARY KEY (slug, module_id));
            """);
        var id = 0;
        foreach (var s in Skills)
        {
            id++;
            using var cmd = c.CreateCommand();
            cmd.CommandText = "INSERT INTO skills (id, slug, name, description, body, license, validation_status) VALUES ($id, $s, $s, $d, $b, $l, $v);" +
                              "INSERT INTO skills_fts (rowid, name, description, body) VALUES ($id, $s, $d, $b);" +
                              "INSERT INTO skill_modules (slug, module_id, status) VALUES ($s, 1, $st);";
            cmd.Parameters.AddWithValue("$id", id);
            cmd.Parameters.AddWithValue("$s", s.Slug);
            cmd.Parameters.AddWithValue("$d", s.Description);
            cmd.Parameters.AddWithValue("$b", s.Body);
            cmd.Parameters.AddWithValue("$l", s.License);
            cmd.Parameters.AddWithValue("$v", s.Validation);
            cmd.Parameters.AddWithValue("$st", s.Status);
            cmd.ExecuteNonQuery();
            if (s.Quarantined) Directory.CreateDirectory(Path.Combine(DataDir, "_quarantine", s.Slug));
        }
        // MCP approvals as the real registry has them today (docs/mcp-host.md): four approved, one pending.
        Exec(c, """
            CREATE TABLE mcp_servers (slug TEXT PRIMARY KEY, status TEXT, version TEXT, approved_version TEXT, snapshot_json TEXT);
            INSERT INTO mcp_servers VALUES
            ('microsoft-playwright-mcp-2', 'approved', '0.0.84', '0.0.84', '{"packages": [{"registryType": "npm", "identifier": "@playwright/mcp", "version": "0.0.84", "transport": {"type": "stdio"}}]}'),
            ('modelcontextprotocol-filesystem-mcp-2', 'approved', '2.2.0', '2.2.0', '{"packages": [{"registryType": "npm", "identifier": "@modelcontextprotocol/server-filesystem", "version": "2.2.0", "transport": {"type": "stdio"}}]}'),
            ('modelcontextprotocol-git-mcp-2', 'approved', '0.6.2', '0.6.2', '{"packages": [{"registryType": "pypi", "identifier": "mcp-server-git", "version": "0.6.2", "transport": {"type": "stdio"}}]}'),
            ('upstash-context7-mcp-2', 'approved', '4.5.1', '4.5.1', '{"packages": [{"registryType": "npm", "identifier": "@upstash/context7-mcp", "version": "4.5.1", "transport": {"type": "stdio"}}]}'),
            ('modelcontextprotocol-fetch-mcp-2', 'selected', '2025.4.7', NULL, '{"packages": [{"registryType": "pypi", "identifier": "mcp-server-fetch", "version": "2025.4.7", "transport": {"type": "stdio"}}]}');
            """);
    }

    private static void Exec(SqliteConnection c, string sql)
    {
        using var cmd = c.CreateCommand();
        cmd.CommandText = sql;
        cmd.ExecuteNonQuery();
    }

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try { Directory.Delete(DataDir, true); } catch (IOException) { }
    }
}
