using System.Buffers.Binary;
using System.Text;
using System.Text.Json.Nodes;

namespace LogDetective.Infrastructure.OpenTelemetry;

/// <summary>
/// Converts OTLP protobuf messages to the JSON form of OTLP, so there is only one reader for the content. Knows just the
/// messages of logs and traces; unknown fields are skipped, as the protocol demands.
/// </summary>
internal static class OtlpProtobuf
{
    private const int MaxDepth = 32;

    private enum Type
    {
        Text,
        Number,
        Fixed64,
        Double,
        Boolean,

        /// <summary>Bytes that JSON writes as hexadecimal (trace and span IDs).</summary>
        Hex,
        Base64,
        Message,
    }

    private sealed record Field(string Name, Type Type, Func<Dictionary<int, Field>>? Message = null, bool IsList = false);

    private static readonly Dictionary<int, Field> AnyValue = new()
    {
        [1] = new("stringValue", Type.Text), [2] = new("boolValue", Type.Boolean), [3] = new("intValue", Type.Number), [4] = new("doubleValue", Type.Double),
        [5] = new("arrayValue", Type.Message, () => ArrayValue!), [6] = new("kvlistValue", Type.Message, () => KeyValueList!), [7] = new("bytesValue", Type.Base64),
    };

    private static readonly Dictionary<int, Field> KeyValue = new() { [1] = new("key", Type.Text), [2] = new("value", Type.Message, () => AnyValue) };
    private static readonly Dictionary<int, Field> ArrayValue = new() { [1] = new("values", Type.Message, () => AnyValue, true) };
    private static readonly Dictionary<int, Field> KeyValueList = new() { [1] = new("values", Type.Message, () => KeyValue, true) };
    private static readonly Dictionary<int, Field> Resource = new() { [1] = Attributes() };
    private static readonly Dictionary<int, Field> Scope = new() { [1] = new("name", Type.Text), [2] = new("version", Type.Text), [3] = Attributes() };
    private static readonly Dictionary<int, Field> Status = new() { [2] = new("message", Type.Text), [3] = new("code", Type.Number) };
    private static readonly Dictionary<int, Field> Event = new() { [1] = new("timeUnixNano", Type.Fixed64), [2] = new("name", Type.Text), [3] = Attributes() };

    private static readonly Dictionary<int, Field> LogRecord = new()
    {
        [1] = new("timeUnixNano", Type.Fixed64), [2] = new("severityNumber", Type.Number), [3] = new("severityText", Type.Text), [5] = new("body", Type.Message, () => AnyValue), [6] = Attributes(),
        [9] = new("traceId", Type.Hex), [10] = new("spanId", Type.Hex), [11] = new("observedTimeUnixNano", Type.Fixed64), [12] = new("eventName", Type.Text),
    };

    private static readonly Dictionary<int, Field> Span = new()
    {
        [1] = new("traceId", Type.Hex), [2] = new("spanId", Type.Hex), [4] = new("parentSpanId", Type.Hex), [5] = new("name", Type.Text), [6] = new("kind", Type.Number),
        [7] = new("startTimeUnixNano", Type.Fixed64), [8] = new("endTimeUnixNano", Type.Fixed64), [9] = Attributes(), [11] = new("events", Type.Message, () => Event, true),
        [15] = new("status", Type.Message, () => Status),
    };

    private static readonly Dictionary<int, Field> ScopeLogs = new() { [1] = new("scope", Type.Message, () => Scope), [2] = new("logRecords", Type.Message, () => LogRecord, true) };
    private static readonly Dictionary<int, Field> ScopeSpans = new() { [1] = new("scope", Type.Message, () => Scope), [2] = new("spans", Type.Message, () => Span, true) };
    private static readonly Dictionary<int, Field> ResourceLogs = new() { [1] = new("resource", Type.Message, () => Resource), [2] = new("scopeLogs", Type.Message, () => ScopeLogs, true) };
    private static readonly Dictionary<int, Field> ResourceSpans = new() { [1] = new("resource", Type.Message, () => Resource), [2] = new("scopeSpans", Type.Message, () => ScopeSpans, true) };

    private static Field Attributes() => new("attributes", Type.Message, () => KeyValue, true);

    /// <exception cref="InvalidDataException">The data is not a valid message.</exception>
    public static JsonObject ReadLogs(ReadOnlySpan<byte> data) => Read(data, new() { [1] = new("resourceLogs", Type.Message, () => ResourceLogs, true) }, 0);

    /// <exception cref="InvalidDataException">The data is not a valid message.</exception>
    public static JsonObject ReadTraces(ReadOnlySpan<byte> data) => Read(data, new() { [1] = new("resourceSpans", Type.Message, () => ResourceSpans, true) }, 0);

    private static JsonObject Read(ReadOnlySpan<byte> data, Dictionary<int, Field> fields, int depth)
    {
        if (depth > MaxDepth)
        {
            throw new InvalidDataException("The message is nested too deeply.");
        }

        var result = new JsonObject();
        while (data.Length > 0)
        {
            var tag = Varint(ref data);
            fields.TryGetValue((int)(tag >> 3), out var field);
            JsonNode? value = null;
            switch (tag & 7)
            {
                case 0:
                    var number = Varint(ref data);
                    value = field?.Type switch { Type.Boolean => number != 0, Type.Number => (long)number, _ => null };
                    break;
                case 1:
                    var bits = BinaryPrimitives.ReadUInt64LittleEndian(Take(ref data, 8));
                    value = field?.Type switch
                    {
                        // JSON has no way to write NaN or infinity as a number.
                        Type.Double => BitConverter.UInt64BitsToDouble(bits) is var d && double.IsFinite(d) ? d : d.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        Type.Fixed64 => bits.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        _ => null,
                    };
                    break;
                case 2:
                    var content = Take(ref data, Varint(ref data));
                    value = field?.Type switch
                    {
                        Type.Text => Encoding.UTF8.GetString(content),
                        Type.Hex => Convert.ToHexStringLower(content),
                        Type.Base64 => Convert.ToBase64String(content),
                        Type.Message => Read(content, field.Message!(), depth + 1),
                        _ => null,
                    };
                    break;
                case 5:
                    Take(ref data, 4);
                    break;
                default:
                    throw new InvalidDataException("The message is not valid protobuf.");
            }

            if (field is null || value is null)
            {
                continue;
            }

            if (!field.IsList)
            {
                result[field.Name] = value;
            }
            else if (result[field.Name] is JsonArray list)
            {
                list.Add(value);
            }
            else
            {
                result[field.Name] = new JsonArray(value);
            }
        }

        return result;
    }

    private static ulong Varint(ref ReadOnlySpan<byte> data)
    {
        ulong result = 0;
        for (var i = 0; i < 10 && i < data.Length; i++)
        {
            result |= (ulong)(data[i] & 0x7F) << (7 * i);
            if (data[i] < 0x80)
            {
                data = data[(i + 1)..];
                return result;
            }
        }

        throw new InvalidDataException("The message ends in the middle of a number.");
    }

    private static ReadOnlySpan<byte> Take(ref ReadOnlySpan<byte> data, ulong length)
    {
        if (length > (ulong)data.Length)
        {
            throw new InvalidDataException("The message is shorter than it states.");
        }

        var part = data[..(int)length];
        data = data[(int)length..];
        return part;
    }
}
