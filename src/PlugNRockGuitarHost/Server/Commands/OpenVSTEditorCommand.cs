using PlugNRockGuitarHost.Processor.Models;

namespace PlugNRockGuitarHost.Server.Commands
{
    public class OpenVSTEditorCommand : BasicCommand<OpenVSTEditorParams?, object?>
    {
        public override string Type => "openVSTEditor";

        public OpenVSTEditorCommand(Func<OpenVSTEditorParams?, object?> action) : base(action)
        {
        }
    }
}