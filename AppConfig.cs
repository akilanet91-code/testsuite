using System.IO;
using System.Text.Json;

namespace TestFlow;

/// <summary>Settings from appsettings.json (next to the exe). An environment variable overrides the file.</summary>
public static class AppConfig
{
    public const string FileName = "appsettings.json";

    /// <summary>
    /// Connection and SQL to run for a query. The query chooses the database with Name..Table (see DbRouter).
    /// Read on each call, so editing appsettings.json needs no restart. Error is null when the setting is usable.
    /// </summary>
    public static (string ConnectionString, string Sql, string? Error) GetDb(string sql)
    {
        string cs = "";
        var named = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        var path = Path.Combine(AppContext.BaseDirectory, FileName);
        try
        {
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path),
                    new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("Database", out var d) && d.ValueKind == JsonValueKind.Object)
                {
                    if (d.TryGetProperty("ConnectionString", out var v) && v.ValueKind == JsonValueKind.String)
                        cs = v.GetString() ?? "";
                    if (d.TryGetProperty("Connections", out var all) && all.ValueKind == JsonValueKind.Object)
                        foreach (var c in all.EnumerateObject())
                        {
                            if (c.Value.ValueKind != JsonValueKind.String || string.IsNullOrWhiteSpace(c.Value.GetString())) continue;
                            if (!named.TryAdd(c.Name.Trim(), c.Value.GetString()!))
                                return ("", sql, $"{FileName}: connection “{c.Name}” is listed twice (names ignore case)");
                        }
                }
            }
        }
        catch (Exception ex) { return ("", sql, $"{FileName} cannot be read: {ex.Message}"); }

        // environment variables win over the file (keeps passwords out of files)
        static string? Env(string name) => Environment.GetEnvironmentVariable(name) is { } e && !string.IsNullOrWhiteSpace(e) ? e.Trim() : null;
        cs = Env("TESTFLOW_DB_CONNECTION") ?? cs;
        foreach (var name in named.Keys.ToList())
            named[name] = Env("TESTFLOW_DB_CONNECTION_" + name) ?? named[name];

        return DbRouter.Route(sql, cs.Trim(), named);
    }

    /// <summary>ODBC connection string of the IBM i (AS400) for the MQ stub: As400:ConnectionString, or TESTFLOW_AS400_CONNECTION.</summary>
    public static (string ConnectionString, string? Error) GetAs400()
    {
        string cs = "";
        var path = Path.Combine(AppContext.BaseDirectory, FileName);
        try
        {
            if (File.Exists(path))
            {
                using var doc = JsonDocument.Parse(File.ReadAllText(path),
                    new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                if (doc.RootElement.ValueKind == JsonValueKind.Object &&
                    doc.RootElement.TryGetProperty("As400", out var a) && a.ValueKind == JsonValueKind.Object &&
                    a.TryGetProperty("ConnectionString", out var v) && v.ValueKind == JsonValueKind.String)
                    cs = v.GetString() ?? "";
            }
        }
        catch (Exception ex) { return ("", $"{FileName} cannot be read: {ex.Message}"); }
        var env = Environment.GetEnvironmentVariable("TESTFLOW_AS400_CONNECTION");
        if (!string.IsNullOrWhiteSpace(env)) cs = env.Trim();
        return string.IsNullOrWhiteSpace(cs)
            ? ("", $"No AS400 connection. Set As400:ConnectionString in {path} (or the TESTFLOW_AS400_CONNECTION environment variable)")
            : (cs, null);
    }
}
