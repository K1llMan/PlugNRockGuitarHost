namespace PlugNRockGuitarHost.Processor.Models
{
    public class OpenVSTEditorParams
    {
        /// <summary>Имя плагина (например, из результата команды getVstPlugins). Путь ищется через Vst3PluginScanner.</summary>
        public string Name { get; set; } = "";

        /// <summary>
        /// Дескриптор родительского окна (HWND), передаваемый числом. Тип - long, а не
        /// nint/IntPtr, потому что System.Text.Json не поддерживает десериализацию
        /// IntPtr (бросает NotSupportedException), из-за чего команда не выполнялась.
        /// </summary>
        public long Window { get; set; }
    }
}