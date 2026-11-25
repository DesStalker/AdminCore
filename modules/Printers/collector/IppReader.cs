using System.Buffers.Binary;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json.Nodes;

namespace AdminCore.PrinterCollector;

internal sealed class IppReader(HttpClient http)
{
    private static readonly string[] Attributes = ["printer-name","printer-make-and-model","printer-location",
        "printer-state","printer-state-reasons","printer-pages-completed","printer-impressions-completed",
        "printer-supply","printer-supply-description"];
    private sealed record Attribute(byte Type, byte[] Bytes)
    {
        public string? AsText(int max = 240)
        {
            if (Type is not (0x30 or 0x41 or 0x42 or 0x44 or 0x35 or 0x36)) return null;
            var bytes = Bytes.AsSpan();
            if (Type is 0x35 or 0x36) // textWithLanguage / nameWithLanguage
            {
                if (bytes.Length < 4) return null;
                int start = 2 + BinaryPrimitives.ReadUInt16BigEndian(bytes);
                if (start + 2 > bytes.Length || start + 2 + BinaryPrimitives.ReadUInt16BigEndian(bytes[start..]) != bytes.Length) return null;
                bytes = bytes[(start + 2)..];
            }
            var value = Encoding.UTF8.GetString(bytes).Trim();
            return value.Length > 0 && value.Length <= max && !value.Any(char.IsControl) ? value : null;
        }
        public int? AsInt() => Type is 0x21 or 0x23 && Bytes.Length == 4 ? BinaryPrimitives.ReadInt32BigEndian(Bytes) : null;
    }

    internal static byte[] BuildRequest(Uri device, int requestId)
    {
        using var buffer = new MemoryStream();
        buffer.Write([1, 1, 0, 11]); // IPP/1.1, Get-Printer-Attributes
        Span<byte> id = stackalloc byte[4];
        BinaryPrimitives.WriteInt32BigEndian(id, requestId);
        buffer.Write(id);
        buffer.WriteByte(1);
        void Field(string text)
        {
            var bytes = Encoding.UTF8.GetBytes(text);
            Span<byte> length = stackalloc byte[2];
            BinaryPrimitives.WriteUInt16BigEndian(length, checked((ushort)bytes.Length));
            buffer.Write(length); buffer.Write(bytes);
        }
        void Add(byte type, string name, string value) { buffer.WriteByte(type); Field(name); Field(value); }
        Add(0x47, "attributes-charset", "utf-8");
        Add(0x48, "attributes-natural-language", "en");
        Add(0x45, "printer-uri", device.AbsoluteUri);
        for (var i = 0; i < Attributes.Length; i++)
            Add(0x44, i == 0 ? "requested-attributes" : "", Attributes[i]);
        buffer.WriteByte(3);
        return buffer.ToArray();
    }

