using PlugNRockGuitarHost.Processor.Models;

namespace PlugNRockGuitarHost.Server.Commands
{
    public class InitToneSwitcherCommand : BasicCommand<Dictionary<string, GuitarToneDescriptor>?, object?>
    {
        public override string Type => "initToneSwitcher";

        public InitToneSwitcherCommand(Func<Dictionary<string, GuitarToneDescriptor>?, object?> action) : base(action)
        {
        }
    }
}