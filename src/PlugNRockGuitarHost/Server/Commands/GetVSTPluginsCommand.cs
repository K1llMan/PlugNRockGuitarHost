using PlugNRockGuitarHost.Processor.Models;

namespace PlugNRockGuitarHost.Server.Commands
{
    public class GetVSTPluginsCommand : BasicCommand<object, VSTPluginInfo[]>
    {
        public override string Type => "getVSTPlugins";

        public GetVSTPluginsCommand(Func<object?, VSTPluginInfo[]?> action) : base(action)
        {
        }
    }
}