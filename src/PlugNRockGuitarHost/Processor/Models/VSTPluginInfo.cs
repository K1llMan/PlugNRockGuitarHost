namespace PlugNRockGuitarHost.Processor.Models
{
    /// <summary>
    /// Краткие сведения об обнаруженном VST3-плагине (без загрузки модуля).
    /// </summary>
    public class VSTPluginInfo
    {
        public string Name { get; set; } = "";
        public string Path { get; set; } = "";
    }
}