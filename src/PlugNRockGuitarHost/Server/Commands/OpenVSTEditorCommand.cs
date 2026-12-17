namespace PlugNRockGuitarHost.Server.Commands
{
    public class OpenVSTEditorCommand : BasicCommand<object?, object?>
    {
        public override string Type => "openVstEditor";

        public OpenVSTEditorCommand(Func<object?, object?> action) : base(action)
        {
        }
    }
}