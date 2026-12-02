namespace PlugNRockGuitarHost.Server.Commands
{
    public class EnableTunerCommand : BasicCommand<bool?, object?>
    {
        public override string Type => "enableTuner";

        public EnableTunerCommand(Func<bool?, object?> action) : base(action)
        {
        }
    }
}