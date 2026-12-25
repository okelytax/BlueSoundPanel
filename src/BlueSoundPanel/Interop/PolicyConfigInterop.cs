using System.Runtime.InteropServices;

namespace BlueSoundPanel.Interop;

internal enum AudioPolicyRole : uint
{
    Console = 0,
    Multimedia = 1,
    Communications = 2
}

/// <summary>
/// Windows Core Audio internal IPolicyConfig interface used to change default
/// playback/communications endpoints programmatically on Windows 10/11.
/// </summary>
[ComImport]
[Guid("f8679f50-850a-41cf-9c72-430f290290c8")]
[InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
internal interface IPolicyConfig
{
    [PreserveSig] int GetMixFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, out IntPtr ppFormat);
    [PreserveSig] int GetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out IntPtr ppFormat);
    [PreserveSig] int ResetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName);
    [PreserveSig] int SetDeviceFormat([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pEndpointFormat, IntPtr pMixFormat);
    [PreserveSig] int GetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, int bDefault, out long pmftDefaultPeriod, out long pmftMinimumPeriod);
    [PreserveSig] int SetProcessingPeriod([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, ref long pmftPeriod);
    [PreserveSig] int GetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
    [PreserveSig] int SetShareMode([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr pMode);
    [PreserveSig] int GetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr key, IntPtr pv);
    [PreserveSig] int SetPropertyValue([MarshalAs(UnmanagedType.LPWStr)] string pszDeviceName, IntPtr key, IntPtr pv);

    [PreserveSig]
    int SetDefaultEndpoint(
        [In, MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId,
        [In, MarshalAs(UnmanagedType.U4)] AudioPolicyRole eRole);

    [PreserveSig]
    int SetEndpointVisibility(
        [In, MarshalAs(UnmanagedType.LPWStr)] string wszDeviceId,
        [In, MarshalAs(UnmanagedType.Bool)] bool bVisible);
}

[ComImport]
[Guid("870af99c-171d-4f9e-af0d-e63df40c2bc9")]
internal class CPolicyConfigClient
{
}

public static class PolicyConfigInterop
{
    /// <summary>
    /// Sets the specified Core Audio endpoint ID as the default for Console,
    /// Multimedia, and Communications roles.
    /// </summary>
    public static void SetDefaultEndpointForAllRoles(string endpointId)
    {
        if (string.IsNullOrWhiteSpace(endpointId))
            throw new ArgumentException("Audio endpoint ID must not be empty.", nameof(endpointId));

        object? comObj = null;
        try
        {
            comObj = new CPolicyConfigClient();
            if (comObj is not IPolicyConfig policyConfig)
                throw new InvalidOperationException("Unable to query IPolicyConfig from CPolicyConfigClient.");

            var roles = new[]
            {
                AudioPolicyRole.Console,
                AudioPolicyRole.Multimedia,
                AudioPolicyRole.Communications
            };

            foreach (var role in roles)
            {
                int hr = policyConfig.SetDefaultEndpoint(endpointId, role);
                if (hr < 0)
                    Marshal.ThrowExceptionForHR(hr);
            }
        }
        finally
        {
            if (comObj is not null && Marshal.IsComObject(comObj))
                Marshal.ReleaseComObject(comObj);
        }
    }
}
