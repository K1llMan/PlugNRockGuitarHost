using System.Text.Json;
using System.Text.Json.Serialization;

namespace PlugNRockGuitarHost.Processor.Models
{
    /// <summary>
    /// Полиморфный конвертер для <see cref="GuitarToneDescriptor"/>.
    /// Конкретный тип выбирается по полю "Type" в JSON (входящие данные
    /// приходят в PascalCase), т.к. System.Text.Json не умеет определять
    /// подтип базового класса.
    /// </summary>
    public class GuitarToneDescriptorJsonConverter : JsonConverter<GuitarToneDescriptor>
    {
        private const string TypePropertyName = "Type";

        /// <summary>
        /// Опции для десериализации подтипов. Входные данные приходят в PascalCase,
        /// PropertyNameCaseInsensitive = true надёжно сопоставляет свойства
        /// независимо от регистра. JsonStringEnumConverter обязателен: при
        /// PropertyNameCaseInsensitive System.Text.Json не может разобрать
        /// enum-свойство "Type" из строки.
        /// </summary>
        private static readonly JsonSerializerOptions SubTypeOptions = new()
        {
            PropertyNameCaseInsensitive = true,
            Converters = { new JsonStringEnumConverter() }
        };

        /// <summary>
        /// Десериализует объект описания эффекта в конкретный подтип
        /// (<see cref="NAMDescriptor"/> или <see cref="VSTDescriptor"/>)
        /// по значению поля "Type".
        /// </summary>
        public static GuitarToneDescriptor? DeserializeDescriptor(JsonElement root)
        {
            // Имя поля ищем без учёта регистра: клиент присылает PascalCase ("Type").
            // У JsonElement.TryGetProperty нет перегрузки со StringComparison,
            // поэтому перебираем свойства объекта вручную.
            JsonElement typeElement = default;
            bool typeFound = false;
            foreach (JsonProperty property in root.EnumerateObject())
            {
                if (string.Equals(property.Name, TypePropertyName, StringComparison.OrdinalIgnoreCase))
                {
                    typeElement = property.Value;
                    typeFound = true;
                    break;
                }
            }

            if (!typeFound)
                throw new JsonException($"В описании эффекта отсутствует поле \"{TypePropertyName}\".");

            // Enum парсим вручную: JsonElement.Deserialize не работает
            // при PropertyNameCaseInsensitive = true
            string typeName = typeElement.ToString();
            if (!Enum.TryParse<GuitarToneType>(typeName, ignoreCase: true, out GuitarToneType toneType))
                throw new JsonException($"Неизвестный тип эффекта: \"{typeName}\".");

            return toneType switch
            {
                GuitarToneType.NAM => root.Deserialize<NAMDescriptor>(SubTypeOptions),
                GuitarToneType.VST3 => root.Deserialize<VSTDescriptor>(SubTypeOptions),
                _ => null
            };
        }

        public override GuitarToneDescriptor? Read(ref Utf8JsonReader reader, Type typeToConvert, JsonSerializerOptions options)
        {
            if (reader.TokenType != JsonTokenType.StartObject)
                throw new JsonException($"Ожидался JSON-объект, получен {reader.TokenType}.");

            // Читаем объект целиком, выбираем подтип по полю "Type"
            // и десериализуем его заново в конкретный класс
            using JsonDocument document = JsonDocument.ParseValue(ref reader);

            return DeserializeDescriptor(document.RootElement);
        }

        public override void Write(Utf8JsonWriter writer, GuitarToneDescriptor value, JsonSerializerOptions options)
        {
            JsonSerializer.Serialize(writer, value, value.GetType(), options);
        }
    }
}