using System.Text.RegularExpressions;
using Microsoft.Data.SqlClient;

namespace TestFlow;

/// <summary>
/// Picks the connection for a query from the database names written in it: Name..Table, Name.schema.Table or Name...Table,
/// where Name is a key of Database:Connections in appsettings.json (or that connection's database name).
/// A query that names no configured database runs unchanged on the default connection.
/// </summary>
public static class DbRouter
{
    // Strings, comments and {placeholders} are matched first so that nothing inside them is touched.
    static readonly Regex Rx = new(
        @"'(?:''|[^'])*'|--[^\r\n]*|/\*[\s\S]*?\*/|\{[^{}]*\}|" +
        @"(?<![\p{L}\p{N}_$#@.\]""])(?<db>\[[^\]\r\n]+\]|""[^""\r\n]+""|[\p{L}_][\p{L}\p{N}_$#]*)" +
        @"(?:\.\.\.?|\.(?<schema>\[[^\]\r\n]+\]|""[^""\r\n]+""|[\p{L}_][\p{L}\p{N}_$#]*)\.)" +
        @"(?=[\p{L}_#\[""])" +
        @"|\[(?:\]\]|[^\]])*\]|""[^""]*""",
        RegexOptions.Compiled);

    sealed record Target(string Name, string ConnectionString, string Server, string Database);

    public static (string ConnectionString, string Sql, string? Error) Route(
        string sql, string defaultConnection, IReadOnlyDictionary<string, string> named)
    {
        var targets = new List<Target>();
        foreach (var (name, cs) in named)
        {
            try
            {
                var b = new SqlConnectionStringBuilder(cs);
                targets.Add(new Target(name, cs, b.DataSource.Trim(), b.InitialCatalog.Trim()));
            }
            catch (Exception ex) when (ex is ArgumentException or FormatException)
            {
                return ("", sql, $"Connection “{name}” in appsettings.json is not a valid connection string: {ex.Message}");
            }
        }

        Target? Find(string db)
        {
            db = db.Trim('[', ']', '"');
            var byName = targets.FirstOrDefault(t => t.Name.Equals(db, StringComparison.OrdinalIgnoreCase));
            if (byName != null) return byName;
            var byDatabase = targets.Where(t => t.Database.Equals(db, StringComparison.OrdinalIgnoreCase)).ToList();
            return byDatabase.Count == 1 ? byDatabase[0] : null;      // same database on two servers: use the connection name
        }

        var used = Rx.Matches(sql).Where(m => m.Groups["db"].Success).Select(m => Find(m.Groups["db"].Value))
            .Where(t => t != null).Select(t => t!).Distinct().ToList();

        if (used.Count == 0)
        {
            if (defaultConnection.Length > 0) return (defaultConnection, sql, null);
            if (targets.Count == 1) return (targets[0].ConnectionString, sql, null);
            return ("", sql, targets.Count == 0
                ? "No database connection. Set Database:ConnectionString or Database:Connections in appsettings.json"
                : $"The query names no database and there is no default (Database:ConnectionString). Write Name..Table, where Name is one of: {string.Join(", ", targets.Select(t => t.Name))}");
        }

        var main = used[0];
        var other = used.FirstOrDefault(t => !t.Server.Equals(main.Server, StringComparison.OrdinalIgnoreCase));
        if (other != null)
            return ("", sql, $"One query cannot join databases on different servers: “{main.Name}” is on {main.Server}, “{other.Name}” is on {other.Server}");
        var noDb = used.Count > 1 ? used.FirstOrDefault(t => t.Database.Length == 0) : null;
        if (noDb != null) return ("", sql, $"Connection “{noDb.Name}” needs Initial Catalog to be used together with another database");

        string rewritten = Rx.Replace(sql, m =>
        {
            if (!m.Groups["db"].Success || Find(m.Groups["db"].Value) is not { } t) return m.Value;
            var schema = m.Groups["schema"].Value;
            // the connected database needs no prefix; another one on the same server gets its real name
            if (t == main) return schema.Length > 0 ? schema + "." : "";
            return $"[{t.Database.Replace("]", "]]")}].{schema}.";
        });
        return (main.ConnectionString, rewritten, null);
    }
}
