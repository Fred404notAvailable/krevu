using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Krevu.Api.Logging;

/// <summary>
/// Takes keys, tokens and secrets out of anything that is logged. Three layers:
/// values of fields whose name sounds secret, text that looks like a key or a
/// bearer token, and every secret this process knows (the worker token, stored
/// model keys), wherever it appears.
/// </summary>
public static partial class Redactor
{
    public const string Mask = "[redacted]";
    private static readonly ConcurrentDictionary<string, byte> Known = new();

    [GeneratedRegex("key|token|secret|password|authorization|credential", RegexOptions.IgnoreCase)]
    private static partial Regex SensitiveName();

    [GeneratedRegex(@"\b(?:sk-|gsk_)[A-Za-z0-9_\-]{6,}|\bBearer\s+[A-Za-z0-9._~+/=\-]+|\b(?:nvapi|ghp|gho|xox[abp])-?[A-Za-z0-9_\-]{10,}", RegexOptions.IgnoreCase)]
    private static partial Regex SecretLooking();

    /// <summary>Remember a secret so it never appears in a log. Short values are ignored (they would mask ordinary words).</summary>
    public static void AddSecret(string? value)
    {
        if (value is { Length: >= 8 }) Known[value] = 0;
    }

    public static void ForgetSecret(string? value)
    {
        if (value is not null) Known.TryRemove(value, out _);
    }

    public static bool IsSensitiveName(string name) => SensitiveName().IsMatch(name);

    public static string Text(string? s)
    {
        if (string.IsNullOrEmpty(s)) return s ?? "";
        foreach (var secret in Known.Keys)
            if (s.Contains(secret, StringComparison.Ordinal)) s = s.Replace(secret, Mask, StringComparison.Ordinal);
        return Krevu.Api.Services.SecretMask.Text(SecretLooking().Replace(s, Mask));
    }

    public static object? Value(string name, object? value) =>
        IsSensitiveName(name) && value is not null and not bool ? Mask : value is string s ? Text(s) : value;

    /// <summary>A JSON text with every sensitive-named property masked and every string checked.</summary>
    public static string Json(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var sb = new StringBuilder();
            using (var w = new Utf8JsonWriter(new StringWriterStream(sb))) Copy(doc.RootElement, w, null);
            return sb.ToString();
        }
        catch (JsonException)
        {
            return Text(json);
        }
    }

    private static void Copy(JsonElement e, Utf8JsonWriter w, string? name)
    {
        if (name is not null && IsSensitiveName(name) && e.ValueKind is JsonValueKind.String or JsonValueKind.Number)
        {
            w.WriteStringValue(Mask);
            return;
        }
        switch (e.ValueKind)
        {
            case JsonValueKind.Object:
                w.WriteStartObject();
                foreach (var p in e.EnumerateObject())
                {
                    w.WritePropertyName(p.Name);
                    Copy(p.Value, w, p.Name);
                }
                w.WriteEndObject();
                break;
            case JsonValueKind.Array:
                w.WriteStartArray();
                foreach (var item in e.EnumerateArray()) Copy(item, w, name);
                w.WriteEndArray();
                break;
            case JsonValueKind.String:
                w.WriteStringValue(Text(e.GetString()));
                break;
            default:
                e.WriteTo(w);
                break;
        }
    }

    /// <summary>Utf8JsonWriter into a StringBuilder.</summary>
    private sealed class StringWriterStream(StringBuilder sb) : Stream
    {
        public override void Write(byte[] buffer, int offset, int count) => sb.Append(Encoding.UTF8.GetString(buffer, offset, count));
        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => sb.Length;
        public override long Position { get => sb.Length; set => throw new NotSupportedException(); }
        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}
