using System.Text.Json;
using System.Text.Json.Serialization;

namespace PlugNRockGuitarHost.Processor.Models
{
    /// <summary>
    /// Конвертер для <see cref="byte[]"/> в JSON.
    /// Сериализует байты как base64-строку (формат по умолчанию
    /// System.Text.Json, используется клиентами). Десериализует из
    /// base64-строки ИЛИ из массива чисел 0-255: клиенты могут передавать
    /// состояние плагина в любом из этих форматов (например, serde_json
    /// сериализует Vec&lt;u8&gt; как массив чисел).
    /// </summary>
    public class ByteArrayJsonConverter : JsonConverter<byte[]>
    {
        public override byte[] Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            switch (reader.TokenType)
            {
                case JsonTokenType.Null:
                    return Array.Empty<byte>();

                case JsonTokenType.String:
                    string? base64 = reader.GetString();
                    return string.IsNullOrEmpty(base64)
                        ? Array.Empty<byte>()
                        : Convert.FromBase64String(base64);

                case JsonTokenType.StartArray:
                {
                    // Читаем массив чисел целиком: JsonElement не даёт
                    // последовательно прочитать значения без буферизации
                    using JsonDocument document = JsonDocument.ParseValue(ref reader);
                    List<byte> bytes = new();
                    foreach (JsonElement element in document.RootElement.EnumerateArray())
                    {
                        if (element.ValueKind != JsonValueKind.Number
                            || !element.TryGetByte(out byte value))
                            throw new JsonException(
                                "Массив байтов должен содержать числа в диапазоне 0-255.");
                        bytes.Add(value);
                    }
                    return bytes.ToArray();
                }

                default:
                    throw new JsonException(
                        $"Ожидалась base64-строка или массив чисел, получен {reader.TokenType}.");
            }
        }

        public override void Write(Utf8JsonWriter writer, byte[] value, JsonSerializerOptions options)
        {
            if (value == null)
                writer.WriteNullValue();
            else
                writer.WriteBase64StringValue(value);
        }
    }
}