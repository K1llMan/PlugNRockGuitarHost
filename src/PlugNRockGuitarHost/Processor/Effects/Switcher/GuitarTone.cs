using PlugNRockGuitarHost.Processor.Models;

namespace PlugNRockGuitarHost.Processor.Effects.Switcher
{
    /// <summary>
    /// Базовый класс варианта гитарного тона (модель NAM или VST3-плагин).
    /// </summary>
    public abstract class GuitarTone : IDisposable
    {
        #region Свойства

        /// <summary>
        /// Название тона
        /// </summary>
        protected string Name { get; }

        /// <summary>Описание, по которому создан тон.</summary>
        public GuitarToneDescriptor Descriptor { get; protected set; }

        #endregion Свойства

        #region Основные функции

        protected GuitarTone(string name, GuitarToneDescriptor desc)
        {
            Name = name;
            Descriptor = desc;
        }

        /// <summary>
        /// Обрабатывает буферы звука: результат возвращается в left/right.
        /// </summary>
        public abstract void Process(ReadOnlySpan<float> input, in Span<float> left, in Span<float> right);

        /// <summary>
        /// Пытается обновить тон на месте по новому описанию, не пересоздавая его.
        /// Возвращает true, если обновление выполнено или изменений нет;
        /// false - если требуется полная пересоздание тона.
        /// </summary>
        public virtual bool TryUpdate(GuitarToneDescriptor newDescriptor) => false;

        #endregion Основные функции

        #region IDisposable

        public virtual void Dispose()
        {
            GC.SuppressFinalize(this);
        }

        #endregion IDisposable
    }
}
