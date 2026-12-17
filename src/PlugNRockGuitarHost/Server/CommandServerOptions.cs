namespace PlugNRockGuitarHost.Server
{
    public class CommandServerOptions
    {
        public string Host { get; set; }
        public string ModelsPath { get; set; }

        // Дополнительная папка для поиска VST3-плагинов (опционально).
        // Стандартные пути (%CommonProgramFiles%\VST3 и %LOCALAPPDATA%\Programs\Common\VST3)
        // сканируются всегда.
        public string? VstPluginsPath { get; set; }
    }
}