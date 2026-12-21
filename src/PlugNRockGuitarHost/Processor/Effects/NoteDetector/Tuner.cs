namespace PlugNRockGuitarHost.Processor.Effects.NoteDetector
{
    public class TuneChangedEventArgs : EventArgs
    {
        public float Frequency { get; }

        public TuneChangedEventArgs(float frequency)
        {
            Frequency = frequency;
        }
    }

    public class Tuner : BasicNoteDetector
    {
        #region Поля

        private readonly int bufferSize = 4096;

        private readonly float low = 60f;        // Минимальная частота (Гц)
        private readonly float high = 1500f;     // Максимальная частота (Гц)

        private DateTime lastTuneChangeTime = DateTime.MinValue;

        #endregion Поля

        #region Свойства

        public override string Name => "Tuner";

        #endregion Свойства

        #region События

        public event EventHandler<TuneChangedEventArgs>? TuneChanged;

        #endregion События

        #region Вспомогательные функции

        #region Одна нота

        public static float GetPitchYinPrecise(
            ReadOnlySpan<float> samples,
            int samplingRate,
            float low = 60f,
            float high = 1000f,
            float cmdfThreshold = 0.15f)
        {
            int minTau = (int)(samplingRate / high);
            int maxTau = (int)(samplingRate / low);
            int halfWindow = samples.Length / 2;

            if (maxTau >= halfWindow)
                maxTau = halfWindow - 1;

            if (minTau >= maxTau)
                return 0f;

            // Используем stackalloc, чтобы не нагружать сборщик мусора (GC)
            Span<float> yinBuffer = maxTau + 1 <= 2048
                ? stackalloc float[maxTau + 1]
                : new float[maxTau + 1];

            yinBuffer[0] = 1f;
            float runningSum = 0f;
            int tauEstimate = -1;

            // 1. Вычисляем функцию разности и кумулятивную нормализацию (CMDF)
            for (int tau = 1; tau <= maxTau; tau++)
            {
                float diffSum = 0f;
                for (int j = 0; j < halfWindow; j++)
                {
                    float delta = samples[j] - samples[j + tau];
                    diffSum += delta * delta;
                }

                runningSum += diffSum;
                yinBuffer[tau] = runningSum > 0 ? diffSum * tau / runningSum : 1f;

                // 2. Ищем первый локальный минимум ниже порога
                if (tau >= minTau && tau > 1)
                {
                    if (yinBuffer[tau - 1] < cmdfThreshold && yinBuffer[tau - 1] < yinBuffer[tau])
                    {
                        tauEstimate = tau - 1;
                        break;
                    }
                }
            }

            if (tauEstimate == -1)
                return 0f;

            // 3. Параболическая интерполяция для получения дробного tau
            float betterTau = tauEstimate;
            if (tauEstimate > 0 && tauEstimate < maxTau)
            {
                float s0 = yinBuffer[tauEstimate - 1];
                float s1 = yinBuffer[tauEstimate];
                float s2 = yinBuffer[tauEstimate + 1];

                float denominator = 2f * (2f * s1 - s2 - s0);
                if (MathF.Abs(denominator) > 1e-6f)
                {
                    betterTau += (s2 - s0) / denominator;
                }
            }

            return samplingRate / betterTau;
        }

        private void DetectNote(float[] window)
        {
            // Вызываем статический метод Pitch.FromYin напрямую для массива сэмплов
            float frequency = GetPitchYinPrecise(
                samples: window,
                samplingRate: Consts.SampleRate,
                low: low,        // Минимальная частота (Гц)
                high: high,     // Максимальная частота (Гц)
                cmdfThreshold: 0.15f // Порог уверенности (меньше = строже)
            );

            // Если алгоритм не уверен или тишина, он возвращает 0
            if (frequency > 0)
                ChangeNotes(frequency);
        }

        #endregion Одна нота

        #endregion Вспомогательные функции

        #region Основные функции

        #region Основные функции

        protected void ChangeNotes(float frequency)
        {
            // Дебаунс: не отправляем событие чаще, чем раз в период дебаунса
            if ((DateTime.Now - lastTuneChangeTime).TotalMilliseconds < debouncePeriodMs)
                return;

            lastTuneChangeTime = DateTime.Now;

            TuneChanged?.Invoke(this, new TuneChangedEventArgs(frequency));
        }

        #endregion Основные функции

        private async Task PredictNotes(Action<float[]> detector)
        {
            float[] slidingWindow = new float[bufferSize];

            while (!tokenSource.Token.IsCancellationRequested)
            {
                if (ringBuffer.Count >= bufferSize)
                {
                    SlideWindow(slidingWindow, bufferSize / 2);

                    if (!NoiseGate(slidingWindow))
                        detector(slidingWindow);
                }

                await Task.Delay(10);
            }
        }

        public Tuner()
        {
            // По умолчанию отключён
            SetEnabled(false);

            tokenSource = new();
            Task.Run(() => 
                PredictNotes(DetectNote), 
                tokenSource.Token
            );
        }

        public override void Process(ReadOnlySpan<float> input, in Span<float> left, in Span<float> right)
        {
            foreach (float sample in input)
                ringBuffer.Enqueue(sample);
        }

        #endregion Основные функции
    }
}