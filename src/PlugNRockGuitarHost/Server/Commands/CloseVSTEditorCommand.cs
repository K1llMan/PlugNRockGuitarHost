namespace PlugNRockGuitarHost.Server.Commands
{
    public class CloseVSTEditorCommand : BasicCommand<object?, object?>
    {
        public override string Type => "closeVSTEditor";

        public CloseVSTEditorCommand(Func<object?, object?> action) : base(action)
        {
        }
    }
}