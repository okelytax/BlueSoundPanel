using System.Runtime.InteropServices;

namespace BlueSoundPanel.Interop;

/// <summary>
/// Issues KSPROPSETID_BtAudio (KSPROPERTY_ONESHOT_RECONNECT / DISCONNECT) commands
/// directly to the Windows Bluetooth audio Kernel Streaming filter via Core Audio
/// IDeviceTopology -> IConnector -> IKsControl.
/// </summary>
public static class BtAudioKsInterop
{
    private const uint ClsCtxAll = 0x17;
    private const uint KsPropertyTypeGet = 0x00000001;
    private const uint KsPropertyOneshotReconnect = 0;
    private const uint KsPropertyOneshotDisconnect = 1;

    private static readonly Guid KsPropSetIdBtAudio = new("7FA06C40-B8F6-4C7E-8556-E8C33A12E54D");
    private static readonly Guid IidDeviceTopology = new("2A07407E-6497-4A18-9787-32F79BD0D98F");
    private static readonly Guid IidKsControl = new("28F54685-06FD-11D2-B27A-00A0C9223196");

    [StructLayout(LayoutKind.Sequential)]
    private struct KsProperty
    {
        public Guid Set;
        public uint Id;
        public uint Flags;
    }

    [ComImport]
    [Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    private class MMDeviceEnumeratorCom
    {
    }

    [ComImport]
    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumeratorCom
    {
        [PreserveSig] int EnumAudioEndpoints(int dataFlow, uint dwStateMask, out IntPtr ppDevices);
        [PreserveSig] int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDeviceCom ppEndpoint);
        [PreserveSig] int GetDevice([MarshalAs(UnmanagedType.LPWStr)] string pwstrId, out IMMDeviceCom ppDevice);
    }

