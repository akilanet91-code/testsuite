using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;
using System.Xml;
using System.Xml.Linq;

namespace TestFlow;

/// <summary>One row of the reply sheet: Name, Request (sample), Match, Response, Copy, DelaySeconds.</summary>
public sealed record MqRule(string Name, IReadOnlyList<(string Path, string Value)> Match, string Template, int? DelaySeconds,
    IReadOnlyList<(string To, string From, int Width)> Copy);

/// <summary>Chooses the XML reply for an XML request. Pure text work: no queue or Excel access.</summary>
public static class MqReplyRules
{
    // used when a row has a sample request but no Match
    static readonly string[] DefaultMatch = { "SvcRq/ChannelId", "SvcRq/SvcCode" };
    // used when Copy is blank: the reply carries the id of the request it answers
    static readonly (string To, string From) DefaultCopy = ("SvcRs/SvcRqId", "SvcRq/SvcRqId");

    /// <summary>
    /// Match: one condition per line, all must be true. path=value compares with that value; a path alone compares with the
    /// value in the sample Request. Blank with a sample Request = same ChannelId and SvcCode. * = any request.
    /// Copy: ResponsePath=RequestPath per line (RequestPath:18 = pad with leading zeros to 18). Blank = the request id; - = nothing.
    /// </summary>
    public static MqRule Create(string name, string match, string template, string delay, string sample = "", string copy = "")
    {
        InvalidOperationException Bad(string why) => new($"Stub (MQ): reply “{name}”: {why}");
        static string[] Lines(string t) => t.Split(new[] { '\n', '\r', ';' }, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        XDocument Xml(string what, string text)
        {
            try { return ParseXml(text); }
            catch (XmlException ex) { throw Bad($"{what} is not well-formed XML: {ex.Message}"); }
        }

        var request = sample.Trim().Length > 0 ? Xml("Request", sample) : null;
        var conditions = new List<(string, string)>();
        if (match.Trim() != "*")
        {
            var lines = Lines(match);
            if (lines.Length == 0 && request != null) lines = DefaultMatch.Where(p => Value(request, p) != null).ToArray();
            foreach (var line in lines)
            {
                int eq = line.LastIndexOf('=');
                if (eq > 0) { conditions.Add((line[..eq].Trim(), line[(eq + 1)..].Trim())); continue; }
                if (request == null) throw Bad($"Match line “{line}” needs =value, or fill the Request column");
                conditions.Add((line, Value(request, line) ?? throw Bad($"“{line}” is not in the sample Request")));
            }
            if (conditions.Count == 0) throw Bad("fill Request or Match (use * for any request)");
        }

        var copies = new List<(string, string, int)>();
        if (copy.Trim().Length == 0)
        {
            // only when the response has that element; a response with {placeholders} outside elements is handled by Render
            if (template.Contains("SvcRqId") && Element(Xml("Response", template), DefaultCopy.To) != null)
                copies.Add((DefaultCopy.To, DefaultCopy.From, 0));
        }
        else if (copy.Trim() != "-")
        {
            var response = Xml("Response", template);
            foreach (var line in Lines(copy))
            {
                int eq = line.IndexOf('=');
                if (eq < 1) throw Bad($"Copy line “{line}” must be ResponsePath=RequestPath");
                string to = line[..eq].Trim(), from = line[(eq + 1)..].Trim(); int width = 0;
                int colon = from.LastIndexOf(':');
                if (colon > 0 && int.TryParse(from[(colon + 1)..], out width)) from = from[..colon].Trim();
                if (Element(response, to) == null) throw Bad($"Copy: “{to}” is not in the Response");
                copies.Add((to, from, width));
            }
        }
        return new MqRule(name, conditions, template.Trim(), int.TryParse(delay, out var d) && d >= 0 ? d : null, copies);
    }

    public static XDocument ParseXml(string text)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        using var reader = XmlReader.Create(new StringReader(text.Trim('\0', ' ', '\r', '\n', '\t', '\uFEFF', '\u0085')), settings);
        return XDocument.Load(reader, LoadOptions.PreserveWhitespace | LoadOptions.SetLineInfo);
    }

