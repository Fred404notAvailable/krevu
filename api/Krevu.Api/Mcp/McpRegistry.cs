using System.Text.Json.Nodes;
using Krevu.Api.Services;
using Microsoft.Data.Sqlite;

namespace Krevu.Api.Mcp;

/// <summary>One MCP server as the vault's registry records it: its approval status and its launch identity.</summary>
public sealed record McpRecord(
    string Slug, string Status, string Version, string? ApprovedVersion,
    string? RegistryType, string? Identifier, string? PackageVersion, string? Transport)
{
    /// <summary>The command hash computed from the record (the registry stores none: content_sha256 is empty).</summary>
    public string? CommandHash => RegistryType is null || Identifier is null || PackageVersion is null || Transport is null
        ? null : McpCatalog.Hash(RegistryType, Identifier, PackageVersion, Transport);
}

/// <summary>Reads MCP approvals. Read-only by design: there is no method that writes a status.</summary>
public interface IMcpRegistry
{
    McpRecord? Find(string slug);
}

/// <summary>The vault's registry.db (table mcp_servers), opened read-only for every lookup.</summary>
public sealed class McpRegistry(VaultSettings vault) : IMcpRegistry
{
    public McpRecord? Find(string slug)
    {
        if (!File.Exists(vault.RegistryPath)) return null;
        using var c = new SqliteConnection(new SqliteConnectionStringBuilder
        {
            DataSource = vault.RegistryPath, Mode = SqliteOpenMode.ReadOnly, Pooling = false,
        }.ToString());
        c.Open();
        using var cmd = c.CreateCommand();
        cmd.CommandText = "SELECT slug, status, version, approved_version, snapshot_json FROM mcp_servers WHERE slug = $slug";
        cmd.Parameters.AddWithValue("$slug", slug);
        try
        {
            using var r = cmd.ExecuteReader();
            if (!r.Read()) return null;
            var snapshot = r.IsDBNull(4) ? null : JsonNode.Parse(r.GetString(4));
            // The first package is the launch identity (registry type, package, version, transport).
            var pkg = snapshot?["packages"] as JsonArray is { Count: > 0 } arr ? arr[0] as JsonObject : null;
            return new McpRecord(r.GetString(0), r.GetString(1), r.IsDBNull(2) ? "" : r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3),
                (string?)pkg?["registryType"], (string?)pkg?["identifier"], (string?)pkg?["version"], (string?)pkg?["transport"]?["type"]);
        }
        catch (SqliteException) { return null; }               // a vault without MCP tables: nothing is approved
    }
}
