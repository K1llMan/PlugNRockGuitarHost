using MessagePack;

namespace PlugNRockGuitarHost.Processor.Models
{
    [MessagePackObject(keyAsPropertyName: true)]
    [MessagePackFormatter(typeof(GuitarToneDescriptorMessagePackFormatter<,>))]
    public class GuitarToneDescriptor
    {
        public GuitarToneType Type { get; set; }
    }
}