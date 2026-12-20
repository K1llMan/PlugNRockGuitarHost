using System.Net.WebSockets;
using System.Text.Json;

using MessagePack;

using PlugNRockGuitarHost.Processor;
using PlugNRockGuitarHost.Processor.Effects;
using PlugNRockGuitarHost.Processor.Effects.NoteDetector;
using PlugNRockGuitarHost.Processor.Effects.Switcher;
using PlugNRockGuitarHost.Server.Commands;
using PlugNRockGuitarHost.Server.Models;

namespace PlugNRockGuitarHost.Server
{
    public class CommandServer
    {
        #region Поля

        private StaDispatcher staDispatcher;

        private WebApplication server;
        private List<IBasicCommand> commands;
        private List<WebSocket> connections = new();

        #endregion Поля

        #region Свойства

        public CommandServerOptions Options { get; }

        #endregion Свойства

        #region Вспомогательные функции

        #region Сервер

        #region Работа с сообщениями

        private async Task ExtractAndExecute(WebSocket webSocket, WebSocketReceiveResult receiveResult, byte[] message)
        {
            CommandData? response = null;

            try
            {
                CommandData commandData = MessagePackSerializer.Deserialize<CommandData>(message);
                IBasicCommand? command = commands.FirstOrDefault(c => c.Type.Equals(commandData.Type));
                if (command == null)
                    return;

                Type parametersType = command.GetType().BaseType.GenericTypeArguments.FirstOrDefault();

                object? parameters = parametersType != null && commandData.Parameters != null
                    ? JsonSerializer.Deserialize(commandData.Parameters, parametersType)
                    : null;

                object? data = command.Execute(parameters);
                if (data != null) 
                    response = new() {
                        Type = commandData.Type,
                        Parameters = JsonSerializer.Serialize(data)
                    };
            }
            catch (Exception ex)
            {
                response = CommandData.Error(ex);
            }

            if (response != null)
                await SendMessageAsync(webSocket, response);
        }

        private async Task SendMessageAsync(WebSocket webSocket, CommandData? message)
        {
            if (message != null)
                await webSocket.SendAsync(
                    new ArraySegment<byte>(MessagePackSerializer.Serialize(message)),
                    WebSocketMessageType.Binary,
                    true,
                    CancellationToken.None);
        }

        private async Task<WebSocketReceiveResult> ReadMessage(WebSocket socket, MemoryStream ms)
        {
            byte[] buffer = new byte[1024 * 4];
            WebSocketReceiveResult result;

            do
            {
                result = await socket.ReceiveAsync(buffer, CancellationToken.None);
                ms.Write(buffer, 0, result.Count);
            }
            while (!result.EndOfMessage);

            return result;
        }

        private async Task GetMessageAsync(WebSocket webSocket)
        {
            using MemoryStream ms = new();

            // Receive initial message
            WebSocketReceiveResult receiveResult = await ReadMessage(webSocket, ms);

            while (!receiveResult.CloseStatus.HasValue)
            {
                await staDispatcher.InvokeAsync(() => ExtractAndExecute(webSocket, receiveResult, ms.ToArray()));
                ms.Position = 0;

                try
                {
                    receiveResult = await ReadMessage(webSocket, ms);
                }
                catch (Exception ex)
                {
                    break;
                }
            }

            // Complete the close handshake
            await webSocket.CloseAsync(
                webSocket.CloseStatus ?? WebSocketCloseStatus.Empty,
                string.Empty,
                CancellationToken.None);
        }

        #endregion Работа с сообщениями

        private WebApplication InitServer()
        {
            #if DEBUG
            string webRoot = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, @"..\..\..\wwwroot"));
            #else
            string webRoot = Path.Combine(AppContext.BaseDirectory, "wwwroot");
            #endif


            WebApplicationBuilder builder = WebApplication.CreateBuilder(new WebApplicationOptions {
                WebRootPath = webRoot
            });
            WebApplication app = builder.Build();

            #if DEBUG
            app.UseDefaultFiles();
            app.UseStaticFiles();
            #endif

            app.UseWebSockets(new() {
                KeepAliveInterval = TimeSpan.FromMinutes(2)
            });

            app.Map("/ws", async context =>
            {
                if (!context.WebSockets.IsWebSocketRequest)
                {
                    context.Response.StatusCode = StatusCodes.Status400BadRequest;
                    return;
                }

                using WebSocket webSocket = await context.WebSockets.AcceptWebSocketAsync();
                
                connections.Add(webSocket);
                await GetMessageAsync(webSocket);
                connections.Remove(webSocket);
            });

