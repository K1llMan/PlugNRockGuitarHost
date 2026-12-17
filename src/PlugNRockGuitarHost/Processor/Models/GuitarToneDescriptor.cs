using System.Text.Json.Serialization;

namespace PlugNRockGuitarHost.Processor.Models
{
    [JsonConverter(typeof(GuitarToneDescriptorJsonConverter))]
    public class GuitarToneDescriptor
    {
        public GuitarToneType Type { get; set; }
    }
}