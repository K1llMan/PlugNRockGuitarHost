namespace PlugNRockGuitarHost.Processor.Models
{
    public class NAMDescriptor : GuitarToneDescriptor
    {
        public NAMDescriptor()
        {
            Type = GuitarToneType.NAM;
        }

        public string Model { get; set; } = "";
        public string CabinetImpulse { get; set; } = "";
        public float OutputGain { get; set; } = 1.0f;
    }
}