    internal static JsonObject Parse(byte[] packet, int requestId)
    {
        if (packet.Length < 9 || packet[0] is not (1 or 2) || packet[2] != 0 ||
            BinaryPrimitives.ReadInt32BigEndian(packet.AsSpan(4)) != requestId)
            throw new InvalidDataException("Invalid IPP response.");
        var fields = new Dictionary<string,List<Attribute>>();
        int position = 8;
        byte group = 0;
        string? name = null;
        ReadOnlySpan<byte> Take()
        {
            if (position + 2 > packet.Length) throw new InvalidDataException();
            int length = BinaryPrimitives.ReadUInt16BigEndian(packet.AsSpan(position));
            position += 2;
            if (position + length > packet.Length) throw new InvalidDataException();
            var data = packet.AsSpan(position, length);
            position += length;
            return data;
        }
        bool ended = false;
        while (position < packet.Length)
        {
            byte tag = packet[position++];
            if (tag == 3) { ended = true; break; }
            if (tag < 0x10) { group = tag; name = null; continue; }
            var fieldName = Take();
            if (fieldName.Length > 0) name = Encoding.ASCII.GetString(fieldName);
            var field = Take();
            if (group != 4 || name == null || !Attributes.Contains(name)) continue;
            if (!fields.TryGetValue(name, out var values)) fields[name] = values = [];
            if (values.Count < 64) values.Add(new(tag, field.ToArray()));
        }
        if (!ended) throw new InvalidDataException("Incomplete IPP response.");
        List<Attribute> Values(string key) => fields.GetValueOrDefault(key) ?? [];
        var output = new JsonObject();
        void Put(string key, string? value) { if (value != null) output[key] = value; }
        void Counter(string key, string field)
        {
            if (Values(field).FirstOrDefault()?.AsInt() is int value && value >= 0) output[key] = value;
        }
        Put("deviceName", Values("printer-name").FirstOrDefault()?.AsText());
        Put("location", Values("printer-location").FirstOrDefault()?.AsText());
        Put("model", Values("printer-make-and-model").FirstOrDefault()?.AsText());
        Put("printerState", Values("printer-state").FirstOrDefault()?.AsInt() switch { 3 => "idle", 4 => "processing", 5 => "stopped", _ => null });
        Counter("pagesCompleted", "printer-pages-completed");
        Counter("impressionsCompleted", "printer-impressions-completed");
        var reasons = new JsonArray();
        foreach (var reason in Values("printer-state-reasons"))
            if (reason.AsText(180) is string value) reasons.Add(value);
        if (reasons.Count > 0) output["reasons"] = reasons;
        var supplies = new JsonArray();
        var descriptions = Values("printer-supply-description");
        var raw = Values("printer-supply");
        for (var i = 0; i < Math.Max(descriptions.Count, raw.Count); i++) {
            var supply = new JsonObject();
            if (descriptions.ElementAtOrDefault(i)?.AsText() is string label) supply["description"] = label;
            var parts = raw.ElementAtOrDefault(i)?.AsText(2048)?.Split(';') ?? [];
            foreach (var part in parts) {
                var kv = part.Split('=', 2);
                if (kv.Length != 2) continue;
                if (kv[0] is "unit" or "type" && kv[1].Length is > 0 and <= 60) supply[kv[0]] = kv[1];
                if (kv[0] is "level" or "maxcapacity" && int.TryParse(kv[1], out int n) && n >= 0)
                    supply[kv[0] == "level" ? "level" : "maxCapacity"] = n;
            }
            if (supply.Count > 0) supplies.Add(supply);
        }
        if (supplies.Count > 0) output["supplies"] = supplies;
        return output;
    }

    public async Task<JsonObject> PollAsync(Uri uri, CancellationToken ct)
    {
        var target = new UriBuilder(uri) { Scheme = uri.Scheme == "ipps" ? "https" : "http", Port = uri.Port < 0 ? 631 : uri.Port };
        int requestId = RandomNumberGenerator.GetInt32(1, int.MaxValue);
        using var payload = new ByteArrayContent(BuildRequest(uri, requestId));
        payload.Headers.ContentType = new MediaTypeHeaderValue("application/ipp");
        try {
            using var res = await http.PostAsync(target.Uri, payload, ct);
            if (!res.IsSuccessStatusCode || res.Content.Headers.ContentType?.MediaType != "application/ipp")
                return new() { ["outcome"] = "poll_error" };
            var fields = Parse(await res.Content.ReadAsByteArrayAsync(ct), requestId);
            fields["outcome"] = "observed";
            return fields;
        } catch (HttpRequestException ex) when (ex.HttpRequestError is HttpRequestError.ConnectionError or HttpRequestError.NameResolutionError) {
            return new() { ["outcome"] = "unreachable" };
        } catch (OperationCanceledException) when (!ct.IsCancellationRequested) {
            return new() { ["outcome"] = "unreachable" };
        } catch (Exception ex) when (ex is InvalidDataException or HttpRequestException) {
            return new() { ["outcome"] = "poll_error" };
        }
    }
}
