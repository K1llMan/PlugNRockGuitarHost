using System.Collections.Concurrent;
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

        // Таймаут (мс) ожидания ухода старого тона из аудиопотока (завершения
        // кроссфейда) перед его освобождением при пересоздании тона.
        private const int ReplaceDisposeTimeoutMs = 1000;

        #region Сглаживание переключения

        private static int fadeMs = 15;
        private static int fadeSamples = (int)(Consts.SampleRate * (fadeMs / 1000f));
        private int fadePosition = 0;

        #endregion Сглаживание переключения

        #region Переключение эффектов

        private Dictionary<string, GuitarTone> effects = new();
        private GuitarTone? currentEffect;
        private GuitarTone? nextEffect;

        #endregion Переключение эффектов

        #endregion Поля

        #region Свойства

        public override string Name => "ToneSwitcher";

        #endregion Свойства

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
        private GuitarTone CreateTone(string name, GuitarToneDescriptor desc) => desc switch
        {
            NAMDescriptor nam => new NAMGuitarTone(name, nam, modelsPath),
            VSTDescriptor vst => new VSTGuitarTone(name, vst),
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
                    float t = (float)fadePosition / fadeSamples;
                    float angle = t * MathF.PI * 0.5f;
                    left[i] = curLeft[i] * MathF.Cos(angle) + nextLeft[i] * MathF.Sin(angle);

                    fadePosition++;
                }
                else
                {
                    left[i] = nextLeft[i];
                }
            }

            left.CopyTo(right);

            if (fadePosition >= fadeSamples)
            {
                fadePosition = 0;

                GuitarTone? latest = Volatile.Read(ref nextEffect);
                if (latest != null)
                {
                    Volatile.Write(ref currentEffect, latest);
                    Volatile.Write(ref nextEffect, null);
                }
            }
        }

        /// <summary>
        /// Подписывается на изменение состояния VST-тона, чтобы пробросить его наружу.
        /// </summary>
        private void SubscribeVstStateChanged(string toneName, GuitarTone tone)
        {
            if (tone is VSTGuitarTone vstTone)
            {
                vstTone.StateChanged += (sender, e) =>
                    VstStateChanged?.Invoke(this, new VSTToneStateChangedEventArgs(toneName, e.State));
            }
        }

        /// <summary>
        /// Заменяет тон с тем же именем новым: создаёт тон, помещает его в словарь,
        /// плавно переводит аудиопоток на новый тон и затем освобождает старый.
        /// </summary>
        private void ReplaceTone(string name, GuitarToneDescriptor descriptor)
        {
            if (!effects.TryGetValue(name, out GuitarTone? oldTone))
                return;

            // Новый тон недоступен - оставляем старый без изменений
            if (!IsToneAvailable(descriptor))
                return;

            GuitarTone newTone;
            try
            {
                newTone = CreateTone(name, descriptor);
            }
            catch (Exception ex)
            {
                System.Diagnostics.Debug.WriteLine(
                    $"[GuitarToneSwitcher] Не удалось пересоздать тон '{name}': {ex.Message}");
                return;
            }

            effects[name] = newTone;
            SubscribeVstStateChanged(name, newTone);

            GuitarTone? current = Volatile.Read(ref currentEffect);
            GuitarTone? next = Volatile.Read(ref nextEffect);

            if (ReferenceEquals(current, oldTone))
            {
                // Старый тон звучит - плавно переходим на новый через кроссфейд
                Volatile.Write(ref nextEffect, newTone);
            }
            else if (ReferenceEquals(next, oldTone))
            {
                // Старый тон ожидал перехода - отменяем отложенное переключение
                Volatile.Write(ref nextEffect, null);
                fadePosition = 0;
            }

            DisposeAfterDetach(oldTone, newTone);
        }

        /// <summary>
        /// Освобождает старый тон после его ухода из аудиопотока. Ожидает завершения
        /// кроссфейда; если аудиопоток не запущен, принудительно подменяет тон,
        /// чтобы не освободить объект, который ещё используется.
        /// </summary>
        private void DisposeAfterDetach(GuitarTone oldTone, GuitarTone replacement)
        {
            Task.Run(() =>
            {
                int waited = 0;
                while (waited < ReplaceDisposeTimeoutMs)
                {
                    GuitarTone? cur = Volatile.Read(ref currentEffect);
                    GuitarTone? nxt = Volatile.Read(ref nextEffect);
                    if (!ReferenceEquals(cur, oldTone) && !ReferenceEquals(nxt, oldTone))
                        break;

                    Thread.Sleep(10);
                    waited += 10;
                }

                // Тон всё ещё в аудиопотоке (поток не запущен) - принудительно
                // подменяем его, чтобы не освободить используемый объект
                if (ReferenceEquals(Volatile.Read(ref currentEffect), oldTone))
                {
                    Volatile.Write(ref currentEffect, replacement);
                    Volatile.Write(ref nextEffect, null);
                    fadePosition = 0;
                }
                else if (ReferenceEquals(Volatile.Read(ref nextEffect), oldTone))
                {
                    Volatile.Write(ref nextEffect, null);
                    fadePosition = 0;
                }

                // Даём завершиться уже идущим аудиоподпискам
                Thread.Sleep(SwapGraceMs);
                oldTone.Dispose();
            });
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
                    Volatile.Write(ref currentEffect, next);
                    Volatile.Write(ref nextEffect, null);
                }
                else
                {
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
            InitAsync(options).GetAwaiter().GetResult();
        }

        private async Task InitAsync(Dictionary<string, GuitarToneDescriptor> options, CancellationToken cancellationToken = default)
        {
            // Убираем старые эффекты из аудиопотока
            Volatile.Write(ref currentEffect, null);
            Volatile.Write(ref nextEffect, null);
            fadePosition = 0;

            Dictionary<string, GuitarTone> oldEffects = effects;
            effects = new();

            // Параллельно с загрузкой новых эффектов освобождаем старые
            Task cleanupTask = Task.Run(() =>
            {
                if (oldEffects.Count > 0)
                {
                    Thread.Sleep(SwapGraceMs);

                    foreach (GuitarTone oldEffect in oldEffects.Values)
                        oldEffect.Dispose();
                }
            }, cancellationToken);

            // Прогреваем кэш путей VST3 один раз перед фильтрацией
            await Task.Run(VSTGuitarTone.WarmUpSync, cancellationToken);

            List<KeyValuePair<string, GuitarToneDescriptor>> availableOptions = options
                .Where(o => IsToneAvailable(o.Value))
                .ToList();

            ConcurrentDictionary<string, GuitarTone> loadedEffects = new(StringComparer.Ordinal);

            List<KeyValuePair<string, GuitarToneDescriptor>> namItems = availableOptions
                .Where(o => o.Value is NAMDescriptor)
                .ToList();

            List<KeyValuePair<string, GuitarToneDescriptor>> vstItems = availableOptions
                .Where(o => o.Value is VSTDescriptor)
                .ToList();

            // 1. NAM-тоны создаются параллельно на всех ядрах CPU
            Task namTask = namItems.Count == 0
                ? Task.CompletedTask
                : Task.Run(() =>
                {
                    Parallel.ForEach(
                        namItems,
                        new ParallelOptions
                        {
                            MaxDegreeOfParallelism = Environment.ProcessorCount,
                            CancellationToken = cancellationToken
                        },
                        item =>
                        {
                            loadedEffects[item.Key] = CreateTone(item.Key, item.Value);
                        });
                }, cancellationToken);

            // 2. VST3-тоны создаются пакетом за один проход в общем STA-потоке
            Task vstTask = vstItems.Count == 0
                ? Task.CompletedTask
                : VSTGuitarTone.CreateBatchAsync(
                    vstItems.Select(x => (x.Key, (VSTDescriptor)x.Value)),
                    loadedEffects,
                    cancellationToken);

            await Task.WhenAll(cleanupTask, namTask, vstTask);

            effects = new Dictionary<string, GuitarTone>(loadedEffects);

            // Подписываемся на изменения состояния VST-тонов, чтобы пробросить их наружу
            foreach (KeyValuePair<string, GuitarTone> effect in effects)
                SubscribeVstStateChanged(effect.Key, effect.Value);
        }

        public void SetEffect(string name)
        {
            if (!effects.TryGetValue(name, out GuitarTone? tone))
                return;

            if (ReferenceEquals(tone, Volatile.Read(ref currentEffect)))
                return;

            Volatile.Write(ref nextEffect, tone);
        }

        public void OpenEditor(OpenVSTEditorParams parameters)
        {
            if (!effects.TryGetValue(parameters.Name, out GuitarTone? tone))
                return;

            if (tone is VSTGuitarTone vstTone)
                vstTone.OpenEditor((IntPtr)parameters.Window);
        }

        /// <summary>
        /// Возвращает имена установленных VST3-плагинов из кэша,
        /// отсортированные по алфавиту без повторного сканирования диска.
        /// </summary>
        public string[] GetAvailableVSTPlugins()
        {
            return VSTGuitarTone.GetCachedPluginNames();
        }

        /// <summary>
        /// Изменяет тон с указанным именем без переинициализации всего списка:
        /// если тона нет - создаёт и инициализирует новый; при смене типа тона
        /// пересоздаёт его; иначе точечно обновляет только изменённые параметры.
        /// </summary>
        public void Change(string name, GuitarToneDescriptor descriptor)
        {
            // Такого тона ещё нет - создаём и инициализируем новый
            if (!effects.TryGetValue(name, out GuitarTone? existing))
            {
                if (!IsToneAvailable(descriptor))
                    return;

                try
                {
                    GuitarTone newTone = CreateTone(name, descriptor);
                    effects[name] = newTone;
                    SubscribeVstStateChanged(name, newTone);
                }
                catch (Exception ex)
                {
                    System.Diagnostics.Debug.WriteLine(
                        $"[GuitarToneSwitcher] Не удалось создать тон '{name}': {ex.Message}");
                }
                return;
            }

            // Тип тона сменился - пересоздаём с новым типом
            if (existing.Descriptor.Type != descriptor.Type)
            {
                ReplaceTone(name, descriptor);
                return;
            }

            // Тот же тип - пробуем точечно обновить без пересоздания;
            // если это невозможно, пересоздаём тон
            if (!existing.TryUpdate(descriptor))
                ReplaceTone(name, descriptor);
        }

        public void Rename(string oldName, string newName)
        {
            if (effects.Remove(oldName, out GuitarTone value))
                effects[newName] = value;
        }

        public void Delete(string name)
        {
            if (effects.Remove(name, out GuitarTone value))
                value.Dispose();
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
