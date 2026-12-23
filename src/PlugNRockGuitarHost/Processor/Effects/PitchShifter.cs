using RubberBandSharp;

namespace PlugNRockGuitarHost.Processor.Effects
{
    public class PitchShifter : BasicEffect
    {
        #region Поля

        private readonly RubberBandStretcherMono stretcher;
        private int pitchSemitones = 0;

        private const RubberBandStretcher.Options EngineFiner = (RubberBandStretcher.Options)0x20000000;


        #endregion Поля

        #region Свойства

        public override string Name => "PitchShifter";

        #endregion Свойства

        #region Основные функции

        public PitchShifter()
        {
            // Настройка для работы в реальном времени
            RubberBandStretcher.Options options =
                RubberBandStretcher.Options.ProcessRealTime |
                EngineFiner |
                RubberBandStretcher.Options.PitchHighQuality |
                RubberBandStretcher.Options.TransientsCrisp |
                RubberBandStretcher.Options.WindowShort;

            stretcher = new RubberBandStretcherMono(
                Consts.SampleRate,
                options,
                initialTimeRatio: 1.0,  // Темп не меняем
                initialPitchScale: 1.0
            );
        }

        public override void Process(ReadOnlySpan<float> input, in Span<float> left, in Span<float> right)
        {
            if (pitchSemitones == 0)
                return;

            stretcher.Process(left, (uint)input.Length, false);

            int available = stretcher.Available();
            if (available == 0)
                return;

            // Не забираем больше, чем вмещают выходные буферы
            int toRetrieve = Math.Min(available, left.Length);

            // Забираем результат сразу в первый выходной буфер
            stretcher.Retrieve(left, (uint)toRetrieve);

            left.CopyTo(right);
        }

        public void SetPitch(int semitones)
        {
            pitchSemitones = semitones;

            stretcher.SetPitchScale(Math.Pow(2.0, pitchSemitones / 12.0));
        }

        #endregion Основные функции
    }
}