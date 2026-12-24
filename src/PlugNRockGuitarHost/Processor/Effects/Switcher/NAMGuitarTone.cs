using NAudio.Effects;
using NAudio.Nam;
using NAudio.Wave;

using PlugNRockGuitarHost.Processor.Models;

namespace PlugNRockGuitarHost.Processor.Effects.Switcher
{
    /// <summary>
    /// Гитарный тон на основе NAM-модели (опционально с импульсом cabinet IR).
    /// </summary>
    public class NAMGuitarTone : GuitarTone
    {
        #region Поля

        // Целевой уровень громкости (в стандартном плагине NAM обычно -18.0 дБ)
        private const float defaultTargetLoudnessDb = -12.0f;

        private readonly NamProcessor processor;

        // Кабинет и выходной гейн могут обновляться на месте (метод Change),
        // поэтому доступ из аудиопотока выполняется через Volatile.Read/Write
        private CabinetEffect? cabinet;
        private readonly float modelGain;
        private float outputGain;

        #endregion Поля

        #region Вспомогательные функции

        /// <summary>
        /// Возвращает линейный множитель выходного гейна для нормализации громкости модели.
        /// </summary>
        public static float CalculateOutputGainLinear(NamModel model, float targetLoudnessDb = defaultTargetLoudnessDb, float userTrimDb = 0.0f)
        {
            float compensationDb = 0.0f;

            if (model.Metadata.Loudness is { } modelLoudness)
            {
                // Вычисляем разницу между целевой громкостью и громкостью модели
                compensationDb = targetLoudnessDb - (float)modelLoudness;

                // Защита от экстремальных значений в битых файлах
                compensationDb = Math.Clamp(compensationDb, -36.0f, 36.0f);
            }

            float totalDb = compensationDb + userTrimDb;
            return MathF.Pow(10f, totalDb / 20f);
        }

        /// <summary>
        /// Создаёт кабинетный эффект из файла импульса и прогревает его, чтобы не было щёлчков.
        /// </summary>
        private static CabinetEffect CreateCabinet(string impulsePath)
        {
            CabinetEffect cab = new();
            cab.LoadImpulseResponse(impulsePath);
            cab.Configure(WaveFormat.CreateIeeeFloatWaveFormat(Consts.SampleRate, 1));

            // Прогрев, чтобы не было щёлчков
            Span<float> empty = new float[1024];
            cab.Process(empty);
            return cab;
        }

        /// <summary>
        /// Обновляет кабинет на месте при смене импульса. Создаётся новый объект,
        /// чтобы аудиопоток не обращался к старому кабинету во время замены.
        /// </summary>
        private void UpdateCabinet(string impulsePath)
        {
            if (string.IsNullOrEmpty(impulsePath) || !File.Exists(impulsePath))
            {
                // Импульса нет - убираем кабинет
                Volatile.Write(ref cabinet, null);
                return;
            }

            Volatile.Write(ref cabinet, CreateCabinet(impulsePath));
        }

        /// <summary>
        /// Обновляет только выходной гейн при смене его значения в дескрипторе.
        /// </summary>
        private void UpdateOutputGain(float gain)
        {
            Volatile.Write(ref outputGain, modelGain * gain);
        }

        #endregion Вспомогательные функции

        #region Основные функции

        public NAMGuitarTone(string name, NAMDescriptor desc, string modelsPath) : base(name, desc)
        {
            NamModel model = NamModel.Load(Path.Join(modelsPath, desc.Model));
            processor = model.CreateProcessor();

            // Прогрев, чтобы не было щёлчков
            Span<float> empty = new float[1024];
            processor.Process(empty, empty);

            modelGain = CalculateOutputGainLinear(model);
            outputGain = modelGain * desc.OutputGain;

            // Есть файл импульса и модель без кабинета
            if (!string.IsNullOrEmpty(desc.CabinetImpulse) && File.Exists(desc.CabinetImpulse))
                cabinet = CreateCabinet(desc.CabinetImpulse);
        }

        public override void Process(ReadOnlySpan<float> input, in Span<float> left, in Span<float> right)
        {
            processor.Process(left, left);

            CabinetEffect? cab = Volatile.Read(ref cabinet);
            cab?.Process(left);

            // Корректируем выходную громкость
            float gain = Volatile.Read(ref outputGain);
            for (int i = 0; i < left.Length; i++)
                left[i] *= gain;

            left.CopyTo(right);
        }

        /// <inheritdoc/>
        public override bool TryUpdate(GuitarToneDescriptor newDescriptor)
        {
            if (newDescriptor is not NAMDescriptor newNam || Descriptor is not NAMDescriptor oldNam)
                return false;

            // Процессор привязан к модели - смена модели требует полной пересоздания
            if (newNam.Model != oldNam.Model)
                return false;

            bool cabinetChanged = newNam.CabinetImpulse != oldNam.CabinetImpulse;
            bool gainChanged = newNam.OutputGain != oldNam.OutputGain;

            if (cabinetChanged)
                UpdateCabinet(newNam.CabinetImpulse);

            if (gainChanged)
                UpdateOutputGain(newNam.OutputGain);

            if (cabinetChanged || gainChanged)
                Descriptor = newDescriptor;

            return true;
        }

        #endregion Основные функции
    }
}