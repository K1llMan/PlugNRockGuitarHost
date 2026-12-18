using NAudio.Vst3;

using PlugNRockGuitarHost.Processor.Models;

namespace PlugNRockGuitarHost.Processor.Effects.Switcher
{
    /// <summary>
    /// Данные события изменения состояния VST3-плагина.
    /// </summary>
    public class VSTStateChangedEventArgs : EventArgs
    {
        /// <summary>Новое состояние плагина в формате <see cref="Vst3Plugin.SaveState"/>.</summary>
        public byte[] State { get; }

        public VSTStateChangedEventArgs(byte[] state)
        {
            State = state;
        }
    }

    /// <summary>
    /// Гитарный тон на основе VST3-плагина (stereo-in / stereo-out).
    /// </summary>
    /// <remarks>
    /// Плагин загружается синхронно при создании тона, в выделенном потоке VST
    /// (<see cref="VSTHostThread"/>): некоторые плагины (например, с проверкой
    /// лицензии) требуют оконный контекст и цикл сообщений на потоке
    /// инициализации. Обработка звука идёт в реальном времени в ASIO-колбэке:
    /// монофонический вход дублируется в стерео, буферы чередуются/расчередуются
    /// через заранее выделенные scratch-буферы (без аллокаций в аудиопотоке),
    /// а при необходимости режутся на чанки по <see cref="Vst3Plugin.MaxBlockSize"/>.
    /// </remarks>
    public class VSTGuitarTone : GuitarTone
    {
        #region Поля

        // Максимальный размер блока, запрашиваемый у плагина при CreatePlugin.
        // Если буфер ASIO больше - звук обрабатывается чанками этого размера.
        private const int RequestedBlockSize = 1024;

        // Пауза (мс) перед уничтожением плагина, чтобы дать завершиться
        // уже идущим аудиоподпискам.
        private const int SwapGraceMs = 100;

        private readonly VSTHostThread vstHost = new();

        private Vst3Module? module;

        // Доступ к плагину из аудиопотока выполняется только через Volatile.Read/Write
        private Vst3Plugin? plugin;
        private Vst3PluginView? view;

        // Заранее выделенные scratch-буферы для чередования (без аллокаций в аудиопотоке)
        private float[]? inBuffer;
        private float[]? outBuffer;
        private int inChannels;
        private int outChannels;
        private int maxBlockSize;

        // Интервал (мс) опроса значений параметров, пока открыт редактор.
        // В NAudio.Vst3 нет события об изменении параметров из редактора плагина
        // (Vst3ComponentHandler - internal), поэтому значения опрашиваются периодически.
        private const int StatePollIntervalMs = 250;

        // Таймер опроса и снимок значений параметров.
        // Создаются и останавливаются только в потоке VST.
        private System.Windows.Forms.Timer? statePollTimer;
        private double[]? paramSnapshot;

        #endregion Поля

        #region События

        /// <summary>
        /// Возникает при изменении состояния плагина: смена параметра в редакторе
        /// или закрытие редактора. Вызывается в потоке VST.
        /// </summary>
        public event EventHandler<VSTStateChangedEventArgs>? StateChanged;

        #endregion События

        #region Основные функции

        /// <summary>
        /// Ищет путь установленного VST3-плагина по имени.
        /// Поиск идёт по стандартным папкам установки (Vst3PluginScanner.DefaultSearchPaths);
        /// результаты EnumerateInstalled дедуплицируются по имени.
        /// </summary>
        public static string? FindPluginPath(string name)
        {
            return Vst3PluginScanner.EnumerateInstalled()
                .FirstOrDefault(m => string.Equals(m.Name, name, StringComparison.OrdinalIgnoreCase))
                ?.Path;
        }

