using System.Globalization;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;

namespace TestFlow;

/// <summary>One field of an API request or response in the spec sheet.</summary>
public sealed class ApiSpecField
{
    public string Path = "", Type = "string", Format = "", Default = "", From = "", Generator = "", Remarks = "";
    public bool Required, HasDefault;
    public int MaxLen, Decimals = -1;
}

/// <summary>
/// The "Spec" sheet of the API mock workbook: one row per field of a request or a response, e.g.
///   Endpoint | Direction | Field Path | Data Type | Data Format | Length | Required | Default Value | From Request | Generator | Remarks
/// Request rows CHECK what the caller sends (required, type, Data Format such as yyyyMMdd, length): a wrong request gets 400 and a failed
/// node. Response rows BUILD the JSON body of a route whose Response cell is blank (or "spec"). Columns are found by name.
/// Endpoint is "METHOD /path/{id}" exactly as the route's Method and Path (Method may be left out = any). Direction is Request or Response (blank = Response).
/// Field Path: a.b.c or items[0].sku. Data Type: string | int | decimal | bool | date. Data Format: date pattern (yyyyMMdd, YYYY-MM-DD HH:MM:SS, iso8601 ...).
/// Length: 20, or 12,2 for a decimal (digits, decimals). Response value: From Request (json.x, path.id, query.x, header.X) > Default Value (placeholders
/// {req:..} {now:..} {guid} {var:x}; now / today for dates) > Generator (seq:1, int:1-100, decimal:0-500:2, date:..., choice:A|B, const:X, text:8, name, email, bool, guid) > a value made from Data Type.
/// </summary>
public sealed class ApiSpec
{
    readonly Dictionary<string, List<ApiSpecField>> req = new(StringComparer.OrdinalIgnoreCase), res = new(StringComparer.OrdinalIgnoreCase);
    Random rnd = new(); int calls;
    public int FieldCount => req.Values.Sum(v => v.Count) + res.Values.Sum(v => v.Count);

    static string N(string? s) => Regex.Replace((s ?? "").ToLowerInvariant(), "[^a-z0-9]", "");
    static string Pick(Dictionary<string, string> row, params string[] names) =>
        row.FirstOrDefault(kv => names.Contains(N(kv.Key))).Value?.Trim() ?? "";

    static string NormPath(string p) { p = p.Trim(); if (!p.StartsWith('/') && p != "*") p = "/" + p; return p.Length > 1 ? p.TrimEnd('/') : p; }

    static string Key(string endpoint)
    {
        var m = Regex.Match(endpoint.Trim(), @"^(GET|POST|PUT|DELETE|PATCH|HEAD|OPTIONS|ANY|\*)\s+(\S.*)$", RegexOptions.IgnoreCase);
        if (!m.Success) return "* " + NormPath(endpoint);
        string method = m.Groups[1].Value.ToUpperInvariant();
        return (method == "ANY" ? "*" : method) + " " + NormPath(m.Groups[2].Value);
    }

    public static ApiSpec Load(string file, string sheet, Random rnd)
    {
        var spec = new ApiSpec { rnd = rnd };
        var (grid, used) = ExcelIO.ReadGrid(file, sheet);
        var rows = SheetGrid.ToRows(grid).rows;
        int n = 0;
        foreach (var row in rows)
        {
            n++;
            string endpoint = Pick(row, "endpoint", "api", "route", "url", "operation"), path = Pick(row, "fieldpath", "field", "fieldname", "path", "jsonpath", "name");
            if (path.Length == 0 || endpoint.Length == 0) continue;
            InvalidOperationException Bad(string why) => new($"Stub (API): spec sheet “{used}”, row {n + 1}, field “{path}”: {why}");

            string dir = N(Pick(row, "direction", "in/out", "kind", "message"));
            bool request = dir is "request" or "req" or "in" or "input";
            var f = new ApiSpecField { Path = path.Trim() };
            string type = Pick(row, "datatype", "type").ToLowerInvariant(), lenS = Pick(row, "length", "maxlength", "size");
            var tm = Regex.Match(type, @"^(\w+)\s*\(\s*(\d+)\s*(?:,\s*(\d+))?\s*\)$");
            if (tm.Success) { type = tm.Groups[1].Value; if (lenS.Length == 0) lenS = tm.Groups[2].Value + (tm.Groups[3].Success ? "," + tm.Groups[3].Value : ""); }
            f.Type = type switch
            {
                "int" or "integer" or "long" or "bigint" or "smallint" => "int",
                "decimal" or "number" or "numeric" or "double" or "float" or "money" => "decimal",
                "bool" or "boolean" => "bool",
                "date" or "datetime" or "timestamp" or "time" => "date",
                "object" or "array" or "list" => "",
                _ => "string"
            };
            if (f.Type == "") continue;                                  // structure rows are not needed: the path creates the objects
            if (lenS.Length > 0)
            {
                var lm = Regex.Match(lenS, @"^(\d+)(?:\s*[,.]\s*(\d+))?$");
                if (!lm.Success) throw Bad($"Length “{lenS}” must be a number, or 12,2 (digits, decimals)");
                f.MaxLen = int.Parse(lm.Groups[1].Value); if (lm.Groups[2].Success) f.Decimals = int.Parse(lm.Groups[2].Value);
            }
            f.Format = NormFormat(Pick(row, "dataformat", "dateformat", "format"), Bad);
            if (f.Type == "date" && f.Format.Length == 0) f.Format = "yyyy-MM-dd";
            f.Required = Pick(row, "required", "mandatory", "mandatoryoptional", "mo").ToLowerInvariant() is "yes" or "y" or "true" or "1" or "m" or "x" or "mandatory" or "required";
            f.Default = Pick(row, "defaultvalue", "default"); f.HasDefault = f.Default.Length > 0;
            f.From = Pick(row, "fromrequest", "copyfrom", "source", "from"); f.Generator = Pick(row, "generator");
            f.Remarks = Pick(row, "remarks", "notes", "description");
            var map = request ? spec.req : spec.res;
            var key = Key(endpoint);
            if (!map.TryGetValue(key, out var list)) map[key] = list = new();
            list.Add(f);
        }
        return spec;
    }

