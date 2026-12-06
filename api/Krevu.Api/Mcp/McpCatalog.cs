using System.Security.Cryptography;
using System.Text;

namespace Krevu.Api.Mcp;

/// <summary>What the tool gate does with one agent's call of one MCP tool (docs/tool-policy.md).</summary>
public enum McpPolicy { Allow, NeedsApproval, Deny }

/// <summary>
/// One MCP tool Krevu lets agents call: Krevu's own one-line description (the server's never reaches a model), the
/// argument names Krevu passes (any other is refused), and the policy per agent role (a role not listed: deny).
/// </summary>
public sealed record McpToolSpec(string Name, string Description, IReadOnlyList<string> Arguments, IReadOnlyDictionary<string, McpPolicy> Agents)
{
    public McpPolicy PolicyFor(string agent) => Agents.TryGetValue(agent, out var p) ? p : McpPolicy.Deny;
}

/// <summary>
/// An approved MCP server as Krevu pins it: its registry slug, its launch identity (registry type, package,
/// version, transport) and the SHA-256 of that identity, whether Krevu enables it for agents and why, and the
/// tools it may call. Approval is the registry's (a person's); enabling is Krevu's.
/// </summary>
public sealed record McpServerSpec(
    string Key, string Slug, string RegistryType, string Identifier, string Version, string Transport,
    bool Enabled, string Reason, string CommandHash, IReadOnlyList<McpToolSpec> Tools)
{
    public McpToolSpec? Tool(string name) => Tools.FirstOrDefault(t => t.Name == name);
}

/// <summary>Krevu's enable table (docs/mcp-host.md, "Which approved servers agents may use").</summary>
public static class McpCatalog
{
    /// <summary>The command hash: SHA-256 over the launch identity, one field per line. The registry has no hash of its own.</summary>
    public static string Hash(string registryType, string identifier, string version, string transport) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes($"{registryType}\n{identifier}\n{version}\n{transport}")));

    /// <summary>The Playwright MCP server's entry point in the browser image (sandbox/images/browser).</summary>
    public const string PlaywrightCli = "/opt/krevu-mcp/node_modules/@playwright/mcp/cli.js";

    private static readonly IReadOnlyDictionary<string, McpPolicy> QaOnly = new Dictionary<string, McpPolicy> { ["qa"] = McpPolicy.Allow };

    /// <summary>
    /// The Playwright tools the visual check uses, and nothing else: no clicking, typing, uploading, tabs, or running
    /// code. browser_evaluate takes only one of Krevu's own named checks (McpChecks), never code from a caller.
    /// </summary>
    public static readonly IReadOnlyList<McpToolSpec> PlaywrightTools =
    [
        new("browser_navigate", "Open a page of the project's own dev server in the sandbox.", ["url"], QaOnly),
        new("browser_resize", "Set the browser window's width and height in pixels.", ["width", "height"], QaOnly),
        new("browser_take_screenshot", "Take a screenshot of the page (stored as a run file).", ["type", "fullPage"], QaOnly),
        new("browser_console_messages", "Read the page's console messages.", ["level"], QaOnly),
        new("browser_network_requests", "List the page's network requests.", ["static"], QaOnly),
        new("browser_evaluate", "Run one of Krevu's fixed page checks.", ["function"], QaOnly),
        new("browser_wait_for", "Wait a number of seconds.", ["time"], QaOnly),
        new("browser_close", "Close the page.", [], QaOnly),
    ];

    public static readonly IReadOnlyList<McpServerSpec> Servers =
    [
        new("playwright", "microsoft-playwright-mcp-2", "npm", "@playwright/mcp", "0.0.84", "stdio", Enabled: true,
            "Visual check only, in the browser sidecar: no network, the sandbox's localhost only.",
            "c85fecf191ee7af4dc6a39f366a4e68b90f2528645f1db94b6fd6da1e83aae1b", PlaywrightTools),
        new("filesystem", "modelcontextprotocol-filesystem-mcp-2", "npm", "@modelcontextprotocol/server-filesystem", "2.2.0", "stdio", Enabled: false,
            "Not exposed: Krevu's gated fs.* tools cover the project, and are stricter.",
            "664468db7ae6680cf8bc20c0f05eae1d386c74a87318a7e8dec91e0b02ac661f", []),
        new("git", "modelcontextprotocol-git-mcp-2", "pypi", "mcp-server-git", "0.6.2", "stdio", Enabled: false,
            "Not exposed: the API's git.* tools cover it with fixed command lines.",
            "8eb22fdacad29a88c7772083e067e4e72728643fe6e2f3f71d112e916523036b", []),
        new("context7", "upstash-context7-mcp-2", "npm", "@upstash/context7-mcp", "4.5.1", "stdio", Enabled: false,
            "Approved but off: it needs the internet and a secret, and web research was left out by decision.",
            "5d25b614d9f009b8976cbbca37ec8b3e6bf21e6d5fbbd3fa3e5aabf938e64d63", []),
    ];

    public static McpServerSpec? Find(string key) => Servers.FirstOrDefault(s => s.Key == key);
}
