namespace PlugNRockGuitarHost.Server.Commands
{
    public class GetVSTPluginsCommand : BasicCommand<object, string[]>
    {
        public override string Type => "getVSTPlugins";

        public GetVSTPluginsCommand(Func<object?, string[]?> action) : base(action)
        {
        }
    }
}