    /// <summary>"" | iso8601 | YYYY-MM-DD HH:MM:SS style | .NET style. Throws on anything that is not a date / time pattern.</summary>
    static string NormFormat(string f, Func<string, InvalidOperationException> bad)
    {
        f = f.Trim().Trim('"', '“', '”');
        if (f.Length == 0) return "";
        if (f.Equals("iso8601", StringComparison.OrdinalIgnoreCase) || f.Equals("iso", StringComparison.OrdinalIgnoreCase)) return "yyyy-MM-dd'T'HH:mm:ss";
        if (f.Contains('\'')) return f;
        if (!Regex.IsMatch(f, @"^[YyMmDdHhSsfFzZT/\-:. ,]+$") || !Regex.IsMatch(f, @"[YyDdHh]"))
            throw bad($"Data Format “{f}” is not a date / time pattern (use e.g. yyyyMMdd, yyyy-MM-dd, YYYY-MM-DD HH:MM:SS, iso8601)");
        return FsdSpec.ToNetFormat(f);
    }

    // ---------- lookup ----------
    List<ApiSpecField> For(Dictionary<string, List<ApiSpecField>> map, ApiRoute route)
    {
        string path = NormPath(route.PathText);
        foreach (var k in new[] { route.Method + " " + path, "* " + path })
            if (map.TryGetValue(k, out var l)) return l;
        return new();
    }

    // ---------- request check ----------
    /// <summary>Errors of the request against the spec's Request rows for this route. Empty = fine (or no Request rows).</summary>
    public List<string> Validate(ApiRoute route, ApiRequest r)
    {
        var errors = new List<string>(); var fields = For(req, route);
        if (fields.Count == 0) return errors;
        var doc = r.Json;
        if (doc == null) { errors.Add(r.Body.Trim().Length == 0 ? "the request body is empty (JSON expected)" : "the request body is not valid JSON"); return errors; }
        foreach (var f in fields)
        {
            bool found = ApiDbVerifier.TryGetPath(doc.RootElement, f.Path, out var v, deep: false);
            if (!found || v.Length == 0) { if (f.Required) errors.Add($"{f.Path} is required"); continue; }
            switch (f.Type)
            {
                case "int": if (!long.TryParse(v, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _)) errors.Add($"{f.Path} must be a whole number, got “{v}”"); break;
                case "decimal":
                    if (!decimal.TryParse(v, NumberStyles.Number, CultureInfo.InvariantCulture, out var d)) errors.Add($"{f.Path} must be a number, got “{v}”");
                    else if (f.Decimals >= 0 && Math.Round(d, f.Decimals) != d) errors.Add($"{f.Path} has more than {f.Decimals} decimals: {v}");
                    break;
                case "bool": if (!bool.TryParse(v, out _)) errors.Add($"{f.Path} must be true or false, got “{v}”"); break;
                case "date": if (!DateTime.TryParseExact(v, f.Format, CultureInfo.InvariantCulture, DateTimeStyles.None, out _)) errors.Add($"{f.Path} must match {f.Format}, got “{v}”"); break;
            }
            int len = f.Type is "int" or "decimal" ? v.Count(char.IsDigit) : v.Length;
            if (f.MaxLen > 0 && len > f.MaxLen) errors.Add($"{f.Path} is longer than {f.MaxLen}: “{(v.Length > 30 ? v[..30] + "..." : v)}”");
        }
        return errors;
    }

