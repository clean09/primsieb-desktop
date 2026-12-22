using Microsoft.Win32;

namespace PrimSieb.Core;

public static class HardwareInfo
{
    static string _cpu;

    public static string CpuName
    {
        get
        {
            if (_cpu != null) return _cpu;
            try
            {
                using var k = Registry.LocalMachine.OpenSubKey(@"HARDWARE\DESCRIPTION\System\CentralProcessor\0");
                _cpu = (k?.GetValue("ProcessorNameString") as string)?.Trim();
            }
            catch { }
            return _cpu ??= "CPU";
        }
    }

    public static int Threads => Environment.ProcessorCount;
}
