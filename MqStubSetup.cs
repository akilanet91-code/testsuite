using System.IO;

namespace TestFlow;

/// <summary>Turns a node's stub settings into a connected queue and checked options.</summary>
public static class MqStubSetup
{
    static string Abs(string p) => string.IsNullOrWhiteSpace(p) || Path.IsPathRooted(p) ? p : Path.Combine(AppContext.BaseDirectory, p);

    public static async Task<(IMqTransport queue, MqStubOptions options)> OpenAsync(StubConfig c)
    {
        if (string.IsNullOrWhiteSpace(c.MqReplyFile)) throw new InvalidOperationException("Stub (MQ): choose the reply file (columns Name, Request, Match, Response, Copy, DelaySeconds)");
        string file = Abs(RunContext.Resolve(c.MqReplyFile));
        if (!File.Exists(file)) throw new InvalidOperationException("Stub (MQ): reply file not found: " + file);

        var rules = new List<MqRule>();
        foreach (var row in ExcelIO.ReadRows(file, string.IsNullOrWhiteSpace(c.MqReplySheet) ? "Replies" : c.MqReplySheet.Trim(), headerRow: 1))
        {
            string Get(string col) => row.FirstOrDefault(x => x.Key.Equals(col, StringComparison.OrdinalIgnoreCase)).Value?.Trim() ?? "";
            string match = Get("Match"), response = Get("Response"), name = Get("Name");
            string sample = Get("Request"), copy = Get("Copy");
            if (match.Length == 0 && response.Length == 0 && sample.Length == 0) continue;
            if (name.Length == 0) name = "row " + (rules.Count + 1);
            if (response.Length == 0) throw new InvalidOperationException($"Stub (MQ): reply “{name}” has no Response");
            // not XML: a file name, relative to the reply workbook (for messages too long for a cell)
            string FromFile(string text)
            {
                if (text.Length == 0 || text.StartsWith('<')) return text;
                var path = Path.Combine(Path.GetDirectoryName(file)!, text);
                if (!File.Exists(path)) throw new InvalidOperationException($"Stub (MQ): reply “{name}”: file not found: {path}");
                return File.ReadAllText(path).Trim();
            }
            rules.Add(MqReplyRules.Create(name, match, RunContext.Resolve(FromFile(response)), Get("DelaySeconds"), FromFile(sample), copy));
        }
        if (rules.Count == 0) throw new InvalidOperationException("Stub (MQ): the reply sheet needs the columns Request (or Match) and Response, with at least one row");

        var (cs, error) = AppConfig.GetAs400();
        if (error != null) throw new InvalidOperationException("Stub (MQ): " + error);
        var options = new MqStubOptions
        {
            Rules = rules,
            Encoding = As400StubWriter.GetEncoding(c.MqEncoding),
            RequestCount = c.MqRequestCount,
            IdleSeconds = Math.Max(1, c.MqIdleSeconds),
            DelaySeconds = c.DelaySeconds,
            KeyPath = (c.MqKeyPath ?? "").Trim(),
            KeyLength = c.MqKeyLength,
            LogFolder = Abs(RunContext.Resolve(c.Folder))
        };
        string lib = RunContext.Resolve(c.MqLibrary), request = RunContext.Resolve(c.MqRequestQueue), reply = RunContext.Resolve(c.MqReplyQueue);
        var queue = await Task.Run(() => new As400DataQueue(cs, lib, request, reply));
        return (queue, options);
    }
}
