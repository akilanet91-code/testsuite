using System.Collections.Specialized;
using System.IO;
using System.Net;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Xml.Linq;

namespace TestFlow;

/// <summary>One row of the routes sheet: Name, Method, Path, Match, Status, ContentType, Headers, Response, DelaySeconds.</summary>
public sealed record ApiRoute(string Name, string Method, Regex PathRx, string PathText, IReadOnlyList<(string Key, char Op, string Value)> Match,
    int Status, string ContentType, IReadOnlyList<(string Name, string Value)> Headers, string Body, int? DelaySeconds);

public sealed class ApiMockOptions
{
    public required IReadOnlyList<ApiRoute> Routes { get; init; }
    public required string Prefix { get; init; }
    public int RequestCount { get; init; }          // 0 = until cancelled
    public int IdleSeconds { get; init; } = 60;     // only when RequestCount > 0
    public int DelaySeconds { get; init; }
    public string LogFolder { get; init; } = "";    // blank = do not save messages
    public ApiSpec? Spec { get; init; }             // request checks and response fields from the Spec sheet
    /// <summary>The last 500 calls received (not the built-in /__mock/calls). Lock it before use.</summary>
    public List<Dictionary<string, object?>> Calls { get; } = new();
}

/// <summary>What the stub knows about one incoming HTTP call.</summary>
public sealed class ApiRequest
{
    public string Method = "", Path = "", Body = "";
    public NameValueCollection Query = new(), Headers = new();
    public Dictionary<string, string> PathParams = new(StringComparer.OrdinalIgnoreCase);
    JsonDocument? json; XDocument? xml; bool jsonDone, xmlDone;

    public JsonDocument? Json { get { if (!jsonDone) { jsonDone = true; try { json = JsonDocument.Parse(Body); } catch (JsonException) { } } return json; } }
    public XDocument? Xml { get { if (!xmlDone) { xmlDone = true; try { xml = MqReplyRules.ParseXml(Body); } catch (System.Xml.XmlException) { } } return xml; } }

    /// <summary>query.x | header.X | path.id | json.a.b[0].c | xml.Parent/Child | body | method. Null when it is not there.</summary>
    public string? Get(string key)
    {
        int dot = key.IndexOf('.');
        string kind = (dot < 0 ? key : key[..dot]).Trim().ToLowerInvariant(), rest = dot < 0 ? "" : key[(dot + 1)..].Trim();
        switch (kind)
        {
            case "body": return rest.Length == 0 ? Body : null;
            case "method": return Method;
            case "query": return rest.Length == 0 ? null : Query[rest];
            case "header": return rest.Length == 0 ? null : Headers[rest];
            case "path": return PathParams.TryGetValue(rest, out var p) ? p : null;
            case "json": { var d = Json; return d != null && rest.Length > 0 && ApiDbVerifier.TryGetPath(d.RootElement, rest, out var v) ? v : null; }
            case "xml": { var x = Xml; return x != null && rest.Length > 0 ? MqReplyRules.Value(x, rest) : null; }
            default: return null;
        }
    }
}

/// <summary>
/// Stub service, "API mock (HTTP)": listens on a local address and answers HTTP calls from a routes workbook, in place of an API that is not
/// built yet. The first route whose Method, Path and Match fit the call wins. Same life cycle as the MQ stub (background, or wait for N calls).
/// </summary>
public static class ApiMockService
{
    public const string Format = "API mock (HTTP)";
    const int PollMs = 1000;

    static string Abs(string p) => string.IsNullOrWhiteSpace(p) || Path.IsPathRooted(p) ? p : Path.Combine(AppContext.BaseDirectory, p);

    static readonly Regex PrefixRx = new(@"^(https?)://([^:/]+)(:\d+)?/", RegexOptions.IgnoreCase | RegexOptions.Compiled);

    /// <summary>The address this PC uses to reach the stub: localhost, also when it listens on all interfaces (+, *, 0.0.0.0).</summary>
    public static string LocalUrl(string prefix)
    {
        var m = PrefixRx.Match(prefix);
        if (!m.Success) return prefix.TrimEnd('/');
        return IsAnyHost(m.Groups[2].Value) ? $"{m.Groups[1].Value}://localhost{m.Groups[3].Value}" : prefix.TrimEnd('/');
    }

    static bool IsAnyHost(string h) => h is "+" or "*" or "0.0.0.0";

