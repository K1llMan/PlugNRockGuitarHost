using System.Text.Json.Serialization;

namespace PlugNRockGuitarHost.Processor.Models
{
    /// <summary>
    /// Описание гитарного тона на основе VST3-плагина.
    /// </summary>
    public class VSTDescriptor : GuitarToneDescriptor
    {
        public VSTDescriptor()
        {
            Type = GuitarToneType.VST3;
        }

        /// <summary>Имя плагина (например, из результата команды getVstPlugins). Путь ищется через Vst3PluginScanner.</summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Состояние плагина (байтовый массив формата Vst3Plugin.SaveState).
        /// Передаётся по JSON в кодировке base64 (также принимается массив
        /// чисел 0-255 - см. <see cref="ByteArrayJsonConverter"/>). Если пусто -
        /// плагин загружается с настройками по умолчанию.
        /// </summary>
        [JsonConverter(typeof(ByteArrayJsonConverter))]
        public byte[] State { get; set; } = Array.Empty<byte>();
    }
}