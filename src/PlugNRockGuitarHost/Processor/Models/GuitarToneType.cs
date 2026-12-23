using MessagePack;
using MessagePack.Formatters;

namespace PlugNRockGuitarHost.Processor.Models
{
    [MessagePackFormatter(typeof(EnumAsStringFormatterFactory<GuitarToneType>))]
    public enum GuitarToneType
    {
        NAM,
        VST3
    }
}