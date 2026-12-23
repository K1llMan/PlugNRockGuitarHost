using System.Diagnostics;
using System.Runtime.InteropServices;

public static class RealtimeAudioBoost
{
    [DllImport("winmm.dll")]
    private static extern uint timeBeginPeriod(uint uPeriod);

    [DllImport("kernel32.dll", SetLastError = true)]
    private static extern bool SetProcessInformation(
        IntPtr hProcess,
        int ProcessInformationClass,
        ref PROCESS_POWER_THROTTLING_STATE ProcessInformation,
        int ProcessInformationSize);

    [StructLayout(LayoutKind.Sequential)]
    private struct PROCESS_POWER_THROTTLING_STATE
    {
        public uint Version;
        public uint ControlMask;
        public uint StateMask;
    }

    private const int ProcessPowerThrottling = 4;
    private const uint PROCESS_POWER_THROTTLING_CURRENT_VERSION = 1;
    private const uint PROCESS_POWER_THROTTLING_EXECUTION_SPEED = 0x1;

    public static void Enable()
    {
        // 1. Высокий приоритет процесса (как у DAW)
        using Process currentProcess = Process.GetCurrentProcess();
        currentProcess.PriorityClass = ProcessPriorityClass.High;

        // 2. Таймер Windows с шагом 1 мс (именно это делает JUCE при открытии окна!)
        timeBeginPeriod(1);

        // 3. Отключаем Windows Power Throttling (EcoQoS) для фонового C#-процесса без окон
        var throttling = new PROCESS_POWER_THROTTLING_STATE
        {
            Version = PROCESS_POWER_THROTTLING_CURRENT_VERSION,
            ControlMask = PROCESS_POWER_THROTTLING_EXECUTION_SPEED,
            StateMask = 0 // 0 = запретить троттлинг
        };

        SetProcessInformation(
            currentProcess.Handle,
            ProcessPowerThrottling,
            ref throttling,
            Marshal.SizeOf<PROCESS_POWER_THROTTLING_STATE>());
    }

    [DllImport("winmm.dll")]
    private static extern uint timeEndPeriod(uint uPeriod);

    public static void Disable()
    {
        timeEndPeriod(1);
    }
}