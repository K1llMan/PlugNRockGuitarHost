namespace PlugNRockGuitarHost.Processor.Effects
{
    /// <summary>
    /// Выделенный STA-поток с сервисным окном и циклом сообщений (message pump)
    /// для хостинга VST3-плагинов.
    /// </summary>
    /// <remarks>
    /// Окно (HWND) и цикл сообщений создаются <em>до</em> загрузки любого плагина.
    /// Это критично: некоторые плагины (например, с проверкой лицензии) требуют
    /// наличия оконного контекста и цикла сообщений на потоке инициализации —
    /// без них загрузка плагина зависает намертво.
    /// </remarks>
    public sealed class VSTHostThread : IDisposable
    {
        #region Поля

        // Координаты "за экраном" для скрытия сервисного окна от пользователя
        private const int OffscreenPosition = -32000;

        private Thread? thread;
        private Form? hostForm;
        private readonly ManualResetEventSlim ready = new(false);
        private volatile IntPtr hostHandle = IntPtr.Zero;
        private volatile bool disposed;

        #endregion Поля

        #region Свойства

        /// <summary>Дескриптор сервисного окна. Доступен после <see cref="Start"/>.</summary>
        public IntPtr HostHandle => hostHandle;

        /// <summary>
        /// Форма сервисного окна. Доступен только из потока VST
        /// (внутри <see cref="Post"/>/<see cref="Invoke"/>).
        /// </summary>
        public Form? HostForm => hostForm;

        #endregion Свойства

        #region Основные функции

        /// <summary>
        /// Запускает поток и ожидает (до 5 секунд) готовности сервисного окна.
        /// </summary>
        public void Start()
        {
            if (thread != null)
                return;

            thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "VSTHostThread"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            // Не блокируем вызывающий поток навсегда, если окно не создалось
            ready.Wait(TimeSpan.FromSeconds(5));
        }

        private void Run()
        {
            try
            {
                Application.EnableVisualStyles();

                hostForm = new Form
                {
                    ShowInTaskbar = false,
                    StartPosition = FormStartPosition.Manual,
                    Location = new Point(OffscreenPosition, OffscreenPosition),
                    Size = new Size(64, 64),
                    FormBorderStyle = FormBorderStyle.Sizable
                };

                // Сервисное окно нельзя закрывать пользователем крестиком:
                // закрытие главной формы завершает Application.Run и убивает
                // цикл сообщений вместе с потоком VST, после чего редактор
                // уже никогда не откроется (Post молча пропускает вызовы).
                // Вместо закрытия скрываем окно - см. OnHostFormClosing.
                hostForm.FormClosing += OnHostFormClosing;

                // Форсируем создание HWND до запуска цикла сообщений,
                // чтобы дескриптор окна существовал ещё до загрузки плагинов
                hostHandle = hostForm.Handle;

                ready.Set();

                // Цикл сообщений: обрабатывает окна и диалоги, создаваемые плагинами
                Application.Run(hostForm);
            }
            catch
            {
                // Разблокируем Start(), даже если окно не удалось создать
                ready.Set();
                throw;
            }
        }

        // Отменяет закрытие сервисного окна пользователем (крестик) и скрывает его,
        // чтобы цикл сообщений (Application.Run) продолжил работать и редактор
        // можно было открыть снова. При Dispose закрываем форму штатно.
        private void OnHostFormClosing(object? sender, FormClosingEventArgs e)
        {
            if (disposed)
                return;

            e.Cancel = true;
            hostForm?.Hide();
        }

        /// <summary>
        /// Асинхронно выполняет действие в потоке VST через цикл сообщений.
        /// Не блокирует вызывающий поток.
        /// </summary>
        public void Post(Action action)
        {
            Form? form = hostForm;
            if (disposed || form == null || form.IsDisposed)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[VSTHostThread] Post пропущен: disposed = {disposed}, form = {(form == null ? "null" : "disposed")}");
                return;
            }

            try
            {
                form.BeginInvoke(action);
            }
            catch
            {
                // Форма уничтожается — игнорируем
            }
        }

        /// <summary>
        /// Синхронно выполняет действие в потоке VST и ожидает завершения.
        /// </summary>
        public void Invoke(Action action)
        {
            Form? form = hostForm;
            if (disposed || form == null || form.IsDisposed)
                return;

            try
            {
                if (form.InvokeRequired)
                    form.Invoke(action);
                else
                    action();
            }
            catch
            {
                // Форма уничтожается — игнорируем
            }
        }

        #endregion Основные функции

        #region IDisposable

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;

            Form? form = hostForm;
            if (form != null && !form.IsDisposed && form.IsHandleCreated)
            {
                try
                {
                    // Закрываем форму асинхронно, чтобы не блокировать завершение,
                    // если поток VST завис
                    form.BeginInvoke(new Action(() => form.Close()));
                }
                catch
                {
                    // Игнорируем
                }
            }

            ready.Dispose();
        }

        #endregion IDisposable
    }
}