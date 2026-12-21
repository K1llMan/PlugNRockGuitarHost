using MessagePack;
using MessagePack.Formatters;
using MessagePack.Resolvers;

using Microsoft.AspNetCore.SignalR;

using PlugNRockGuitarHost.Processor;
using PlugNRockGuitarHost.Processor.Effects;
using PlugNRockGuitarHost.Processor.Effects.NoteDetector;
using PlugNRockGuitarHost.Processor.Effects.Switcher;
using PlugNRockGuitarHost.Processor.Models;

namespace PlugNRockGuitarHost.Server
{
    public class CommandServer
    {
        #region Поля

        private WebApplication server;

        #endregion Поля

        #region Свойства

        public CommandServerOptions Options { get; }

        #endregion Свойства

        #region Вспомогательные функции

        #region Сервер

        private void CreateProcessor(WebApplicationBuilder builder)
        {
            builder.Services.AddSingleton<GuitarProcessor>(sp =>
            {
                IHubContext<GuitarHostHub> hubContext = sp.GetRequiredService<IHubContext<GuitarHostHub>>();
                GuitarProcessor processor = new(hubContext);
                GuitarProcessorOptions options = new();

                Tuner tuner = new();
                tuner.TuneChanged += async (sender, e) => {
                    await hubContext.Clients.All.SendAsync("tuner", e.Frequency);
                };

                NWavesNoteDetector detector = new();

                detector.NotesChanged += async (sender, e) => {
                    await hubContext.Clients.All.SendAsync("notes", e.MidiNotes);
                };

                PitchShifter shifter = new();
                shifter.SetPitch(options.Pitch);

                GuitarToneSwitcher toneSwitcher = new(Options.ModelsPath);

                // Передаём всем клиентам новое состояние VST3-плагина тона:
                // смена параметра в редакторе или закрытие редактора.
                // Состояние - байтовый массив: передаём его явно в base64,
                // чтобы формат был независим от поведения сериализатора
                toneSwitcher.VstStateChanged += async (sender, e) => {
                    await hubContext.Clients.All.SendAsync("vstState", new {
                        name = e.Name,
                        state = Convert.ToBase64String(e.State)
                    });
                };

                VolumeControl control = new() {
                    Balance = options.Balance,
                    Volume = options.Volume
                };

                processor.AddEffects([
                    tuner,
                    detector,
                    shifter,
                    toneSwitcher,
                    control
                ]);

                return processor;
            });
        }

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

            builder.Services.AddSignalR(options => {
                    // Фильтр с потоком STA
                    options.AddFilter<StaThreadHubFilter>();
                })
                .AddMessagePackProtocol(options =>
                {
                    IFormatterResolver resolver = CompositeResolver.Create(
                        new IMessagePackFormatter[]
                        {
                            new EnumAsStringFormatter<GuitarToneType>(), // Добавьте сюда ваши enum
                            new GuitarToneDescriptorMessagePackFormatter()
                        },
                        new IFormatterResolver[]
                        {
                            StandardResolver.Instance,
                            ContractlessStandardResolver.Instance
                        }
                    );

                    options.SerializerOptions = MessagePackSerializerOptions.Standard
                        .WithResolver(resolver);
                });

            builder.Services.AddCors(options => {
                options.AddPolicy("AllowAll", policy => {
                    policy.AllowAnyHeader()
                        .AllowAnyMethod()
                        .SetIsOriginAllowed(origin => true) // Разрешает любой Origin (включая localhost, tauri://, app:// и любые домены)
                        .AllowCredentials(); // Обязательно для SignalR
                });
            });

            CreateProcessor(builder);
            builder.Services.AddSingleton(new StaDispatcher());

            WebApplication app = builder.Build();
            app.UseCors("AllowAll");
            app.MapHub<GuitarHostHub>("/ws");

            #if DEBUG
            app.UseDefaultFiles();
            app.UseStaticFiles();
            #endif

            app.UseWebSockets(new() {
                KeepAliveInterval = TimeSpan.FromMinutes(2)
            });

            return app;
        }

        #endregion Сервер

        #endregion Вспомогательные функции

        #region Основные функции

        public CommandServer(CommandServerOptions options)
        {
            Options = options;

            server = InitServer();
        }

        public void Run()
        {
            server.Run(Options.Host);
        }

        #endregion Основные функции
    }
}