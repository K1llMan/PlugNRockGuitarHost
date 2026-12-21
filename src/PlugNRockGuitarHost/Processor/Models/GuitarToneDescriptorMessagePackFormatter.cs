using MessagePack;
using MessagePack.Formatters;
using MessagePack.Resolvers;

namespace PlugNRockGuitarHost.Processor.Models
{
    public class GuitarToneDescriptorMessagePackFormatter : IMessagePackFormatter<GuitarToneDescriptor?>
    {
        private const string TypePropertyName = "Type";

        // Используем DynamicObjectResolver, чтобы обойти унаследованный атрибут [MessagePackFormatter]
        // с базового класса GuitarToneDescriptor и избежать InvalidCastException
        private static readonly IFormatterResolver SubtypeResolver = DynamicObjectResolver.Instance;

        public void Serialize(ref MessagePackWriter writer, GuitarToneDescriptor? value, MessagePackSerializerOptions options)
        {
            if (value == null)
            {
                writer.WriteNil();
                return;
            }

            switch (value)
            {
                case NAMDescriptor nam:
                    SubtypeResolver.GetFormatterWithVerify<NAMDescriptor>().Serialize(ref writer, nam, options);
                    break;
                case VSTDescriptor vst:
                    SubtypeResolver.GetFormatterWithVerify<VSTDescriptor>().Serialize(ref writer, vst, options);
                    break;
                default:
                    throw new MessagePackSerializationException($"Неподдерживаемый тип для сериализации: {value.GetType().Name}");
            }
        }

        public GuitarToneDescriptor? Deserialize(ref MessagePackReader reader, MessagePackSerializerOptions options)
        {
            if (reader.TryReadNil())
            {
                return null;
            }

            MessagePackReader lookupReader = reader;

            if (lookupReader.NextMessagePackType != MessagePackType.Map)
            {
                throw new MessagePackSerializationException($"Ожидался объект (Map), получен {lookupReader.NextMessagePackType}.");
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

            if (resolvedType == null)
            {
                throw new MessagePackSerializationException($"В объекте отсутствует или некорректно задано поле \"{TypePropertyName}\".");
            }

            return resolvedType.Value switch
            {
                GuitarToneType.NAM => SubtypeResolver.GetFormatterWithVerify<NAMDescriptor>().Deserialize(ref reader, options),
                GuitarToneType.VST3 => SubtypeResolver.GetFormatterWithVerify<VSTDescriptor>().Deserialize(ref reader, options),
                _ => throw new MessagePackSerializationException($"Неподдерживаемый тип эффекта: {resolvedType.Value}.")
            };
        }

        private static GuitarToneType ReadToneType(ref MessagePackReader reader)
        {
            switch (reader.NextMessagePackType)
            {
                case MessagePackType.String:
                    {
                        string? strVal = reader.ReadString();
                        if (Enum.TryParse<GuitarToneType>(strVal, ignoreCase: true, out var parsedFromString) &&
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
                    throw new MessagePackSerializationException($"Некорректный формат поля \"{TypePropertyName}\": {reader.NextMessagePackType}.");
            }
        }
    }
}