    /// <summary>Addresses another PC or service can use to call the stub (this PC's IPv4 addresses when it listens on all interfaces).</summary>
    public static List<string> NetworkUrls(string prefix)
    {
        var m = PrefixRx.Match(prefix); var list = new List<string>();
        if (!m.Success) return list;
        string scheme = m.Groups[1].Value, host = m.Groups[2].Value, port = m.Groups[3].Value;
        if (IsAnyHost(host))
        {
            try
            {
                foreach (var ni in System.Net.NetworkInformation.NetworkInterface.GetAllNetworkInterfaces())
                {
                    if (ni.OperationalStatus != System.Net.NetworkInformation.OperationalStatus.Up || ni.NetworkInterfaceType == System.Net.NetworkInformation.NetworkInterfaceType.Loopback) continue;
                    foreach (var ua in ni.GetIPProperties().UnicastAddresses)
                        if (ua.Address.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork) list.Add($"{scheme}://{ua.Address}{port}");
                }
            }
            catch (Exception) { }
            list.Add($"{scheme}://{Environment.MachineName}{port}");
        }
        else if (!host.Equals("localhost", StringComparison.OrdinalIgnoreCase) && host != "127.0.0.1") list.Add(prefix.TrimEnd('/'));
        return list;
    }

    // ---------- setup ----------
    /// <summary>Reads and checks the routes, then starts listening (so a busy port or missing right shows at once).</summary>
    public static (HttpListener listener, ApiMockOptions options) Open(StubConfig c)
    {
        if (string.IsNullOrWhiteSpace(c.ApiRoutesFile)) throw new InvalidOperationException("Stub (API): choose the routes file (columns Name, Method, Path, Match, Status, ContentType, Headers, Response, DelaySeconds)");
        string file = Abs(RunContext.Resolve(c.ApiRoutesFile));
        if (!File.Exists(file)) throw new InvalidOperationException("Stub (API): routes file not found: " + file);
        var routes = LoadRoutes(file, string.IsNullOrWhiteSpace(c.ApiRoutesSheet) ? "Routes" : c.ApiRoutesSheet.Trim());

        string prefix = RunContext.Resolve(c.ApiPrefix).Trim();
        if (prefix.Length == 0) throw new InvalidOperationException("Stub (API): listen address is empty (e.g. http://localhost:8080/)");
        if (!prefix.EndsWith('/')) prefix += "/";
        if (!prefix.StartsWith("http://", StringComparison.OrdinalIgnoreCase) && !prefix.StartsWith("https://", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException($"Stub (API): listen address “{prefix}” must start with http:// (e.g. http://localhost:8080/)");

        ApiSpec? spec = null;
        string specSheet = string.IsNullOrWhiteSpace(c.ApiSpecSheet) ? "Spec" : c.ApiSpecSheet.Trim();
        if (!specSheet.Equals("Spec", StringComparison.OrdinalIgnoreCase) || HasSheet(file, specSheet))    // the default name is optional, a name typed by the user must exist
        {
            spec = ApiSpec.Load(file, specSheet, int.TryParse(c.Seed, out var sd) ? new Random(sd) : new Random());
            if (spec.FieldCount == 0) spec = null;
        }
        var options = new ApiMockOptions
        {
            Spec = spec, Routes = routes, Prefix = prefix, RequestCount = c.ApiRequestCount, IdleSeconds = Math.Max(1, c.ApiIdleSeconds),
            DelaySeconds = c.DelaySeconds, LogFolder = Abs(RunContext.Resolve(c.Folder))
        };
        var listener = new HttpListener();
        try { listener.Prefixes.Add(prefix); listener.Start(); }
        catch (Exception ex) when (ex is HttpListenerException or ArgumentException)
        {
            listener.Close();
            throw new InvalidOperationException($"Stub (API): cannot listen on {prefix}: {ex.Message}. The port may be in use. A host other than localhost needs administrator rights (or run once as administrator: netsh http add urlacl url={prefix} user=%USERNAME%). For calls from another PC also open the firewall: netsh advfirewall firewall add rule name=\"TestFlow API mock\" dir=in action=allow protocol=TCP localport={PrefixRx.Match(prefix).Groups[3].Value.TrimStart(':')}");
        }
        return (listener, options);
    }

    static bool HasSheet(string file, string sheet)
    {
        try { ExcelIO.ReadGrid(file, sheet); return true; }
        catch (InvalidDataException ex) when (ex.Message.StartsWith("Sheet “")) { return false; }
    }

    static List<ApiRoute> LoadRoutes(string file, string sheet)
    {
        var list = new List<ApiRoute>();
        foreach (var row in ExcelIO.ReadRows(file, sheet, headerRow: 1))
        {
            string Get(string col) => row.FirstOrDefault(x => x.Key.Equals(col, StringComparison.OrdinalIgnoreCase)).Value?.Trim() ?? "";
            string name = Get("Name"), path = Get("Path"), body = Get("Response");
            if (name.Length == 0 && path.Length == 0 && body.Length == 0 && Get("Status").Length == 0) continue;
            if (name.Length == 0) name = "row " + (list.Count + 1);
            InvalidOperationException Bad(string why) => new($"Stub (API): route “{name}”: {why}");

            string method = Get("Method").ToUpperInvariant();
            if (method is "" or "ANY") method = "*";
            int status = 200;
            if (Get("Status").Length > 0 && (!int.TryParse(Get("Status"), out status) || status < 100 || status > 599)) throw Bad($"Status “{Get("Status")}” is not an HTTP status code");

            var match = new List<(string, char, string)>();
            foreach (var line in Get("Match").Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                var m = Regex.Match(line, @"^([^=~]+?)\s*([=~])\s*(.*)$");
                if (m.Success) match.Add((m.Groups[1].Value, m.Groups[2].Value[0], m.Groups[3].Value));
                else match.Add((line, '?', ""));                       // a key alone: must be present
            }

            var headers = new List<(string, string)>();
            foreach (var line in Get("Headers").Split(new[] { '\n', '\r' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            {
                int colon = line.IndexOf(':');
                if (colon < 1) throw Bad($"Headers line “{line}” must be Name: value");
                headers.Add((line[..colon].Trim(), line[(colon + 1)..].Trim()));
            }

            // not a body but a file name (relative to the workbook): for bodies too long for a cell
            if (body.Length > 0 && body[0] is not ('{' or '[' or '<') && Regex.IsMatch(body, @"^[\w\-. \\/]+\.(json|xml|txt|csv|html)$", RegexOptions.IgnoreCase))
            {
                var bp = Path.Combine(Path.GetDirectoryName(file)!, body);
                if (!File.Exists(bp)) throw Bad($"response file not found: {bp}");
                body = File.ReadAllText(bp).Trim();
            }
            if (body.Equals("spec", StringComparison.OrdinalIgnoreCase)) body = "";      // blank / spec = built from the Spec sheet's Response rows
            string ct = Get("ContentType");
            if (ct.Length == 0) ct = body.StartsWith('<') ? "application/xml" : body.Length == 0 || body[0] is '{' or '[' ? "application/json" : "text/plain";

            Regex rx;
            try { rx = PathRegex(path); }
            catch (ArgumentException ex) { throw Bad($"Path “{path}” is not usable: {ex.Message}"); }
            list.Add(new ApiRoute(name, method, rx, path.Length == 0 ? "*" : path, match, status, ct, headers, body,
                int.TryParse(Get("DelaySeconds"), out var d) && d >= 0 ? d : null));
        }
        if (list.Count == 0) throw new InvalidOperationException($"Stub (API): sheet “{sheet}” has no routes (needs the columns Path and Response; use Path * as a catch-all)");
        return list;
    }

    /// <summary>/api/accounts/{id} (a {name} is one path segment and becomes path.name), * = anything, blank = any path. Case is ignored.</summary>
    static Regex PathRegex(string path)
    {
        var p = path.Trim();
        if (p.Length == 0) p = "*";
        if (p != "*" && !p.StartsWith('/') && !p.StartsWith('*')) p = "/" + p;
        var sb = new StringBuilder("^");
        foreach (Match t in Regex.Matches(p, @"\{(\w+)\}|\*|[^{}*]+"))
        {
            if (t.Value == "*") sb.Append(".*");
            else if (t.Groups[1].Success) sb.Append($"(?<{t.Groups[1].Value}>[^/]+)");
            else sb.Append(Regex.Escape(t.Value));
        }
        sb.Append("/?$");
        return new Regex(sb.ToString(), RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);
    }

    // ---------- matching and reply ----------
    public static ApiRoute? Find(IEnumerable<ApiRoute> routes, ApiRequest r)
    {
        foreach (var route in routes)
        {
            if (route.Method != "*" && !route.Method.Equals(r.Method, StringComparison.OrdinalIgnoreCase)) continue;
            var pm = route.PathRx.Match(r.Path.Length > 1 ? r.Path : "/");
            if (!pm.Success) continue;
            var pars = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            foreach (Group g in pm.Groups) if (g.Success && !int.TryParse(g.Name, out _)) pars[g.Name] = Uri.UnescapeDataString(g.Value);
            r.PathParams = pars;
            bool ok = route.Match.All(m =>
            {
                var v = r.Get(m.Key);
                return m.Op switch { '=' => string.Equals(v, m.Value, StringComparison.Ordinal), '~' => v != null && v.Contains(m.Value, StringComparison.OrdinalIgnoreCase), _ => !string.IsNullOrEmpty(v) };
            });
            if (ok) return route;
        }
        return null;
    }

    static readonly Regex Rx = new(@"\{(req|now):([^{}|]+)(?:\|([^{}]*))?\}|\{guid\}", RegexOptions.Compiled);

    /// <summary>{req:query.x} {req:path.id} {req:header.X} {req:json.a.b} {req:xml.A/B} {req:body} {req:json.a|default} · {now:yyyy-MM-dd} · {guid} · {var:x} (saved value).</summary>
    public static string Render(ApiRoute route, ApiRequest r) => Expand(route.Body, r, route.Name);

    internal static string Expand(string template, ApiRequest r, string who)
    {
        string t = RunContext.Resolve(template);
        char first = t.TrimStart().FirstOrDefault();
        return Rx.Replace(t, m =>
        {
            if (!m.Groups[1].Success) return Guid.NewGuid().ToString();
            if (m.Groups[1].Value == "now") return DateTime.Now.ToString(m.Groups[2].Value, System.Globalization.CultureInfo.InvariantCulture);
            var v = r.Get(m.Groups[2].Value.Trim()) ?? (m.Groups[3].Success ? m.Groups[3].Value : null)
                ?? throw new InvalidOperationException($"route “{who}” needs {m.Value}, which is not in the request (add |default to allow that)");
            return first is '{' or '[' ? JsonEncodedText.Encode(v).ToString() : first == '<' ? System.Security.SecurityElement.Escape(v) : v;
        });
    }

    // ---------- listener ----------
    /// <summary>Answers calls until cancelled or RequestCount calls were handled. Never throws: problems are in the result. Closes the listener.</summary>
    public static async Task<MqStubResult> ListenAsync(HttpListener listener, ApiMockOptions o, Action<string, string> log, CancellationToken ct)
    {
        var result = new MqStubResult(); var gate = new object();
        var work = new List<Task>(); int started = 0; var last = DateTime.UtcNow;
        string run = DateTime.Now.ToString("yyyyMMdd_HHmmss");
        Task<HttpListenerContext>? pending = null;
        try
        {
            while (!ct.IsCancellationRequested && (o.RequestCount <= 0 || started < o.RequestCount))
            {
                pending ??= listener.GetContextAsync();
                if (await Task.WhenAny(pending, Task.Delay(PollMs, ct)) != pending)
                {
                    if (o.RequestCount > 0 && (DateTime.UtcNow - last).TotalSeconds >= o.IdleSeconds)
                    {
                        result.Error = $"no call for {o.IdleSeconds} s (expected {o.RequestCount}, got {started})";
                        break;
                    }
                    continue;
                }
                var ctx = await pending; pending = null;
                last = DateTime.UtcNow;
                int no = ++started;
                work.Add(Task.Run(async () =>
                {
                    bool ok = await HandleAsync(ctx, o, no, run, log, ct);
                    lock (gate) { if (ok) result.Answered++; else result.Failed++; }
                }));
            }
        }
        catch (OperationCanceledException) { }
        catch (Exception ex) { result.Error = ex.Message; }
        try { await Task.WhenAll(work); } catch (Exception ex) { result.Error ??= ex.Message; }
        try { listener.Close(); } catch (Exception) { }
        if (pending != null) { try { await pending; } catch (Exception) { } }     // the closed listener ends the open wait
        return result;
    }

    static async Task<bool> HandleAsync(HttpListenerContext ctx, ApiMockOptions o, int no, string run, Action<string, string> log, CancellationToken ct)
    {
        var req = ctx.Request; var res = ctx.Response;
        string label = $"{req.HttpMethod} {req.Url?.AbsolutePath}";
        ApiRequest? r = null; bool admin = false;
        var bad = new List<string>();
        int status = 500; string body = "", ctype = "application/json"; var headers = new List<(string, string)>(); bool ok = false; string routeName = "";
        try
        {
            string text;
            using (var sr = new StreamReader(req.InputStream, req.ContentEncoding ?? Encoding.UTF8)) text = await sr.ReadToEndAsync(ct);
            r = new ApiRequest { Method = req.HttpMethod, Path = Uri.UnescapeDataString(req.Url?.AbsolutePath ?? "/"), Body = text, Query = req.QueryString, Headers = req.Headers };
            Save(o, $"{run}_{no:000}_request.txt", $"{req.HttpMethod} {req.Url?.PathAndQuery}\r\n{string.Join("\r\n", req.Headers.AllKeys.Select(k => k + ": " + req.Headers[k]))}\r\n\r\n{text}");

            admin = r.Path.TrimEnd('/').Equals("/__mock/calls", StringComparison.OrdinalIgnoreCase);
            var route = admin ? null : Find(o.Routes, r);
            if (admin)      // built-in: GET = the calls received so far (JSON), DELETE = forget them
            {
                routeName = "built-in /__mock/calls"; ok = true;
                if (req.HttpMethod == "DELETE") { lock (o.Calls) o.Calls.Clear(); status = 204; body = ""; }
                else { lock (o.Calls) body = JsonSerializer.Serialize(o.Calls); status = 200; }
            }
            else if (route == null)
            {
                status = 404; body = JsonSerializer.Serialize(new { error = "no mock route matches", method = r.Method, path = r.Path });
                log("FAIL", $"Stub (API): call {no} {label}: no route matches (add a route, or Path * as a catch-all)");
            }
            else
            {
                routeName = route.Name;
                bad = o.Spec?.Validate(route, r) ?? new List<string>();
                if (bad.Count > 0)      // the caller's request breaks the spec (required / type / Data Format / length)
                {
                    status = 400; ctype = "application/json";
                    body = JsonSerializer.Serialize(new { code = "400", message = "Request does not match the spec", errors = bad });
                    log("FAIL", $"Stub (API): call {no} {label}: request does not match the spec: {string.Join("; ", bad)}");
                }
                else
                {
                    body = route.Body.Length > 0 ? Render(route, r) : o.Spec?.BuildResponse(route, r) ?? "";
                    status = route.Status; ctype = route.ContentType; headers = route.Headers.ToList();
                    int delay = route.DelaySeconds ?? o.DelaySeconds;
                    if (delay > 0) await Task.Delay(TimeSpan.FromSeconds(delay), ct);
                    ok = true;
                }
            }
        }
        catch (OperationCanceledException) { log("FAIL", $"Stub (API): stopped before call {no} {label} was answered"); }
        catch (Exception ex) when (ex is InvalidOperationException or IOException or FormatException or ArgumentException)
        {
            status = 500; body = JsonSerializer.Serialize(new { error = ex.Message });
            log("FAIL", $"Stub (API): call {no} {label} not answered: {ex.Message}");
        }
        try
        {
            res.StatusCode = status; res.ContentType = ctype + (ctype.Contains("charset", StringComparison.OrdinalIgnoreCase) || !ctype.StartsWith("text") && !ctype.Contains("json") && !ctype.Contains("xml") ? "" : "; charset=utf-8");
            foreach (var (n, v) in headers)
                if (!n.Equals("Content-Type", StringComparison.OrdinalIgnoreCase) && !n.Equals("Content-Length", StringComparison.OrdinalIgnoreCase)) res.AddHeader(n, v);
            var bytes = Encoding.UTF8.GetBytes(body);
            bool noBody = status is 204 or 304 || req.HttpMethod == "HEAD";
            res.ContentLength64 = noBody ? 0 : bytes.Length;
            if (!noBody) await res.OutputStream.WriteAsync(bytes);
            res.Close();
            if (r != null && !admin)
                lock (o.Calls)
                {
                    if (o.Calls.Count >= 500) o.Calls.RemoveAt(0);
                    o.Calls.Add(new Dictionary<string, object?>
                    {
                        ["no"] = no, ["time"] = DateTime.Now.ToString("yyyy-MM-ddTHH:mm:ss.fff"), ["method"] = r.Method, ["path"] = r.Path,
                        ["query"] = req.Url?.Query ?? "", ["headers"] = req.Headers.AllKeys.Where(k => k != null).ToDictionary(k => k!, k => req.Headers[k]),
                        ["body"] = r.Body, ["json"] = r.Json?.RootElement.Clone(), ["route"] = routeName, ["status"] = status, ["specErrors"] = bad
                    });
                }
            if (ok) { Save(o, $"{run}_{no:000}_response.txt", $"{status}\r\n\r\n{body}"); log("PASS", $"Stub (API): call {no} {label} answered {status} with “{routeName}”"); }
        }
        catch (Exception ex) when (ex is HttpListenerException or IOException or ObjectDisposedException)
        {
            log("FAIL", $"Stub (API): call {no} {label}: the caller went away: {ex.Message}"); ok = false;
        }
        return ok;
    }

    static void Save(ApiMockOptions o, string name, string text)
    {
        if (o.LogFolder.Length == 0) return;
        try { Directory.CreateDirectory(o.LogFolder); File.WriteAllText(Path.Combine(o.LogFolder, name), text, new UTF8Encoding(false)); }
        catch (IOException) { }
    }
}
