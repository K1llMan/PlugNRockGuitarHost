using MessagePack;

namespace PlugNRockGuitarHost.Processor.Models
{
    public sealed partial class GuitarToneDescriptorMessagePackFormatter<TWriteBuffer, TReadBuffer>
        : IMessagePackFormatter<TWriteBuffer, TReadBuffer, GuitarToneDescriptor?>
    {
        private const string TypePropertyName = "Type";

        // Отдельные опции для подтипов (без кастомного форматера базового класса)
        private static readonly MessagePackSerializerOptions SubtypeOptions =
            new(MessagePackFormatterFactory.Default);

        private IMessagePackFormatter<TWriteBuffer, TReadBuffer, NAMDescriptor> namFormatter = null!;
        private IMessagePackFormatter<TWriteBuffer, TReadBuffer, VSTDescriptor> vstFormatter = null!;

        public void Initialize(MessagePackFormatterResolver resolver)
        {
            // Берём форматеры из чистого резолвера, чтобы избежать рекурсии через базовый класс
            MessagePackFormatterResolver subtypeResolver = SubtypeOptions.Resolver;
            namFormatter = subtypeResolver.GetFormatter<TWriteBuffer, TReadBuffer, NAMDescriptor>();
            vstFormatter = subtypeResolver.GetFormatter<TWriteBuffer, TReadBuffer, VSTDescriptor>();
        }

        public void Serialize(ref TWriteBuffer buffer, ref SerializeState state, GuitarToneDescriptor? value)
        {
            if (value is null)
            {
                buffer.WriteNil();
                return;
            }

            state.Enter();
            switch (value)
            {
                case NAMDescriptor nam:
                    namFormatter.Serialize(ref buffer, ref state, nam);
                    break;
                case VSTDescriptor vst:
                    vstFormatter.Serialize(ref buffer, ref state, vst);
                    break;
                default:
                    state.Exit();
                    throw new MessagePackSerializationException(
                        $"Неподдерживаемый тип для сериализации: {value.GetType().Name}");
            }
            state.Exit();
        }

        public void Deserialize(ref TReadBuffer buffer, ref DeserializeState state, ref GuitarToneDescriptor? value)
        {
            if (buffer.TryReadNil())
            {
                value = null;
                return;
            }

            // Вычитываем весь текущий объект (Map) как сырой байтовый срез,
            // чтобы проинспектировать поле Type без копирования ref-структуры TReadBuffer
            ReadOnlySpan<byte> rawObject = buffer.ReadRaw();

            MessagePackReader lookupReader = new MessagePackReader(rawObject);
            if (lookupReader.NextMessagePackType != MessagePackType.Map)
            {
                throw new MessagePackSerializationException(
                    $"Ожидался объект (Map), получен {lookupReader.NextMessagePackType}.");
            }

            int mapCount = lookupReader.ReadMapHeader();
            GuitarToneType? resolvedType = null;

            for (int i = 0; i < mapCount; i++)
            {
                string? key = lookupReader.ReadString();

                if (string.Equals(key, TypePropertyName, StringComparison.OrdinalIgnoreCase))
                {
                    resolvedType = ReadToneType(ref lookupReader);
                    break;
                }

                lookupReader.Skip();
            }

            if (resolvedType is null)
            {
                throw new MessagePackSerializationException(
                    $"В объекте отсутствует или некорректно задано поле \"{TypePropertyName}\".");
            }

            // Десериализуем из уже полученного rawObject с помощью чистых опций подтипа
            value = resolvedType.Value switch
            {
                GuitarToneType.NAM => MessagePackSerializer.Deserialize<NAMDescriptor>(rawObject, SubtypeOptions),
                GuitarToneType.VST3 => MessagePackSerializer.Deserialize<VSTDescriptor>(rawObject, SubtypeOptions),
                _ => throw new MessagePackSerializationException(
                    $"Неподдерживаемый тип эффекта: {resolvedType.Value}.")
            };
        }

        private static GuitarToneType ReadToneType(ref MessagePackReader reader)
        {
            switch (reader.NextMessagePackType)
            {
                case MessagePackType.String:
                    {
                        string? strVal = reader.ReadString();
                        if (Enum.TryParse(strVal, ignoreCase: true, out GuitarToneType parsedFromString) &&
                            Enum.IsDefined(typeof(GuitarToneType), parsedFromString))
                        {
                            return parsedFromString;
                        }
                        throw new MessagePackSerializationException($"Неизвестное строковое значение типа: \"{strVal}\".");
                    }
                case MessagePackType.Integer:
                    {
                        int intVal = reader.ReadInt32();
                        if (Enum.IsDefined(typeof(GuitarToneType), intVal))
                        {
                            return (GuitarToneType)intVal;
                        }
                        throw new MessagePackSerializationException($"Неизвестное числовое значение типа: {intVal}.");
                    }
                default:
                    throw new MessagePackSerializationException(
                        $"Некорректный формат поля \"{TypePropertyName}\": {reader.NextMessagePackType}.");
            }
        }
    }
}
