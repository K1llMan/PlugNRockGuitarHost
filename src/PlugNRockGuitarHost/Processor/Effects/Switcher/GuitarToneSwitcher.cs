using NAudio.Vst3;

using PlugNRockGuitarHost.Processor.Models;

namespace PlugNRockGuitarHost.Processor.Effects.Switcher
{
    /// <summary>
    /// Данные события изменения состояния VST3-плагина гитарного тона.
    /// </summary>
    public class VSTToneStateChangedEventArgs : EventArgs
    {
        /// <summary>Имя тона - ключ в словаре, переданном в <see cref="GuitarToneSwitcher.Init"/>.</summary>
        public string Name { get; }

        /// <summary>Новое состояние плагина в формате Vst3Plugin.SaveState.</summary>
        public byte[] State { get; }

        public VSTToneStateChangedEventArgs(string name, byte[] state)
        {
            Name = name;
            State = state;
        }
    }

    public class GuitarToneSwitcher : BasicEffect
    {
        #region Поля

        private string modelsPath;

        // Пауза (мс) перед уничтожением старых эффектов при повторной инициализации,
        // чтобы дать завершиться уже идущим аудиоподпискам.
        private const int SwapGraceMs = 100;

        #region Сглаживание переключения

        private static int fadeMs = 15;
        private static int fadeSamples = (int) (Consts.SampleRate * (fadeMs / 1000f));
        private int fadePosition = 0;

        #endregion Сглаживание переключения

        #region Переключение эффектов

        private Dictionary<string, GuitarTone> effects = new();
        private GuitarTone? currentEffect;
        private GuitarTone? nextEffect;

        #endregion Переключение эффектов

        #endregion Поля

        #region События

        /// <summary>
        /// Возникает при изменении состояния VST3-плагина тона: смена параметра
        /// в редакторе плагина или закрытие редактора. Вызывается в потоке VST.
        /// </summary>
        public event EventHandler<VSTToneStateChangedEventArgs>? VstStateChanged;

        #endregion События

        #region Вспомогательные функции

        /// <summary>
        /// Проверяет, доступен ли эффект: для NAM - существует ли файл модели,
        /// для VST3 - находится ли плагин по имени среди установленных.
        /// </summary>
        private bool IsToneAvailable(GuitarToneDescriptor desc) => desc switch
        {
            NAMDescriptor nam => File.Exists(Path.Join(modelsPath, nam.Model)),
            VSTDescriptor vst => VSTGuitarTone.FindPluginPath(vst.Name) != null,
            _ => false
        };

        /// <summary>
        /// Создаёт тон нужного типа по описанию варианта эффекта.
        /// </summary>
        private GuitarTone CreateTone(GuitarToneDescriptor desc) => desc switch
        {
            NAMDescriptor nam => new NAMGuitarTone(nam, modelsPath),
            VSTDescriptor vst => new VSTGuitarTone(vst),
            _ => throw new NotSupportedException($"Неизвестный тип эффекта: {desc.Type}")
        };

        private void PrepareCrossfade(GuitarTone effect, ReadOnlySpan<float> input, in Span<float> left, in Span<float> right,
            out Span<float> outLeft)
        {
            outLeft = new float[left.Length];
            Span<float> outRight = new float[right.Length];

            left.CopyTo(outLeft);
            right.CopyTo(outRight);

            effect.Process(input, outLeft, outRight);
        }

        private void Crossfade(ReadOnlySpan<float> input, in Span<float> left, in Span<float> right)
        {
            GuitarTone? current = Volatile.Read(ref currentEffect);
            GuitarTone? next = Volatile.Read(ref nextEffect);

            if (current == null || next == null)
                return;

            PrepareCrossfade(current, input, left, right, out Span<float> curLeft);
            PrepareCrossfade(next, input, left, right, out Span<float> nextLeft);

            for (int i = 0; i < curLeft.Length; i++)
            {
                if (fadePosition < fadeSamples)
                {
                    // Прогресс перехода от 0.0 (начало) до 1.0 (конец)
                    float t = (float)fadePosition / fadeSamples;

                    // Вариант Б: Равномощный кроссфейд (без провала громкости в середине)
                    float angle = t * MathF.PI * 0.5f;
                    left[i] = curLeft[i] * MathF.Cos(angle) + nextLeft[i] * MathF.Sin(angle);

                    fadePosition++;
                }
                else
                {
                    // Кроссфейд завершён
                    left[i] = nextLeft[i];
                }
            }

            left.CopyTo(right);

            if (fadePosition >= fadeSamples)
            {
                fadePosition = 0;

                // Могла прийти новая команда переключения - фиксируем актуальный эффект
                GuitarTone? latest = Volatile.Read(ref nextEffect);
                if (latest != null)
                {
                    Volatile.Write(ref currentEffect, latest);
                    Volatile.Write(ref nextEffect, null);
                }
            }
        }

