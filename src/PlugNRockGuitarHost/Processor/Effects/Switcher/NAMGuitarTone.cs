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
        private readonly CabinetEffect? cabinet;
        private readonly float outputGain;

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

        #endregion Вспомогательные функции

        #region Основные функции

        public NAMGuitarTone(string name, NAMDescriptor desc, string modelsPath) : base(name, desc)
        {
            NamModel model = NamModel.Load(Path.Join(modelsPath, desc.Model));
            processor = model.CreateProcessor();

            // Прогрев, чтобы не было щёлчков
            Span<float> empty = new float[1024];
            processor.Process(empty, empty);

            outputGain = CalculateOutputGainLinear(model) * desc.OutputGain;

            // Есть файл импульса и модель без кабинета
            if (!string.IsNullOrEmpty(desc.CabinetImpulse) && File.Exists(desc.CabinetImpulse))
            {
                cabinet = new CabinetEffect();
                cabinet.LoadImpulseResponse(desc.CabinetImpulse);
                cabinet.Configure(WaveFormat.CreateIeeeFloatWaveFormat(Consts.SampleRate, 1));
                // Прогрев, чтобы не было щёлчков
                cabinet.Process(empty);
            }
        }

        public override void Process(ReadOnlySpan<float> input, in Span<float> left, in Span<float> right)
        {
            processor.Process(left, left);
            cabinet?.Process(left);

            // Корректируем выходную громкость
            for (int i = 0; i < left.Length; i++)
                left[i] *= outputGain;

            left.CopyTo(right);
        }

        #endregion Основные функции
    }
}