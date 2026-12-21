using System.IO;
using System.Text;

namespace TestFlow;

/// <summary>
/// "Local folder" transport for the MQ stub: no AS400 and no ODBC. The stub stands in for the data queue pair with two folders:
///   &lt;folder&gt;\request  - drop a request XML file here (the caller, or you by hand); the stub takes the oldest file, answers it and removes it
///   &lt;folder&gt;\reply    - the stub writes &lt;request file name&gt;.reply.xml here
/// Files are read only when they are no longer being written, and replies appear complete (written under a temporary name, then renamed).
/// </summary>
public sealed class LocalFolderQueue : IMqTransport
{
    public const string RequestDir = "request", ReplyDir = "reply";
    readonly string requestPath, replyPath;
    string? lastRequestName;                    // Receive and Send alternate (one listener), so a reply is named after the request it answers
    int sent;

    public LocalFolderQueue(string folder)
    {
        if (string.IsNullOrWhiteSpace(folder)) throw new InvalidOperationException("Stub (MQ): choose the local queue folder (it gets the sub folders request and reply)");
        requestPath = Path.Combine(folder, RequestDir); replyPath = Path.Combine(folder, ReplyDir);
        try { Directory.CreateDirectory(requestPath); Directory.CreateDirectory(replyPath); }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
        { throw new InvalidOperationException($"Stub (MQ): cannot use the local queue folder {folder}: {ex.Message}"); }
    }

    public string RequestFolder => requestPath;
    public string ReplyFolder => replyPath;

    public byte[]? Receive(int waitSeconds)
    {
        var until = DateTime.UtcNow.AddSeconds(Math.Max(0, waitSeconds));
        do
        {
            var next = new DirectoryInfo(requestPath).EnumerateFiles()
                .Where(f => !f.Name.EndsWith(".tmp", StringComparison.OrdinalIgnoreCase))
                .OrderBy(f => f.LastWriteTimeUtc).ThenBy(f => f.Name, StringComparer.OrdinalIgnoreCase).FirstOrDefault();
            if (next != null)
            {
                try
                {
                    byte[] bytes;
                    using (var fs = new FileStream(next.FullName, FileMode.Open, FileAccess.Read, FileShare.None)) { bytes = new byte[fs.Length]; fs.ReadExactly(bytes); }
                    File.Delete(next.FullName);
                    lastRequestName = Path.GetFileNameWithoutExtension(next.Name);
                    return bytes;
                }
                catch (IOException) { /* still being written by the caller: try again */ }
                catch (UnauthorizedAccessException) { }
            }
            if (DateTime.UtcNow >= until) break;
            Thread.Sleep(200);
        } while (true);
        return null;
    }

    public void Send(byte[] message, string? key)
    {
        string name = (lastRequestName ?? $"msg{++sent:0000}") + (key == null ? "" : "_" + Clean(key.Trim())) + ".reply.xml";
        string final = Path.Combine(replyPath, name), tmp = final + ".tmp";
        File.WriteAllBytes(tmp, message);
        File.Move(tmp, final, overwrite: true);
    }

    static string Clean(string s) => new string(s.Select(ch => Path.GetInvalidFileNameChars().Contains(ch) ? '_' : ch).ToArray());

    public void Dispose() { }
}
