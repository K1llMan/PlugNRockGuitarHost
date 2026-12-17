namespace PlugNRockGuitarHost.Server.Commands
{
    public class InitVstCommand : BasicCommand<string?, object?>
    {
        public override string Type => "initVst";

        public InitVstCommand(Func<string?, object?> action) : base(action)
        {
        }
    }
}