    [ComImport]
    [Guid("D666063F-1587-4E43-81F1-B948E807363F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceCom
    {
        [PreserveSig]
        int Activate(
            ref Guid iid,
            uint dwClsCtx,
            IntPtr pActivationParams,
            [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);

        [PreserveSig] int OpenPropertyStore(uint stgmAccess, out IntPtr ppProperties);
        [PreserveSig] int GetId([MarshalAs(UnmanagedType.LPWStr)] out string ppstrId);
        [PreserveSig] int GetState(out uint pdwState);
    }

    [ComImport]
    [Guid("2A07407E-6497-4A18-9787-32F79BD0D98F")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IDeviceTopologyCom
    {
        [PreserveSig] int GetConnectorCount(out uint pCount);
        [PreserveSig] int GetConnector(uint nIndex, out IConnectorCom ppConnector);
        [PreserveSig] int GetSubunitCount(out uint pCount);
        [PreserveSig] int GetSubunit(uint nIndex, out IntPtr ppSubunit);
        [PreserveSig] int GetPartById(uint nId, out IntPtr ppPart);
        [PreserveSig] int GetDeviceId([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrDeviceId);
    }

    [ComImport]
    [Guid("9C2C4058-23F5-41DE-877A-DF3AF236A09E")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IConnectorCom
    {
        [PreserveSig] int GetType(out int pType);
        [PreserveSig] int GetDataFlow(out int pFlow);
        [PreserveSig] int ConnectTo(IConnectorCom pConnectTo);
        [PreserveSig] int Disconnect();
        [PreserveSig] int IsConnected([MarshalAs(UnmanagedType.Bool)] out bool pbConnected);
        [PreserveSig] int GetConnectedTo(out IConnectorCom ppConTo);
        [PreserveSig] int GetConnectorIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrConnectorId);
        [PreserveSig] int GetDeviceIdConnectedTo([MarshalAs(UnmanagedType.LPWStr)] out string ppwstrDeviceId);
    }

    [ComImport]
    [Guid("28F54685-06FD-11D2-B27A-00A0C9223196")]
    [InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IKsControlCom
    {
        [PreserveSig]
        int KsProperty(
            IntPtr property,
            uint propertyLength,
            IntPtr propertyData,
            uint dataLength,
            out uint bytesReturned);

        [PreserveSig]
        int KsMethod(
            IntPtr method,
            uint methodLength,
            IntPtr methodData,
            uint dataLength,
            out uint bytesReturned);

        [PreserveSig]
        int KsEvent(
            IntPtr @event,
            uint eventLength,
            IntPtr eventData,
            uint dataLength,
            out uint bytesReturned);
    }

    public static bool TrySendReconnect(string audioEndpointId, out string? error)
        => TrySendBtAudioProperty(audioEndpointId, KsPropertyOneshotReconnect, out error);

    public static bool TrySendDisconnect(string audioEndpointId, out string? error)
        => TrySendBtAudioProperty(audioEndpointId, KsPropertyOneshotDisconnect, out error);

    private static bool TrySendBtAudioProperty(string audioEndpointId, uint propertyId, out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(audioEndpointId))
        {
            error = "Empty audio endpoint ID.";
            return false;
        }

        IMMDeviceEnumeratorCom? enumerator = null;
        IMMDeviceCom? endpointDevice = null;
        IDeviceTopologyCom? topology = null;
        IConnectorCom? connector = null;
        IMMDeviceCom? ksFilterDevice = null;
        IKsControlCom? ksControl = null;
        IntPtr propPtr = IntPtr.Zero;

        try
        {
            enumerator = (IMMDeviceEnumeratorCom)new MMDeviceEnumeratorCom();
            int hr = enumerator.GetDevice(audioEndpointId, out endpointDevice);
            if (hr < 0 || endpointDevice is null)
            {
                error = $"GetDevice failed (0x{hr:X8}).";
                return false;
            }

            Guid topologyIid = IidDeviceTopology;
            hr = endpointDevice.Activate(ref topologyIid, ClsCtxAll, IntPtr.Zero, out object topologyObj);
            if (hr < 0 || topologyObj is not IDeviceTopologyCom devTopo)
            {
                error = $"Activate(IDeviceTopology) failed (0x{hr:X8}).";
                return false;
            }
            topology = devTopo;

            hr = topology.GetConnectorCount(out uint connectorCount);
            if (hr < 0 || connectorCount == 0)
            {
                error = "No topology connectors found.";
                return false;
            }

            hr = topology.GetConnector(0, out connector);
            if (hr < 0 || connector is null)
            {
                error = $"GetConnector(0) failed (0x{hr:X8}).";
                return false;
            }

            hr = connector.GetDeviceIdConnectedTo(out string ksDeviceId);
            if (hr < 0 || string.IsNullOrWhiteSpace(ksDeviceId))
            {
                error = $"GetDeviceIdConnectedTo failed (0x{hr:X8}).";
                return false;
            }

            hr = enumerator.GetDevice(ksDeviceId, out ksFilterDevice);
            if (hr < 0 || ksFilterDevice is null)
            {
                error = $"GetDevice(KS filter) failed (0x{hr:X8}).";
                return false;
            }

            Guid ksIid = IidKsControl;
            hr = ksFilterDevice.Activate(ref ksIid, ClsCtxAll, IntPtr.Zero, out object ksObj);
            if (hr < 0 || ksObj is not IKsControlCom ks)
            {
                error = $"Activate(IKsControl) failed (0x{hr:X8}).";
                return false;
            }
            ksControl = ks;

            var prop = new KsProperty
            {
                Set = KsPropSetIdBtAudio,
                Id = propertyId,
                Flags = KsPropertyTypeGet
            };

            int propSize = Marshal.SizeOf<KsProperty>();
            propPtr = Marshal.AllocHGlobal(propSize);
            Marshal.StructureToPtr(prop, propPtr, false);

            hr = ksControl.KsProperty(propPtr, (uint)propSize, IntPtr.Zero, 0, out _);
            if (hr < 0)
            {
                error = $"KsProperty({propertyId}) returned 0x{hr:X8}.";
                return false;
            }

            return true;
        }
        catch (Exception ex)
        {
            error = ex.Message;
            return false;
        }
        finally
        {
            if (propPtr != IntPtr.Zero)
                Marshal.FreeHGlobal(propPtr);

            ReleaseCom(ksControl);
            ReleaseCom(ksFilterDevice);
            ReleaseCom(connector);
            ReleaseCom(topology);
            ReleaseCom(endpointDevice);
            ReleaseCom(enumerator);
        }
    }

    private static void ReleaseCom(object? obj)
    {
        if (obj is not null && Marshal.IsComObject(obj))
            Marshal.ReleaseComObject(obj);
    }
}
