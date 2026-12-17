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
    }
}