        public VSTGuitarTone(VSTDescriptor desc) : base(desc)
        {
            // Ищем путь плагина по имени среди установленных
            string pluginPath = FindPluginPath(desc.Name)
                ?? throw new FileNotFoundException(
                    $"VST3-плагин '{desc.Name}' не найден среди установленных.", desc.Name);

            vstHost.Start();

            Exception? loadError = null;

            // Загрузка выполняется в потоке VST (оконный контекст и цикл сообщений)
            vstHost.Invoke(() =>
            {
                try
                {
                    DoLoad(pluginPath, desc.State);
                }
                catch (Exception ex)
                {
                    loadError = ex;
                }
            });

            if (loadError != null || Volatile.Read(ref plugin) == null)
            {
                vstHost.Dispose();
                throw new InvalidOperationException(
                    $"Не удалось загрузить VST3-плагин '{desc.Name}'.", loadError);
            }
        }

        // Выполняется в потоке VST
        private void DoLoad(string path, byte[] state)
        {
            try
            {
                module = Vst3Module.Load(path);

                IReadOnlyList<Vst3ClassInfo> classes = module.GetClasses();

                // Предпочитаем классы эффектов; при отсутствии - любой аудио-модуль
                Vst3ClassInfo? classInfo =
                    classes.FirstOrDefault(c => c.IsAudioModule && c.IsEffect)
                    ?? classes.FirstOrDefault(c => c.IsAudioModule);

                if (classInfo == null)
                    throw new InvalidOperationException("В плагине нет класса аудио-модуля.");

                Vst3Plugin activePlugin = module.CreatePlugin(classInfo, Consts.SampleRate, RequestedBlockSize);

                // Восстанавливаем состояние плагина из описания, если оно передано.
                // Повреждённое состояние не должно мешать загрузке плагина:
                // в этом случае продолжаем с настройками по умолчанию.
                if (state is { Length: > 0 })
                {
                    try
                    {
                        activePlugin.LoadState(state);
                    }
                    catch (Exception ex)
                    {
                        System.Diagnostics.Debug.WriteLine(
                            $"[VSTGuitarTone] Не удалось загрузить состояние плагина '{Path.GetFileName(path)}': {ex.Message}");
                    }
                }

                inChannels = activePlugin.InputChannelCount;
                outChannels = activePlugin.OutputChannelCount;
                maxBlockSize = activePlugin.MaxBlockSize;
                inBuffer = new float[maxBlockSize * inChannels];
                outBuffer = new float[maxBlockSize * outChannels];

                // Публикация: сначала буферы и параметры, затем сам плагин для аудиопотока
                Volatile.Write(ref plugin, activePlugin);
            }
            catch
            {
                // Не оставляем загруженный модуль без плагина
                try { module?.Dispose(); } catch { /* игнорируем */ }
                module = null;
                throw;
            }
        }

        public override void Process(ReadOnlySpan<float> input, in Span<float> left, in Span<float> right)
        {
            Vst3Plugin? activePlugin = Volatile.Read(ref plugin);
            if (activePlugin == null)
                return; // passthrough: left/right уже содержат вход

            int frames = left.Length;
            int currentInChannels = inChannels;
            int currentOutChannels = outChannels;
            int currentMaxBlockSize = maxBlockSize;
            float[] currentInBuffer = inBuffer!;
            float[] currentOutBuffer = outBuffer!;

            try
            {
                int offset = 0;
                while (offset < frames)
                {
                    int blockFrames = Math.Min(frames - offset, currentMaxBlockSize);

                    // Монофонический вход -> чередующийся вход плагина
                    Span<float> inSlice = currentInBuffer.AsSpan(0, blockFrames * currentInChannels);
                    if (currentInChannels == 1)
                    {
                        left.Slice(offset, blockFrames).CopyTo(inSlice);
                    }
                    else
                    {
                        for (int i = 0; i < blockFrames; i++)
                        {
                            inSlice[i * 2] = left[offset + i];
                            inSlice[i * 2 + 1] = right[offset + i];
                        }
                    }

                    // Обработка блока
                    activePlugin.Process(inSlice, currentOutBuffer.AsSpan(0, blockFrames * currentOutChannels), blockFrames);

                    // Чередующийся выход плагина -> left/right
                    Span<float> outSlice = currentOutBuffer.AsSpan(0, blockFrames * currentOutChannels);
                    if (outChannels == 1)
                    {
                        outSlice.CopyTo(left.Slice(offset, blockFrames));
                        outSlice.CopyTo(right.Slice(offset, blockFrames));
                    }
                    else
                    {
                        for (int i = 0; i < blockFrames; i++)
                        {
                            left[offset + i] = outSlice[i * 2];
                            right[offset + i] = outSlice[i * 2 + 1];
                        }
                    }

                    offset += blockFrames;
                }
            }
            catch (Exception)
            {
                // Ошибка плагина не должна рвать аудиопоток - откатываемся к passthrough
                input.CopyTo(left);
                input.CopyTo(right);
            }
        }

