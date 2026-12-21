using System.IO;
using System.Text;
using System.Xml;

namespace TestFlow;

/// <summary>Request / reply access to a queue pair.</summary>
public interface IMqTransport : IDisposable
{
    /// <summary>Removes and returns the next request, waiting up to waitSeconds. Null = nothing arrived.</summary>
    byte[]? Receive(int waitSeconds);
    /// <summary>key is only for a keyed reply queue, otherwise null.</summary>
    void Send(byte[] message, string? key);
}

public sealed class MqStubResult
{
    public int Answered, Failed;
    public string? Error;                       // the listener itself stopped (connection, queue, authority ...)
    public bool Ok => Error == null && Failed == 0;
    public override string ToString() => $"{Answered} request(s) answered, {Failed} not answered" + (Error == null ? "" : $". Listener error: {Error}");
}

/// <summary>Settings of a running listener, already checked and with {var:x} replaced.</summary>
public sealed class MqStubOptions
{
    public required IReadOnlyList<MqRule> Rules { get; init; }
    public required Encoding Encoding { get; init; }
    public int RequestCount { get; init; }          // 0 = until cancelled
    public int IdleSeconds { get; init; } = 60;     // only when RequestCount > 0
    public int DelaySeconds { get; init; }
    public string KeyPath { get; init; } = "";      // keyed reply queue: request value used as the key
    public int KeyLength { get; init; }
    public string LogFolder { get; init; } = "";    // blank = do not save messages
}

/// <summary>The stub itself: receive a request, choose the reply, send it. Stands in for the program behind the queue.</summary>
public static class MqStubService
{
    public const string Format = "MQ reply (AS400 data queue)";
    const int PollSeconds = 2;      // how quickly Stop is noticed

    /// <summary>Runs until cancelled, or until RequestCount requests were handled. Never throws: problems are in the result.</summary>
    public static async Task<MqStubResult> ListenAsync(IMqTransport queue, MqStubOptions o, Action<string, string> log, CancellationToken ct)
    {
        var result = new MqStubResult();
        var lastRequest = DateTime.UtcNow;
        string run = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        try
        {
            while (!ct.IsCancellationRequested && (o.RequestCount <= 0 || result.Answered + result.Failed < o.RequestCount))
            {
                // the queue calls block, so they run off the UI thread; a received message is always answered, even if Stop was pressed meanwhile
                var bytes = await Task.Run(() => queue.Receive(PollSeconds));
                if (bytes == null)
                {
                    if (o.RequestCount > 0 && (DateTime.UtcNow - lastRequest).TotalSeconds >= o.IdleSeconds)
                    {
                        result.Error = $"no request for {o.IdleSeconds} s (expected {o.RequestCount}, got {result.Answered + result.Failed})";
                        break;
                    }
                    await Task.Yield();
                    continue;
                }
                lastRequest = DateTime.UtcNow;
                int no = result.Answered + result.Failed + 1;
                try
                {
                    var text = o.Encoding.GetString(bytes);
                    Save(o, $"{run}_{no:000}_request.xml", text);
                    var request = MqReplyRules.ParseXml(text);
                    var rule = MqReplyRules.Find(o.Rules, request)
                        ?? throw new InvalidOperationException("no reply row matches it (add a row with Match = * for a default)");
                    var reply = MqReplyRules.Render(rule, request);
                    string? key = null;
                    if (o.KeyPath.Length > 0)
                    {
                        key = MqReplyRules.Value(request, o.KeyPath) ?? throw new InvalidOperationException($"reply key “{o.KeyPath}” is not in the request");
                        if (o.KeyLength > 0)
                        {
                            if (key.Length > o.KeyLength) throw new InvalidOperationException($"reply key “{key}” is longer than the key length {o.KeyLength}");
                            key = key.PadRight(o.KeyLength);
                        }
                    }
                    int delay = rule.DelaySeconds ?? o.DelaySeconds;
                    if (delay > 0) await Task.Delay(TimeSpan.FromSeconds(delay), ct);
                    var payload = o.Encoding.GetBytes(reply);
                    await Task.Run(() => queue.Send(payload, key));
                    Save(o, $"{run}_{no:000}_reply.xml", reply);
                    result.Answered++;
                    log("PASS", $"Stub (MQ): request {no} answered with “{rule.Name}”");
                }
                catch (OperationCanceledException) { result.Failed++; log("FAIL", $"Stub (MQ): stopped before request {no} was answered"); }
                catch (Exception ex) when (ex is InvalidOperationException or XmlException or IOException or FormatException)
                {
                    result.Failed++;
                    log("FAIL", $"Stub (MQ): request {no} not answered: {ex.Message}");
                }
            }
        }
        catch (Exception ex) { result.Error = ex.Message; }
        return result;
    }

    static void Save(MqStubOptions o, string name, string text)
    {
        if (o.LogFolder.Length == 0) return;
        Directory.CreateDirectory(o.LogFolder);
        File.WriteAllText(Path.Combine(o.LogFolder, name), text, new UTF8Encoding(false));
    }
}
