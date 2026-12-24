using System.Collections.Concurrent;
using System.Runtime.InteropServices;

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
    /// Использует кэш путей установленных VST3-модулей и пул загруженных нативных
    /// библиотек (<see cref="Vst3Module"/>): один модуль в памяти порождает независимые
    /// экземпляры <see cref="Vst3Plugin"/> с собственным состоянием и параметрами,
    /// исключая повторную загрузку DLL и проверку лицензии при создании до 25 плагинов.
    /// </remarks>
    public class VSTGuitarTone : GuitarTone
    {
        #region Кэш путей и пул модулей

        private sealed class CachedModuleEntry
        {
            public required Vst3Module Module { get; init; }
            public required Vst3ClassInfo AudioClass { get; init; }
        }

        // Однократное сканирование установленных плагинов на диске (потокобезопасно, лениво)
        private static readonly Lazy<ConcurrentDictionary<string, string>> CachedPluginPaths = new(() =>
        {
            ConcurrentDictionary<string, string> dict = new(StringComparer.OrdinalIgnoreCase);
            foreach (Vst3ModuleInfo info in Vst3PluginScanner.EnumerateInstalled())
            {
                dict.TryAdd(info.Name, info.Path);
            }
            return dict;
        }, LazyThreadSafetyMode.ExecutionAndPublication);

        // Пул загруженных библиотек Vst3Module (доступ строго из общего потока VSTHostThread)
        private static readonly Dictionary<string, CachedModuleEntry> LoadedModules = new(StringComparer.OrdinalIgnoreCase);

        /// <summary>
        /// Возвращает путь установленного VST3-плагина по имени из кэша (O(1)).
        /// </summary>
        public static string? FindPluginPath(string name)
        {
            return CachedPluginPaths.Value.TryGetValue(name, out string? path) ? path : null;
        }

        /// <summary>
        /// Возвращает отсортированный список имён всех доступных VST3-плагинов из кэша.
        /// </summary>
        public static string[] GetCachedPluginNames()
        {
            return CachedPluginPaths.Value.Keys
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        /// <summary>
        /// Принудительно сбрасывает кэш путей (например, если пользователь установил новый плагин).
        /// </summary>
        public static void InvalidatePluginPathCache()
        {
            if (!CachedPluginPaths.IsValueCreated)
                return;

            CachedPluginPaths.Value.Clear();
            foreach (Vst3ModuleInfo info in Vst3PluginScanner.EnumerateInstalled())
            {
                CachedPluginPaths.Value.TryAdd(info.Name, info.Path);
            }
        }

        /// <summary>
        /// Фоновый прогрев кэша путей при старте приложения.
        /// </summary>
        public static void WarmUp()
        {
            _ = Task.Run(() => _ = CachedPluginPaths.Value);
        }

        /// <summary>
        /// Синхронный прогрев кэша путей (используется перед пакетной проверкой доступности).
        /// </summary>
        public static void WarmUpSync()
        {
            _ = CachedPluginPaths.Value;
        }

        /// <summary>
        /// Выгружает все закэшированные модули из памяти (вызывать при завершении работы приложения).
        /// </summary>
        public static void ClearModulePool()
        {
            VSTHostThread host = VSTHostThread.Acquire();
            try
            {
                host.Invoke(() =>
                {
                    foreach (CachedModuleEntry entry in LoadedModules.Values)
                    {
                        try { entry.Module.Dispose(); } catch { }
                    }
                    LoadedModules.Clear();
                });
            }
            finally
            {
                host.Release();
            }
        }

        #endregion Кэш путей и пул модулей

        #region Поля

        private const int RequestedBlockSize = 1024;
        private const int SwapGraceMs = 100;

        private readonly VSTHostThread vstHost;

        // Доступ к плагину из аудиопотока выполняется только через Volatile.Read/Write
        private Vst3Plugin? plugin;
        private Vst3PluginView? view;
        private VstEditorForm? editorForm;

        private const int StatePollIntervalMs = 250;
        private System.Windows.Forms.Timer? statePollTimer;
        private double[]? paramSnapshot;

        // Заранее выделенные scratch-буферы для чередования (без аллокаций в аудиопотоке)
        private float[]? inBuffer;
        private float[]? outBuffer;
        private int inChannels;
        private int outChannels;
        private int maxBlockSize;

        #endregion Поля

        #region События

        /// <summary>
        /// Возникает при изменении состояния плагина: смена параметра в редакторе
        /// или закрытие редактора. Вызывается в потоке VST.
        /// </summary>
        public event EventHandler<VSTStateChangedEventArgs>? StateChanged;

        #endregion События

        #region Вспомогательный класс окна

        /// <summary>
        /// Инструментальная форма редактора VST3, исключённая из Alt+Tab / Win+Tab
        /// за счёт стиля WS_EX_TOOLWINDOW и отсутствия привязки к межпроцессному Owner.
        /// </summary>
        private sealed class VstEditorForm : Form
        {
            private const int WS_EX_TOOLWINDOW = 0x00000080;

            public VstEditorForm()
            {
                ShowInTaskbar = false;
                FormBorderStyle = FormBorderStyle.FixedSingle;
                MaximizeBox = false;
                MinimizeBox = false;
                StartPosition = FormStartPosition.Manual;
            }

            protected override CreateParams CreateParams
            {
                get
                {
                    CreateParams cp = base.CreateParams;
                    cp.ExStyle |= WS_EX_TOOLWINDOW;
                    return cp;
                }
            }
        }

        #endregion Вспомогательный класс окна

        #region Основные функции

        // Приватный конструктор для пакетного создания внутри общего STA-потока
        private VSTGuitarTone(string name, VSTDescriptor desc, VSTHostThread sharedHost) : base(name, desc)
        {
            vstHost = sharedHost;
        }

        public VSTGuitarTone(string name, VSTDescriptor desc) : base(name, desc)
        {
            string pluginPath = FindPluginPath(desc.Name)
                ?? throw new FileNotFoundException(
                    $"VST3-плагин '{desc.Name}' не найден среди установленных.", desc.Name);

            vstHost = VSTHostThread.Acquire();

            Exception? loadError = null;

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
                vstHost.Release();
                throw new InvalidOperationException(
                    $"Не удалось загрузить VST3-плагин '{desc.Name}'.", loadError);
            }
        }

        /// <summary>
        /// Пакетно создаёт пачку VST-тонов за один проход в общем STA-потоке
        /// без накладных расходов на многократные межпоточные Invoke.
        /// </summary>
        public static Task CreateBatchAsync(
            IEnumerable<(string Name, VSTDescriptor Descriptor)> items,
            ConcurrentDictionary<string, GuitarTone> target,
            CancellationToken cancellationToken = default)
        {
            List<(string Name, VSTDescriptor Descriptor)> batch = items.ToList();
            if (batch.Count == 0)
                return Task.CompletedTask;

            TaskCompletionSource tcs = new(TaskCreationOptions.RunContinuationsAsynchronously);
            VSTHostThread host = VSTHostThread.Acquire();

            host.Post(() =>
            {
                try
                {
                    foreach ((string toneName, VSTDescriptor desc) in batch)
                    {
                        if (cancellationToken.IsCancellationRequested)
                        {
                            tcs.TrySetCanceled(cancellationToken);
                            return;
                        }

                        string? pluginPath = FindPluginPath(desc.Name);
                        if (pluginPath == null)
                            continue;

                        // Захватываем ссылку на общий STA-поток для каждого созданного тона
                        VSTGuitarTone tone = new(toneName, desc, VSTHostThread.Acquire());
                        try
                        {
                            tone.DoLoad(pluginPath, desc.State);
                            target[toneName] = tone;
                        }
                        catch (Exception ex)
                        {
                            System.Diagnostics.Debug.WriteLine(
                                $"[VSTGuitarTone] Ошибка пакетной загрузки тона '{toneName}' ({desc.Name}): {ex}");
                            tone.Dispose();
                        }
                    }

                    tcs.TrySetResult();
                }
                catch (Exception ex)
                {
                    tcs.TrySetException(ex);
                }
                finally
                {
                    host.Release();
                }
            });

            return tcs.Task;
        }

        // Выполняется в общем потоке VST
        private void DoLoad(string path, byte[] state)
        {
            CachedModuleEntry entry = GetOrLoadModuleEntry(path);

            // Каждый вызов CreatePlugin создаёт полностью изолированный экземпляр
            // процессора и контроллера параметров со своим независимым состоянием.
            Vst3Plugin activePlugin = entry.Module.CreatePlugin(
                entry.AudioClass,
                Consts.SampleRate,
                RequestedBlockSize);

            try
            {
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

                Volatile.Write(ref plugin, activePlugin);
            }
            catch
            {
                try { activePlugin.Dispose(); } catch { }
                throw;
            }
        }

        /// <summary>
        /// Загружает новое состояние плагина в существующий экземпляр без пересоздания.
        /// Вызывается, когда в дескрипторе изменилось только состояние.
        /// </summary>
        public void UpdateState(byte[] state)
        {
            vstHost.Invoke(() =>
            {
                Vst3Plugin? activePlugin = Volatile.Read(ref plugin);
                if (activePlugin == null)
                    return;

                try
                {
                    activePlugin.LoadState(state);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[VSTGuitarTone] Не удалось загрузить состояние плагина '{Name}': {ex.Message}");
                }
            });
        }

        // Выполняется в общем потоке VST
        private static CachedModuleEntry GetOrLoadModuleEntry(string path)
        {
            if (LoadedModules.TryGetValue(path, out CachedModuleEntry? existing))
                return existing;

            Vst3Module loadedModule = Vst3Module.Load(path);
            try
            {
                IReadOnlyList<Vst3ClassInfo> classes = loadedModule.GetClasses();

                Vst3ClassInfo? classInfo =
                    classes.FirstOrDefault(c => c.IsAudioModule && c.IsEffect)
                    ?? classes.FirstOrDefault(c => c.IsAudioModule);

                if (classInfo == null)
                    throw new InvalidOperationException("В плагине нет класса аудио-модуля.");

                CachedModuleEntry entry = new()
                {
                    Module = loadedModule,
                    AudioClass = classInfo
                };

                LoadedModules[path] = entry;
                return entry;
            }
            catch
            {
                try { loadedModule.Dispose(); } catch { }
                throw;
            }
        }

        public override void Process(ReadOnlySpan<float> input, in Span<float> left, in Span<float> right)
        {
            Vst3Plugin? activePlugin = Volatile.Read(ref plugin);
            if (activePlugin == null)
                return;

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

                    activePlugin.Process(inSlice, currentOutBuffer.AsSpan(0, blockFrames * currentOutChannels), blockFrames);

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
                input.CopyTo(left);
                input.CopyTo(right);
            }
        }

        /// <inheritdoc/>
        public override bool TryUpdate(GuitarToneDescriptor newDescriptor)
        {
            if (newDescriptor is not VSTDescriptor newVst || Descriptor is not VSTDescriptor oldVst)
                return false;

            // Смена имени плагина требует полной пересоздания тона
            if (!string.Equals(newVst.Name, oldVst.Name, StringComparison.OrdinalIgnoreCase))
                return false;

            // Изменилось только состояние - применяем его к существующему плагину
            if (!newVst.State.AsSpan().SequenceEqual(oldVst.State.AsSpan()))
            {
                UpdateState(newVst.State);
                Descriptor = newDescriptor;
            }

            return true;
        }

        #region Редактор

        /// <summary>
        /// Открывает окно редактора плагина поверх Tauri или закрывает его при повторном вызове.
        /// </summary>
        public void OpenEditor(IntPtr window)
        {
            vstHost.Post(() =>
            {
                if (editorForm != null && !editorForm.IsDisposed && editorForm.Visible)
                {
                    CloseEditorCore();
                    return;
                }

                CleanupEditorState();

                Vst3Plugin? activePlugin = Volatile.Read(ref plugin);
                if (activePlugin == null)
                    return;

                Vst3PluginView? editorView = null;
                VstEditorForm? form = null;

                try
                {
                    editorView = activePlugin.CreateView();
                    if (editorView == null)
                        return;

                    form = new VstEditorForm
                    {
                        Text = $"{Name} - {((VSTDescriptor)Descriptor).Name}",
                        TopMost = true
                    };

                    form.FormClosing += (sender, args) =>
                    {
                        DetachAndDisposeView();
                    };

                    form.FormClosed += (sender, args) =>
                    {
                        if (ReferenceEquals(editorForm, form))
                            editorForm = null;
                    };

                    Vst3ViewSize initialSize = editorView.GetSize();
                    if (initialSize.Width > 0 && initialSize.Height > 0)
                        form.ClientSize = new Size(initialSize.Width, initialSize.Height);

                    PositionFormOverTauri(form, window);

                    form.Show();
                    form.Update();

                    float scale = form.DeviceDpi / 96f;
                    editorView.AttachTo(form.Handle, scale);

                    Vst3ViewSize attachedSize = editorView.GetSize();
                    if (attachedSize.Width > 0 && attachedSize.Height > 0 &&
                        (attachedSize.Width != form.ClientSize.Width || attachedSize.Height != form.ClientSize.Height))
                    {
                        form.ClientSize = new Size(attachedSize.Width, attachedSize.Height);
                        PositionFormOverTauri(form, window);
                    }

                    editorView.Resized += (sender, newSize) =>
                    {
                        if (!form.IsDisposed && newSize.Width > 0 && newSize.Height > 0)
                        {
                            form.ClientSize = new Size(newSize.Width, newSize.Height);
                        }
                    };

                    view = editorView;
                    editorForm = form;

                    ActivateEditorWindow(form);
                    StartStatePolling();
                }
                catch (Exception ex)
                {
                    LogEditorError("OpenEditor", ex);
                    try { editorView?.Detach(); } catch { }
                    try { editorView?.Dispose(); } catch { }
                    try { form?.Dispose(); } catch { }
                    view = null;
                    editorForm = null;
                }
            });
        }

        private static void PositionFormOverTauri(Form form, IntPtr tauriHwnd)
        {
            Rectangle targetArea;

            if (tauriHwnd != IntPtr.Zero && IsWindow(tauriHwnd) && GetWindowRect(tauriHwnd, out RECT tauriRect))
            {
                targetArea = Rectangle.FromLTRB(tauriRect.Left, tauriRect.Top, tauriRect.Right, tauriRect.Bottom);
            }
            else
            {
                targetArea = Screen.PrimaryScreen?.WorkingArea ?? Screen.PrimaryScreen?.Bounds ?? Rectangle.Empty;
            }

            int x = targetArea.X + (targetArea.Width - form.Width) / 2;
            int y = targetArea.Y + (targetArea.Height - form.Height) / 2;

            Rectangle screenBounds = Screen.FromRectangle(targetArea).WorkingArea;
            x = Math.Clamp(x, screenBounds.Left, Math.Max(screenBounds.Left, screenBounds.Right - form.Width));
            y = Math.Clamp(y, screenBounds.Top, Math.Max(screenBounds.Top, screenBounds.Bottom - form.Height));

            form.Location = new Point(x, y);
        }

        private void CloseEditorCore()
        {
            DetachAndDisposeView();

            VstEditorForm? form = editorForm;
            editorForm = null;

            if (form != null && !form.IsDisposed)
            {
                form.TopMost = false;
                form.Close();
                form.Dispose();
            }
        }

        private void CleanupEditorState()
        {
            DetachAndDisposeView();

            VstEditorForm? form = editorForm;
            editorForm = null;

            if (form != null && !form.IsDisposed)
            {
                try { form.Dispose(); } catch { }
            }
        }

        private void DetachAndDisposeView()
        {
            StopStatePolling();

            Vst3PluginView? currentView = view;
            view = null;

            if (currentView != null)
            {
                try { currentView.Detach(); } catch (Exception ex) { LogEditorError("Detach", ex); }
                try { currentView.Dispose(); } catch (Exception ex) { LogEditorError("Dispose", ex); }
                PublishStateChanged();
            }
        }

        private static void ActivateEditorWindow(Form form)
        {
            try
            {
                form.Activate();
                if (!SetForegroundWindow(form.Handle))
                {
                    keybd_event(VK_MENU, 0, KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP, UIntPtr.Zero);
                    SetForegroundWindow(form.Handle);
                }
            }
            catch (Exception ex)
            {
                LogEditorError("ActivateEditorWindow", ex);
            }
        }

        private static void LogEditorError(string stage, Exception ex)
        {
            System.Diagnostics.Debug.WriteLine($"[VSTGuitarTone] Ошибка редактора на этапе '{stage}': {ex}");
        }

        #region P/Invoke

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int Left;
            public int Top;
            public int Right;
            public int Bottom;
        }

        [DllImport("user32.dll")]
        private static extern bool IsWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern bool GetWindowRect(IntPtr hWnd, out RECT lpRect);

        [DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr hWnd);

        [DllImport("user32.dll")]
        private static extern void keybd_event(byte bVk, byte bScan, uint dwFlags, UIntPtr dwExtraInfo);

        private const byte VK_MENU = 0x12;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        #endregion P/Invoke

        #endregion Редактор

        #region Состояние плагина

        private void StartStatePolling()
        {
            StopStatePolling();
            paramSnapshot = ReadParameterValues();

            statePollTimer = new System.Windows.Forms.Timer { Interval = StatePollIntervalMs };
            statePollTimer.Tick += OnStatePollTick;
            statePollTimer.Start();
        }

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

        private void OnStatePollTick(object? sender, EventArgs e)
        {
            if (Volatile.Read(ref plugin) == null)
            {
                StopStatePolling();
                return;
            }

            double[] values = ReadParameterValues();

            if (paramSnapshot != null
                && paramSnapshot.Length == values.Length
                && paramSnapshot.SequenceEqual(values))
                return;

            paramSnapshot = values;
            PublishStateChanged();
        }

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

        private void DisposeCurrent()
        {
            CloseEditorCore();

            bool hadPlugin = Volatile.Read(ref plugin) != null;

            if (hadPlugin)
            {
                Volatile.Write(ref plugin, null);
                Thread.Sleep(SwapGraceMs);
            }

            // Освобождаем только конкретный экземпляр плагина;
            // нативный Vst3Module остаётся в пуле для мгновенного повторного использования
            try { plugin?.Dispose(); } catch { }
            plugin = null;

            inBuffer = null;
            outBuffer = null;
        }

        public override void Dispose()
        {
            vstHost.Invoke(() => DisposeCurrent());
            vstHost.Release();
            base.Dispose();
        }

        #endregion IDisposable
    }
}