    // ---------- response build ----------
    /// <summary>The JSON body from the Response rows of this route, or null when the spec has none for it.</summary>
    public string? BuildResponse(ApiRoute route, ApiRequest r)
    {
        var fields = For(res, route);
        if (fields.Count == 0) return null;
        int no; lock (this) no = ++calls;
        JsonNode? root = null;
        foreach (var f in fields)
        {
            try { root = Set(root, f.Path, Value(f, r, no, route.Name)); }
            catch (InvalidCastException) { throw new InvalidOperationException($"Stub (API): route “{route.Name}”: spec path “{f.Path}” conflicts with another field (an object and a list at the same place)"); }
        }
        return root?.ToJsonString();
    }

    JsonNode? Value(ApiSpecField f, ApiRequest r, int no, string who)
    {
        string? s = null;
        if (f.From.Length > 0) s = r.Get(f.From);
        if (s == null && f.HasDefault)
        {
            if (f.Default.Equals("null", StringComparison.OrdinalIgnoreCase)) return null;
            s = f.Default.Equals("now", StringComparison.OrdinalIgnoreCase) || f.Default.Equals("today", StringComparison.OrdinalIgnoreCase) ? f.Default : ApiMockService.Expand(f.Default, r, who + " / " + f.Path);
        }
        if (s == null && f.Generator.Length > 0) lock (this) s = StubFileService.Generate(f.Generator, no, rnd);
        if (s == null) lock (this) s = Auto(f, no);
        return Typed(f, s);
    }

    string Auto(ApiSpecField f, int no)
    {
        int len = f.MaxLen > 0 ? f.MaxLen : 10;
        return f.Type switch
        {
            "int" => StubFileService.Generate($"int:1-{(long)Math.Pow(10, Math.Clamp(len, 1, 6)) - 1}", no, rnd),
            "decimal" => StubFileService.Generate($"decimal:1-{(long)Math.Pow(10, Math.Clamp(len - Math.Max(0, f.Decimals), 1, 5)) - 1}:{(f.Decimals >= 0 ? f.Decimals : 2)}", no, rnd),
            "bool" => StubFileService.Generate("bool", no, rnd),
            "date" => "now",
            _ => StubFileService.Generate("text:" + Math.Min(len, 10), no, rnd)
        };
    }

    static JsonNode? Typed(ApiSpecField f, string s)
    {
        var inv = CultureInfo.InvariantCulture;
        switch (f.Type)
        {
            case "int":
                if (decimal.TryParse(s, NumberStyles.Number, inv, out var i)) return JsonValue.Create((long)Math.Round(i, 0, MidpointRounding.AwayFromZero));
                throw new InvalidOperationException($"Stub (API): spec field “{f.Path}”: “{s}” is not a whole number");
            case "decimal":
                if (decimal.TryParse(s, NumberStyles.Number, inv, out var d)) return JsonValue.Create(Math.Round(d, f.Decimals >= 0 ? f.Decimals : 2, MidpointRounding.AwayFromZero));
                throw new InvalidOperationException($"Stub (API): spec field “{f.Path}”: “{s}” is not a number");
            case "bool":
                return JsonValue.Create(s.Trim().ToLowerInvariant() is "true" or "yes" or "y" or "1");
            case "date":
            {
                DateTime dt;
                if (s.Equals("now", StringComparison.OrdinalIgnoreCase) || s.Equals("today", StringComparison.OrdinalIgnoreCase)) dt = DateTime.Now;
                else if (!DateTime.TryParseExact(s, f.Format, inv, DateTimeStyles.None, out dt) && !DateTime.TryParse(s, inv, DateTimeStyles.None, out dt)) return JsonValue.Create(s);
                return JsonValue.Create(dt.ToString(f.Format, inv));
            }
            default:
                return JsonValue.Create(f.MaxLen > 0 && s.Length > f.MaxLen ? s[..f.MaxLen] : s);
        }
    }

    /// <summary>Puts value at a.b[0].c, creating the objects and lists on the way.</summary>
    static JsonNode Set(JsonNode? root, string path, JsonNode? value)
    {
        var toks = Regex.Matches(path, @"\[(\d+)\]|([^.\[\]]+)").Select(m => (idx: m.Groups[1].Success ? int.Parse(m.Groups[1].Value) : -1, name: m.Groups[2].Success ? m.Groups[2].Value : null)).ToList();
        if (toks.Count == 0) throw new InvalidOperationException($"Stub (API): spec field path “{path}” is empty");
        JsonNode cur = root ??= toks[0].name != null ? (JsonNode)new JsonObject() : new JsonArray();
        for (int i = 0; i < toks.Count; i++)
        {
            bool last = i == toks.Count - 1;
            JsonNode? Make() => toks[i + 1].name != null ? new JsonObject() : new JsonArray();
            var t = toks[i];
            if (t.name != null)
            {
                var o = (JsonObject)cur;
                if (last) o[t.name] = value; else cur = o[t.name] ?? (o[t.name] = Make())!;
            }
            else
            {
                var a = (JsonArray)cur;
                while (a.Count <= t.idx) a.Add(null);
                if (last) a[t.idx] = value; else cur = a[t.idx] ?? (a[t.idx] = Make())!;
            }
        }
        return root;
    }
}
