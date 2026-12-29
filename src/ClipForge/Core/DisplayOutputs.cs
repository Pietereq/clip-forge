using System.Runtime.InteropServices;

namespace ClipForge.Core;

/// <summary>
/// ddagrab numbers monitors the way DXGI does on the first graphics card, while Windows Forms uses its own order.
/// This maps one to the other by device name, so the chosen monitor is the one that gets recorded.
/// </summary>
public static unsafe class DisplayOutputs
{
    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct OUTPUT_DESC
    {
        public fixed char DeviceName[32];
        public int Left, Top, Right, Bottom;
        public int AttachedToDesktop;
        public int Rotation;
        public IntPtr Monitor;
    }

    [DllImport("dxgi.dll", ExactSpelling = true)]
    private static extern int CreateDXGIFactory1(in Guid riid, out IntPtr factory);

    private static readonly Guid IidFactory1 = new("770aae78-f26f-4dba-a829-253c83d1b387");

    /// <summary>DXGI output number of a monitor on the first adapter, or null when it hangs off another card.</summary>
    public static int? FindOutputIndex(string deviceName)
    {
        try
        {
            var names = ListFirstAdapterOutputs();
            int i = names.FindIndex(n => string.Equals(n, deviceName, StringComparison.OrdinalIgnoreCase));
            return i >= 0 ? i : null;
        }
        catch (Exception ex)
        {
            Log.WarnThrottled("nagrywanie", "Nie udało się odczytać listy monitorów z DXGI", ex);
            return null;
        }
    }

    public static List<string> ListFirstAdapterOutputs()
    {
        var names = new List<string>();
        if (CreateDXGIFactory1(IidFactory1, out IntPtr factory) < 0) return names;
        IntPtr adapter = IntPtr.Zero;
        try
        {
            // IDXGIFactory::EnumAdapters is slot 7
            void** fv = *(void***)factory;
            if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)fv[7])(factory, 0, &adapter) < 0) return names;
            void** av = *(void***)adapter;
            for (uint i = 0; ; i++)
            {
                IntPtr output = IntPtr.Zero;
                // IDXGIAdapter::EnumOutputs is slot 7
                if (((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)av[7])(adapter, i, &output) < 0) break;
                try
                {
                    OUTPUT_DESC desc;
                    void** ov = *(void***)output;
                    // IDXGIOutput::GetDesc is slot 7
                    int hr = ((delegate* unmanaged[Stdcall]<IntPtr, OUTPUT_DESC*, int>)ov[7])(output, &desc);
                    names.Add(hr >= 0 ? new string(desc.DeviceName) : "");
                }
                finally { Marshal.Release(output); }
            }
        }
        finally
        {
            if (adapter != IntPtr.Zero) Marshal.Release(adapter);
            Marshal.Release(factory);
        }
        return names;
    }
}
