using PlugNRockGuitarHost.Server;
using System.Text.Json;

namespace PlugNRockGuitarHost
{
    internal class Program
    {
        [STAThread]
        static void Main(string[] args)
        {
            CommandServerOptions options = JsonSerializer.Deserialize<CommandServerOptions>(
                File.ReadAllText("./settings.json"), 
                new JsonSerializerOptions {
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                    // Опционально: игнорировать регистр при чтении JSON (удобно при десериализации)
                    PropertyNameCaseInsensitive = true
                }
            )!;

            CommandServer server = new(options);

            server.Run();
        }
    }
}
