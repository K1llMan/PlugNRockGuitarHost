using Microsoft.AspNetCore.SignalR;

using PlugNRockGuitarHost.Processor;
using PlugNRockGuitarHost.Processor.Models;

namespace PlugNRockGuitarHost.Server
{
    public class GuitarHostHub: Hub
    {
        #region Поля

        private GuitarProcessor processor;

        #endregion Поля

        #region Основные функции

        public GuitarHostHub(GuitarProcessor guitarProcessor)
        {
            processor = guitarProcessor;
        }

        public string[] GetDrivers()
        {
            return processor.GetDrivers();
        }

        public void InitProcessor(string? driver)
        {
            if (driver != null)
                processor.Init(driver);
        }

        public void StartProcessor()
        {
            processor.Start();
        }

        public void StopProcessor()
        {
            processor.Stop();
        }

        public void EnableTuner(bool? enable)
        {
            if (enable != null)
                processor.Tuner?.SetEnabled((bool)enable);
        }

        public void SetPitch(int? pitch)
        {
            if (pitch != null)
                processor.PitchShifter?.SetPitch((int)pitch);
        }

        public void InitToneSwitcher(Dictionary<string, GuitarToneDescriptor?>? tones)
        {
            if (processor.ToneSwitcher == null || tones == null)
                return;

            processor.ToneSwitcher.Init(tones!);
            processor.ToneSwitcher.SetEnabled(true);
        }

        public void SetToneSwitcherEffect(string? effect) {
            if (effect != null)
                processor.ToneSwitcher?.SetEffect(effect);
        }

        public string[] GetVSTPlugins()
        {
            return processor.ToneSwitcher?.GetAvailableVSTPlugins() ?? new string[] { };
        }

        public void OpenVSTEditor(OpenVSTEditorParams? parameters) {
            if (parameters != null)
                processor.ToneSwitcher?.OpenEditor(parameters);
        }

        public void ChangeTone(string name, GuitarToneDescriptor? descriptor)
        {
            if (string.IsNullOrEmpty(name) || descriptor == null)
                return;

            processor.ToneSwitcher?.Change(name, descriptor);
        }

        public void RenameTone(string oldName, string newName)
        {
            if (string.IsNullOrEmpty(oldName) || string.IsNullOrEmpty(newName))
                return;

            processor.ToneSwitcher?.Rename(oldName, newName);
        }

        public void DeleteTone(string name)
        {
            if (string.IsNullOrEmpty(name))
                return;

            processor.ToneSwitcher?.Delete(name);
        }


        public void SetVolume(float? volume)
        {
            if (volume != null)
                processor.Volume?.Volume = (float)volume;
        }

        public void SetVolumeBalance(float? volume)
        {
            if (volume != null)
                processor.Volume?.Balance = (float)volume;
        }

        #endregion Основные функции
    }
}