    /// <summary>Path such as AccountNo, Header/AccountNo or Header/@id. The first name is searched anywhere, the rest are children.
    /// Namespaces and case are ignored. Null when not found.</summary>
    public static string? Value(XDocument doc, string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;
        static bool Is(XName n, string s) => n.LocalName.Equals(s, StringComparison.OrdinalIgnoreCase);

        IEnumerable<XElement> found = parts[0].StartsWith('@') ? doc.Descendants() : doc.Descendants().Where(e => Is(e.Name, parts[0]));
        for (int i = parts[0].StartsWith('@') ? 0 : 1; i < parts.Length; i++)
        {
            var part = parts[i];
            if (part.StartsWith('@'))
                return found.SelectMany(e => e.Attributes()).FirstOrDefault(a => Is(a.Name, part[1..]))?.Value.Trim();
            found = found.SelectMany(e => e.Elements()).Where(e => Is(e.Name, part));
        }
        return found.FirstOrDefault()?.Value.Trim();
    }

    /// <summary>The first element at a path (same rules as Value, without @attributes).</summary>
    static XElement? Element(XDocument doc, string path)
    {
        var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (parts.Length == 0) return null;
        var found = doc.Descendants().Where(e => e.Name.LocalName.Equals(parts[0], StringComparison.OrdinalIgnoreCase));
        foreach (var part in parts.Skip(1))
            found = found.SelectMany(e => e.Elements()).Where(e => e.Name.LocalName.Equals(part, StringComparison.OrdinalIgnoreCase));
        return found.FirstOrDefault();
    }

    /// <summary>Replaces the text of one element and leaves every other character of the message as it was.</summary>
    static string SetText(string xml, string path, string value)
    {
        var element = Element(ParseXml(xml), path)!;
        if (element.HasElements) throw new InvalidOperationException($"Copy: “{path}” has child elements, only a value can be replaced");
        var at = (IXmlLineInfo)element;
        int start = 0;
        for (int line = 1; line < at.LineNumber; line++) start = xml.IndexOf('\n', start) + 1;
        start += at.LinePosition - 1;                               // first character of the element name
        int end = start;
        for (char quote = '\0'; quote != '\0' || xml[end] != '>'; end++)   // end of the start tag; '>' may appear inside an attribute
            if (quote == '\0' && xml[end] is '"' or '\'') quote = xml[end];
            else if (xml[end] == quote) quote = '\0';
        var escaped = System.Security.SecurityElement.Escape(value);
        if (xml[end - 1] == '/')                                    // <Name/> becomes <Name>value</Name>
        {
            var name = xml[start..(end - 1)].Split(new[] { ' ', '\t', '\r', '\n' })[0];
            return xml[..(end - 1)].TrimEnd() + ">" + escaped + "</" + name + ">" + xml[(end + 1)..];
        }
        int close = xml.IndexOf("</", end, StringComparison.Ordinal);
        return xml[..(end + 1)] + escaped + xml[close..];
    }

    public static MqRule? Find(IEnumerable<MqRule> rules, XDocument request) =>
        rules.FirstOrDefault(r => r.Match.All(m => string.Equals(Value(request, m.Path), m.Value, StringComparison.Ordinal)));

    static readonly Regex Rx = new(@"\{(req|now):([^{}]+)\}|\{guid\}", RegexOptions.Compiled);

    /// <summary>{req:path} = value from the request, {now:yyyyMMddHHmmss} = date/time, {guid}. The result must be well-formed XML.</summary>
    public static string Render(MqRule rule, XDocument request)
    {
        var reply = Rx.Replace(rule.Template, m =>
        {
            if (!m.Groups[1].Success) return Guid.NewGuid().ToString();
            if (m.Groups[1].Value == "now") return DateTime.Now.ToString(m.Groups[2].Value, CultureInfo.InvariantCulture);
            var v = Value(request, m.Groups[2].Value)
                ?? throw new InvalidOperationException($"reply “{rule.Name}” needs {m.Value}, which is not in the request");
            return System.Security.SecurityElement.Escape(v);
        });
        reply = reply.Trim();       // line numbers are counted from the first character
        try
        {
            ParseXml(reply);
            foreach (var (to, from, width) in rule.Copy)
            {
                var v = Value(request, from) ?? throw new InvalidOperationException($"reply “{rule.Name}” copies “{from}”, which is not in the request");
                reply = SetText(reply, to, width > 0 ? v.PadLeft(width, '0') : v);
            }
        }
        catch (XmlException ex) { throw new InvalidOperationException($"reply “{rule.Name}” is not well-formed XML: {ex.Message}"); }
        return reply;
    }
}
