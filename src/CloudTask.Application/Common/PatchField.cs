using System.Text.Json;
using System.Text.Json.Serialization;

namespace CloudTask.Application.Common;

/// <summary>
/// A PATCH field that tells "not sent" apart from "sent as null".
/// <c>{ "dueDate": null }</c> clears the due date, while leaving <c>dueDate</c> out keeps it;
/// a plain nullable property cannot express that difference.
/// </summary>
[JsonConverter(typeof(PatchFieldJsonConverterFactory))]
public readonly record struct PatchField<T>
{
    public PatchField(T value)
    {
        Value = value;
        IsSet = true;
    }

    /// <summary>True when the field was present in the request body (even as <c>null</c>).</summary>
    public bool IsSet { get; }

    public T Value { get; }

    public T GetValueOr(T current) => IsSet ? Value : current;
}

/// <summary>
/// The serializer only calls a converter for properties that are present, so an absent property
/// keeps <c>default(PatchField&lt;T&gt;)</c>, whose <see cref="PatchField{T}.IsSet"/> is false.
/// </summary>
public sealed class PatchFieldJsonConverterFactory : JsonConverterFactory
{
    public override bool CanConvert(Type typeToConvert)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        return typeToConvert.IsGenericType && typeToConvert.GetGenericTypeDefinition() == typeof(PatchField<>);
    }

    public override JsonConverter CreateConverter(Type typeToConvert, JsonSerializerOptions options)
    {
        ArgumentNullException.ThrowIfNull(typeToConvert);
        var converterType = typeof(PatchFieldJsonConverter<>).MakeGenericType(typeToConvert.GetGenericArguments()[0]);
        return (JsonConverter)Activator.CreateInstance(converterType)!;
    }

    private sealed class PatchFieldJsonConverter<T> : JsonConverter<PatchField<T>>
    {
        public override bool HandleNull => true;

        public override PatchField<T> Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options) =>
            new(JsonSerializer.Deserialize<T>(ref reader, options)!);

        public override void Write(Utf8JsonWriter writer, PatchField<T> value, JsonSerializerOptions options) =>
            JsonSerializer.Serialize(writer, value.IsSet ? value.Value : default, options);
    }
}