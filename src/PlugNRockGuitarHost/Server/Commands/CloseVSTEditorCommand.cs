namespace PlugNRockGuitarHost.Server.Commands
{
    public class CloseVSTEditorCommand : BasicCommand<object?, object?>
    {
        public override string Type => "closeVstEditor";

        public CloseVSTEditorCommand(Func<object?, object?> action) : base(action)
        {
        }
    }
}