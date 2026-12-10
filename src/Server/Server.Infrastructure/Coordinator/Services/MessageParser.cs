using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using Microsoft.Extensions.Logging;
using Shared.Enums;
using Shared.Models;
using Shared.Models.Responses;
using Server.Application.Abstractions.Gateway;

namespace Server.Infrastructure.Coordinator.Services;

public class MessageParser : IMessageParser
{
    private const int MaxDetailsLength = 200;

    private readonly JsonSerializerOptions _jsonOptions;
    private readonly ILogger _logger;
    private readonly HashSet<string> _knownTypes;
    private readonly HashSet<string> _knownNestedTypes;

    public MessageParser(ILogger logger, JsonSerializerOptions jsonOptions)
    {
        _jsonOptions = jsonOptions;
        _logger = logger;
        _knownTypes = (jsonOptions.GetTypeInfo(typeof(BaseMessage)).PolymorphismOptions?.DerivedTypes ?? [])
            .Select(derived => derived.TypeDiscriminator?.ToString())
            .OfType<string>()
            .ToHashSet(StringComparer.Ordinal);
        _knownNestedTypes = NestedDiscriminators(jsonOptions);
    }

    public BaseMessage? ParseBaseMessage(ReadOnlySpan<byte> utf8Json, out ErrorResponse? rejection)
    {
        rejection = null;
        try
        {
            return JsonSerializer.Deserialize<BaseMessage>(utf8Json, _jsonOptions);
        }
        catch (Exception ex)
        {
            // Anyone can send garbage, so it is not worth an error with a stack trace
            _logger.LogDebug("Failed to parse a message: {Error}", ex.Message);
            rejection = DescribeRejection(utf8Json, ex.Message);
            return null;
        }
    }

    /// <summary>
    /// Finds the <c>$type</c> and <c>RequestId</c> of a message that did not deserialize, so that a client
    /// newer than the server learns at once that its request is not known, instead of waiting for an answer.
    /// </summary>
    private ErrorResponse? DescribeRejection(ReadOnlySpan<byte> utf8Json, string error)
    {
        string? type = null;
        string? unknownNestedType = null;
        Guid? requestId = null;
        try
        {
            var reader = new Utf8JsonReader(utf8Json, new JsonReaderOptions { MaxDepth = _jsonOptions.MaxDepth });
            if (!reader.Read() || reader.TokenType != JsonTokenType.StartObject)
                return null;

            while (reader.Read() && reader.TokenType == JsonTokenType.PropertyName)
            {
                var isType = reader.ValueTextEquals("$type");
                var isRequestId = !isType && string.Equals(reader.GetString(), "RequestId", StringComparison.OrdinalIgnoreCase);
                reader.Read();

                if (isType && reader.TokenType == JsonTokenType.String)
                    type = reader.GetString();
                else if (isRequestId && reader.TokenType == JsonTokenType.String && reader.TryGetGuid(out var id))
                    requestId = id;
                else if (reader.TokenType is JsonTokenType.StartObject or JsonTokenType.StartArray)
                    unknownNestedType ??= FindUnknownNestedType(ref reader);
                else
                    reader.Skip();
            }
        }
        catch (JsonException)
        {
            // Whatever was found before the text broke off still names the request
        }

        if (requestId is not { } knownId || knownId == Guid.Empty || type == null)
            return null;

        if (!_knownTypes.Contains(type))
            return new ErrorResponse(knownId, ErrorCode.UnsupportedRequest, Truncate($"Unknown message type {type}."));

        // A known request with a part the server does not know, like a newer way of logging in, is not malformed:
        // the server lacks what it asks for
        return unknownNestedType != null
            ? new ErrorResponse(knownId, ErrorCode.UnsupportedRequest, Truncate($"Unknown type {unknownNestedType}."))
            : new ErrorResponse(knownId, ErrorCode.InvalidRequest, Truncate(error));
    }

    /// <summary>
    /// Reads the object or array the reader is at to its end and returns the first <c>$type</c> in it the
    /// protocol does not know, or null.
    /// </summary>
    private string? FindUnknownNestedType(ref Utf8JsonReader reader)
    {
        string? unknown = null;
        var depth = reader.CurrentDepth;
        while (reader.Read() && reader.CurrentDepth > depth)
        {
            if (reader.TokenType != JsonTokenType.PropertyName || !reader.ValueTextEquals("$type"))
                continue;
            reader.Read();
            if (unknown == null && reader.TokenType == JsonTokenType.String && reader.GetString() is { } value
                && !_knownNestedTypes.Contains(value))
                unknown = value;
        }
        return unknown;
    }

    /// <summary>The discriminators of every polymorphic type reachable from the messages, but the messages.</summary>
    private static HashSet<string> NestedDiscriminators(JsonSerializerOptions options)
    {
        var known = new HashSet<string>(StringComparer.Ordinal);
        var seen = new HashSet<Type>();
        var pending = new Queue<Type>();
        foreach (var derived in options.GetTypeInfo(typeof(BaseMessage)).PolymorphismOptions?.DerivedTypes ?? [])
            pending.Enqueue(derived.DerivedType);

        while (pending.TryDequeue(out var type))
        {
            type = Nullable.GetUnderlyingType(type) ?? type;
            if (type.IsEnum || type.IsPrimitive || !seen.Add(type) || !options.TryGetTypeInfo(type, out var info))
                continue;

            if (type != typeof(BaseMessage) && info.PolymorphismOptions is { } polymorphism)
                foreach (var derived in polymorphism.DerivedTypes)
                {
                    if (derived.TypeDiscriminator?.ToString() is { } name)
                        known.Add(name);
                    pending.Enqueue(derived.DerivedType);
                }

            switch (info.Kind)
            {
                case JsonTypeInfoKind.Object:
                    foreach (var property in info.Properties)
                        pending.Enqueue(property.PropertyType);
                    break;
                case JsonTypeInfoKind.Enumerable:
                    pending.Enqueue(info.ElementType!);
                    break;
                case JsonTypeInfoKind.Dictionary:
                    pending.Enqueue(info.KeyType!);
                    pending.Enqueue(info.ElementType!);
                    break;
            }
        }
        return known;
    }

    private static string Truncate(string text) => text.Length <= MaxDetailsLength ? text : text[..MaxDetailsLength];
}