        #region Редактор

        /// <summary>
        /// Открывает окно редактора плагина в потоке VST.
        /// Используется для первичной активации (например, проверка лицензии Neural DSP).
        /// </summary>
        public void OpenEditor()
        {
            vstHost.Post(() =>
            {
                Vst3Plugin? activePlugin = Volatile.Read(ref plugin);
                if (activePlugin == null)
                    return;

                try
                {
                    // Если редактор уже открыт - закрываем его
                    if (view != null)
                    {
                        try { view.Detach(); } catch (Exception ex) { LogEditorError("Detach(old)", ex); }
                        try { view.Dispose(); } catch (Exception ex) { LogEditorError("Dispose(old)", ex); }
                        view = null;
                    }

                    Vst3PluginView? editorView = activePlugin.CreateView();
                    if (editorView == null)
                        return;

                    Form? form = vstHost.HostForm;
                    if (form == null || form.IsDisposed)
                    {
                        editorView.Dispose();
                        return;
                    }

                    // Встраиваем редактор в сервисное окно с учётом DPI
                    float scale = form.DeviceDpi / 96f;
                    editorView.AttachTo(vstHost.HostHandle, scale);

                    Vst3ViewSize size = editorView.GetSize();
                    form.ClientSize = new Size(size.Width, size.Height);

                    // Показываем окно на экране (по центру)
                    Rectangle bounds = Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
                    int x = Math.Max(0, bounds.X + (bounds.Width - form.Width) / 2);
                    int y = Math.Max(0, bounds.Y + (bounds.Height - form.Height) / 2);
                    form.Location = new Point(x, y);
                    form.Show();
                    form.BringToFront();
                    form.Activate();

                    // Плагин может сам запросить изменение размера окна
                    editorView.Resized += (sender, newSize) =>
                    {
                        form.ClientSize = new Size(newSize.Width, newSize.Height);
                    };

                    view = editorView;

                    // Пока редактор открыт, отслеживаем изменение параметров плагина
                    StartStatePolling();
                }
                catch (Exception ex)
                {
                    LogEditorError("OpenEditor", ex);
                }
            });
        }

        /// <summary>Закрывает окно редактора плагина.</summary>
        public void CloseEditor()
        {
            vstHost.Post(CloseEditorCore);
        }

        // Выполняется в потоке VST
        private void CloseEditorCore()
        {
            // Прерываем отслеживание изменений параметров
            StopStatePolling();

            if (view == null)
                return;

            try { view.Detach(); } catch (Exception ex) { LogEditorError("Detach", ex); }
            try { view.Dispose(); } catch (Exception ex) { LogEditorError("Dispose", ex); }
            view = null;

            // Скрываем сервисное окно (а не уводим за экран): тогда
            // следующий OpenEditor корректно покажет его через form.Show().
            Form? form = vstHost.HostForm;
            if (form != null && !form.IsDisposed)
                form.Hide();

            // Передаём актуальное состояние плагина после закрытия редактора
            PublishStateChanged();
        }

        private static void LogEditorError(string stage, Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VSTGuitarTone] Ошибка редактора на этапе '{stage}': {ex}");
        }

        #endregion Редактор

        #region Состояние плагина

