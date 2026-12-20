namespace PlugNRockGuitarHost.Processor.Effects
{
    /// <summary>
    /// Общий выделенный STA-поток с единым циклом сообщений (message pump)
    /// для всех экземпляров VST3-плагинов.
    /// </summary>
    /// <remarks>
    /// Большинство VST3-плагинов (особенно на движке JUCE) привязывают свой
    /// внутренний UI-менеджер (MessageManager) к первому потоку инициализации.
    /// Общий STA-поток исключает конфликты потоков при загрузке и открытии
    /// редакторов нескольких плагинов. Для маршалинга используется скрытый
    /// <see cref="Control"/> с принудительно созданным HWND без вызова Show(),
    /// поэтому окно не появляется в панели задач и Alt+Tab, но получает все
    /// системные сообщения и таймеры.
    /// </remarks>
    public sealed class VSTHostThread : IDisposable
    {
        #region Singleton / Подсчёт ссылок

        private static readonly object SyncRoot = new();
        private static VSTHostThread? sharedInstance;
        private static int refCount;

        /// <summary>
        /// Возвращает общий экземпляр <see cref="VSTHostThread"/>, запуская поток
        /// при первом обращении, и увеличивает счётчик активных потребителей.
        /// </summary>
        public static VSTHostThread Acquire()
        {
            lock (SyncRoot)
            {
                if (sharedInstance == null || sharedInstance.disposed)
                {
                    sharedInstance = new VSTHostThread();
                    sharedInstance.Start();
                    refCount = 0;
                }

                refCount++;
                return sharedInstance;
            }
        }

        /// <summary>
        /// Освобождает ссылку потребителя. Когда активных плагинов не остаётся,
        /// поток корректно завершается.
        /// </summary>
        public void Release()
        {
            bool shouldDispose = false;

            lock (SyncRoot)
            {
                if (refCount > 0)
                    refCount--;

                if (refCount == 0 && ReferenceEquals(sharedInstance, this))
                {
                    sharedInstance = null;
                    shouldDispose = true;
                }
            }

            if (shouldDispose)
                Dispose();
        }

        #endregion Singleton / Подсчёт ссылок

        #region Поля

        private Thread? thread;
        private Control? invoker;
        private readonly ManualResetEventSlim ready = new(false);
        private volatile bool disposed;

        #endregion Поля

        #region Основные функции

        public void Start()
        {
            if (thread != null)
                return;

            thread = new Thread(Run)
            {
                IsBackground = true,
                Name = "VSTHostThread_Shared"
            };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();

            ready.Wait(TimeSpan.FromSeconds(5));
        }

        private void Run()
        {
            try
            {
                Application.EnableVisualStyles();

                // Обычный скрытый Control (не Form и не HWND_MESSAGE):
                // - не создаёт окно верхнего уровня и не попадает в Alt+Tab / панель задач;
                // - получает стандартные оконные сообщения и WM_TIMER, нужные JUCE/iLok.
                invoker = new Control { Visible = false };
                _ = invoker.Handle;

                ready.Set();

                Application.Run();
            }
            catch
            {
                ready.Set();
                throw;
            }
            finally
            {
                invoker?.Dispose();
                invoker = null;
            }
        }

        /// <summary>
        /// Асинхронно выполняет действие в общем потоке VST через цикл сообщений.
        /// </summary>
        public void Post(Action action)
        {
            Control? target = invoker;
            if (disposed || target == null || target.IsDisposed || !target.IsHandleCreated)
                return;

            try
            {
                target.BeginInvoke(action);
            }
            catch
            {
                // Поток завершается — игнорируем
            }
        }

        /// <summary>
        /// Синхронно выполняет действие в общем потоке VST и ожидает завершения.
        /// </summary>
        public void Invoke(Action action)
        {
            Control? target = invoker;
            if (disposed || target == null || target.IsDisposed || !target.IsHandleCreated)
                return;

            try
            {
                if (target.InvokeRequired)
                    target.Invoke(action);
                else
                    action();
            }
            catch
            {
                // Поток завершается — игнорируем
            }
        }

        #endregion Основные функции

        #region IDisposable

        public void Dispose()
        {
            if (disposed)
                return;
            disposed = true;

            Control? target = invoker;
            if (target != null && !target.IsDisposed && target.IsHandleCreated)
            {
                try
                {
                    target.BeginInvoke(new Action(Application.ExitThread));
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