        #endregion Вспомогательные функции

        #region Основные функции

        public GuitarToneSwitcher(string path)
        {
            modelsPath = path;
        }

        public override void Process(ReadOnlySpan<float> input, in Span<float> left, in Span<float> right)
        {
            GuitarTone? next = Volatile.Read(ref nextEffect);

            if (next != null)
                if (Volatile.Read(ref currentEffect) == null)
                {
                    // Первый тон запускается без перекрытия
                    Volatile.Write(ref currentEffect, next);
                    Volatile.Write(ref nextEffect, null);
                }
                else
                {
                    // Перекрытие при переключении эффектов
                    Crossfade(input, left, right);
                    return;
                }

            GuitarTone? current = Volatile.Read(ref currentEffect);
            if (current == null)
                return;

            current.Process(input, left, right);
        }

        public void Init(Dictionary<string, GuitarToneDescriptor> options)
        {
            // Убираем старые эффекты из аудиопотока
            Volatile.Write(ref currentEffect, null);
            Volatile.Write(ref nextEffect, null);
            fadePosition = 0;

            Dictionary<string, GuitarTone> oldEffects = effects;
            effects = new();

            if (oldEffects.Count > 0)
            {
                // Ждём завершения идущих аудиоподписок перед уничтожением
                Thread.Sleep(SwapGraceMs);

                foreach (GuitarTone oldEffect in oldEffects.Values)
                    oldEffect.Dispose();
            }

            effects = options
                .Where(o => IsToneAvailable(o.Value))
                .ToDictionary(o => o.Key, o => CreateTone(o.Value));

            // Подписываемся на изменения состояния VST-тонов, чтобы пробросить их наружу
            foreach (KeyValuePair<string, GuitarTone> effect in effects)
            {
                if (effect.Value is VSTGuitarTone vstTone)
                {
                    string toneName = effect.Key;
                    vstTone.StateChanged += (sender, e) =>
                        VstStateChanged?.Invoke(this, new VSTToneStateChangedEventArgs(toneName, e.State));
                }
            }
        }

        public void SetEffect(string name)
        {
            if (!effects.TryGetValue(name, out GuitarTone? tone))
                return;

            // Не запускаем переключение на тот же эффект
            if (ReferenceEquals(tone, Volatile.Read(ref currentEffect)))
                return;

            Volatile.Write(ref nextEffect, tone);
        }

        public void OpenEditor()
        {
            if (currentEffect is VSTGuitarTone tone)
                tone.OpenEditor();
        }

        public void CloseEditor()
        {
            if (currentEffect is VSTGuitarTone tone)
                tone.CloseEditor();
        }

        /// <summary>
        /// Возвращает имена установленных VST3-плагинов, дедуплицированные по имени
        /// и отсортированные по алфавиту. Модули плагинов не загружаются -
        /// выполняется только перечисление файловых путей стандартных папок
        /// установки (Vst3PluginScanner.DefaultSearchPaths).
        /// </summary>
        public string[] GetAvailableVSTPlugins()
        {
            return Vst3PluginScanner.EnumerateInstalled()
                .Select(m => m.Name)
                .Distinct(StringComparer.OrdinalIgnoreCase)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }

        #endregion Основные функции

        #region IDisposable

        public override void Dispose()
        {
            Volatile.Write(ref currentEffect, null);
            Volatile.Write(ref nextEffect, null);

            foreach (GuitarTone effect in effects.Values)
                effect.Dispose();

            effects.Clear();

            base.Dispose();
        }

        #endregion IDisposable
    }
}