        /// <summary>
        /// Запускает опрос значений параметров плагина, пока открыт редактор.
        /// Выполняется в потоке VST.
        /// </summary>
        private void StartStatePolling()
        {
            StopStatePolling();

            // Начальный снимок: само открытие редактора не считается изменением состояния
            paramSnapshot = ReadParameterValues();

            statePollTimer = new System.Windows.Forms.Timer { Interval = StatePollIntervalMs };
            statePollTimer.Tick += OnStatePollTick;
            statePollTimer.Start();
        }

        /// <summary>
        /// Останавливает опрос значений параметров. Выполняется в потоке VST.
        /// </summary>
        private void StopStatePolling()
        {
            if (statePollTimer != null)
            {
                statePollTimer.Stop();
                statePollTimer.Tick -= OnStatePollTick;
                statePollTimer.Dispose();
                statePollTimer = null;
            }

            paramSnapshot = null;
        }

        // Выполняется в потоке VST
        private void OnStatePollTick(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref plugin) == null)
            {
                // Плагин уже освобождён - прекращаем опрос
                StopStatePolling();
                return;
            }

            double[] values = ReadParameterValues();

            if (paramSnapshot != null
                && paramSnapshot.Length == values.Length
                && paramSnapshot.SequenceEqual(values))
                return; // Параметры не изменились

            paramSnapshot = values;
            PublishStateChanged();
        }

        // Выполняется в потоке VST
        private double[] ReadParameterValues()
        {
            Vst3Plugin? activePlugin = Volatile.Read(ref plugin);
            if (activePlugin == null)
                return Array.Empty<double>();

            Vst3ParameterCollection parameters = activePlugin.Parameters;
            double[] values = new double[parameters.Count];
            for (int i = 0; i < parameters.Count; i++)
                values[i] = parameters[i].NormalizedValue;

            return values;
        }

        /// <summary>
        /// Сохраняет состояние плагина (Vst3Plugin.SaveState) и вызывает событие
        /// <see cref="StateChanged"/>. Выполняется в потоке VST.
        /// </summary>
        private void PublishStateChanged()
        {
            Vst3Plugin? activePlugin = Volatile.Read(ref plugin);
            if (activePlugin == null)
                return;

            try
            {
                byte[] state = activePlugin.SaveState();
                StateChanged?.Invoke(this, new VSTStateChangedEventArgs(state));
            }
            catch (Exception ex)
            {
                LogEditorError("PublishStateChanged", ex);
            }
        }

        #endregion Состояние плагина

        #endregion Основные функции

        #region IDisposable

        // Выполняется в потоке VST
        private void DisposeCurrent()
        {
            // Прерываем опрос параметров до освобождения плагина
            StopStatePolling();

            bool hadPlugin = Volatile.Read(ref plugin) != null;

            // Редактор должен быть закрыт до плагина: нативный view принадлежит
            // контроллеру, и его освобождение после terminate плагина не определено.
            if (view != null)
            {
                try { view.Detach(); } catch (Exception ex) { LogEditorError("DisposeCurrent.Detach", ex); }
                try { view.Dispose(); } catch (Exception ex) { LogEditorError("DisposeCurrent.Dispose", ex); }
                view = null;
            }

            if (hadPlugin)
            {
                // Убираем плагин из аудиопотока и ждём завершения идущих колбэков
                Volatile.Write(ref plugin, null);
                Thread.Sleep(SwapGraceMs);
            }

            try { plugin?.Dispose(); } catch { /* игнорируем */ }
            plugin = null;

            try { module?.Dispose(); } catch { /* игнорируем */ }
            module = null;

            inBuffer = null;
            outBuffer = null;
        }

        public override void Dispose()
        {
            // На этом моменте звук уже остановлен
            // (GuitarProcessor.Dispose: Stop -> Device.Dispose -> Clear)
            vstHost.Invoke(() => DisposeCurrent());

            vstHost.Dispose();

            base.Dispose();
        }

        #endregion IDisposable
    }
}