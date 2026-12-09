// The phone's device name for its session (main, 4 December 2026), outside MAUI: a fixed name for the checks.
static class DeviceInfo
{
    public static DeviceInfoStub Current { get; } = new();
    public sealed class DeviceInfoStub
    {
        public string Manufacturer => "Contract";
        public string Model => "Check";
        public string Platform => "Test";
    }
}
