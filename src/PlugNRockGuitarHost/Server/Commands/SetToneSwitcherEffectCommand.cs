namespace PlugNRockGuitarHost.Server.Commands
{
    public class SetToneSwitcherEffectCommand : BasicCommand<string?, object?>
    {
        public override string Type => "setToneSwitcherEffect";

        public SetToneSwitcherEffectCommand(Func<string?, object?> action) : base(action)
        {
        }
    }
}