            return app;
        }

        #endregion Сервер

        #region Процессор

        private IProcessorEffect InitTuner()
        {
            Tuner tuner = new();

            commands.Add(new EnableTunerCommand(enable => {
                if (enable != null)
                    tuner.SetEnabled((bool)enable);

                return null;
            }));

            tuner.TuneChanged += async (sender, e) => {
                foreach (WebSocket webSocket in connections)
                    await SendMessageAsync(webSocket, new CommandData {
                        Type = "tuner",
                        Parameters = JsonSerializer.Serialize(e.Frequency)
                    });
            };

            return tuner;
        }

        private IProcessorEffect InitNoteDetector()
        {
            NWavesNoteDetector detector = new();

            detector.NotesChanged += async (sender, e) => {
                foreach (WebSocket webSocket in connections)
                    await SendMessageAsync(webSocket, new CommandData {
                        Type = "notes",
                        Parameters = JsonSerializer.Serialize(e.MidiNotes)
                    });
            };

            return detector;
        }

        private IProcessorEffect InitPitchShifter(GuitarProcessorOptions options)
        {
            PitchShifter shifter = new();
            shifter.SetPitch(options.Pitch);

            commands.Add(new SetPitchCommand(pitch => {
                if (pitch != null)
                    shifter.SetPitch((int)pitch);

                return null;
            }));

            return shifter;
        }

        private IProcessorEffect InitToneSwitcher()
        {
            GuitarToneSwitcher toneSwitcher = new(Options.ModelsPath);

            // Передаём всем клиентам новое состояние VST3-плагина тона:
            // смена параметра в редакторе или закрытие редактора.
            // Состояние - байтовый массив: передаём его явно в base64,
            // чтобы формат был независим от поведения сериализатора
            toneSwitcher.VstStateChanged += async (sender, e) => {
                foreach (WebSocket webSocket in connections)
                    await SendMessageAsync(webSocket, new CommandData {
                        Type = "vstState",
                        Parameters = JsonSerializer.Serialize(new {
                            name = e.Name,
                            state = Convert.ToBase64String(e.State ?? Array.Empty<byte>())
                        })
                    });
            };

            commands.AddRange(
                new InitToneSwitcherCommand(tones => {
                    if (tones != null)
                        toneSwitcher.Init(tones);

                    toneSwitcher.SetEnabled(true);
                    return null;
                }),
                new SetToneSwitcherEffectCommand(effect => {
                    if (effect != null)
                        toneSwitcher.SetEffect(effect);
                    return null;
                }),
                new GetVSTPluginsCommand(_ => toneSwitcher.GetAvailableVSTPlugins()),
                new OpenVSTEditorCommand(parameters => {
                    toneSwitcher.OpenEditor(parameters!.Name, (IntPtr)parameters.Window);
                    return null;
                })
            );

            return toneSwitcher;
        }

        private IProcessorEffect InitVolumeControl(GuitarProcessorOptions options)
        {
            VolumeControl control = new() {
                Balance = options.Balance,
                Volume = options.Volume
            };

            commands.AddRange(
                new SetVolumeCommand(volume => {
                    if (volume != null)
                        control.Volume = (float)volume;
                    return null;
                }),
                new SetVolumeBalanceCommand(balance => {
                    if (balance != null)
                        control.Balance = (float)balance;
                    return null;
                })
            );

            return control;
        }

        private void InitProcessor()
        {
            GuitarProcessorOptions options = new();
            GuitarProcessor guitarProcessor = new();

            commands.AddRange(
                new GetDriversCommand(_ => guitarProcessor.GetDrivers()),
                new InitProcessorCommand(driver => {
                    if (driver != null)
                        guitarProcessor.Init(driver);
                    return null;
                }),
                new StartProcessorCommand(_ => {
                    guitarProcessor.Start();
                    return null;
                }),
                new StopProcessorCommand(_ => {
                    guitarProcessor.Stop();
                    return null;
                })
            );

            guitarProcessor.AddEffect(InitTuner());
            guitarProcessor.AddEffect(InitNoteDetector());
            guitarProcessor.AddEffect(InitPitchShifter(options));
            guitarProcessor.AddEffect(InitToneSwitcher());
            guitarProcessor.AddEffect(InitVolumeControl(options));
        }

        #endregion Процессор

        #endregion Вспомогательные функции

        #region Основные функции

        public CommandServer(CommandServerOptions options)
        {
            // Для запуска в основном потоке приложения
            staDispatcher = new StaDispatcher();

            Options = options;
            commands = new();

            InitProcessor();
            server = InitServer();
        }

        public void Run()
        {
            server.Run(Options.Host);
        }

        #endregion Основные функции
    }
}