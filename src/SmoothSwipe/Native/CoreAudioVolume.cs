using System.Runtime.InteropServices;

namespace SmoothSwipe.Native;

/// <summary>
/// Direct Windows Core Audio COM interop for zero-latency, smooth master volume scrubbing.
/// </summary>
internal sealed class CoreAudioVolume : IDisposable
{
    private const int eRender = 0;
    private const int eMultimedia = 1;
    private const uint CLSCTX_ALL = 23;

    private static readonly Guid CLSID_MMDeviceEnumerator = new("BCDE0395-E52F-467C-8E3D-C4579291692E");
    private static readonly Guid IID_IAudioEndpointVolume = new("5CDF2C82-841E-4546-9722-0CF74078229A");

    [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDeviceEnumerator
    {
        int NotImpl1();
        [PreserveSig]
        int GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice ppDevice);
    }

    [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IMMDevice
    {
        [PreserveSig]
        int Activate(ref Guid iid, uint dwClsCtx, nint pActivationParams, [MarshalAs(UnmanagedType.IUnknown)] out object ppInterface);
    }

    [ComImport, Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    private interface IAudioEndpointVolume
    {
        int RegisterControlChangeNotify(nint pNotify);
        int UnregisterControlChangeNotify(nint pNotify);
        int GetChannelCount(out uint pnChannelCount);
        int SetMasterVolumeLevel(float fLevelDB, ref Guid pguidEventContext);
        int SetMasterVolumeLevelScalar(float fLevel, ref Guid pguidEventContext);
        int GetMasterVolumeLevel(out float pfLevelDB);
        int GetMasterVolumeLevelScalar(out float pfLevel);
        int SetChannelVolumeLevel(uint nChannel, float fLevelDB, ref Guid pguidEventContext);
        int SetChannelVolumeLevelScalar(uint nChannel, float fLevel, ref Guid pguidEventContext);
        int GetChannelVolumeLevel(uint nChannel, out float pfLevelDB);
        int GetChannelVolumeLevelScalar(uint nChannel, out float pfLevel);
        int SetMute([MarshalAs(UnmanagedType.Bool)] bool bMute, ref Guid pguidEventContext);
        int GetMute([MarshalAs(UnmanagedType.Bool)] out bool pbMute);
    }

    private IAudioEndpointVolume? GetEndpoint()
    {
        try
        {
            var enumeratorType = Type.GetTypeFromCLSID(CLSID_MMDeviceEnumerator);
            if (enumeratorType is null) return null;
            var enumerator = (IMMDeviceEnumerator?)Activator.CreateInstance(enumeratorType);
            if (enumerator is null) return null;

            if (enumerator.GetDefaultAudioEndpoint(eRender, eMultimedia, out var device) != 0 || device is null)
                return null;

            var iid = IID_IAudioEndpointVolume;
            if (device.Activate(ref iid, CLSCTX_ALL, 0, out var obj) != 0)
                return null;

            return obj as IAudioEndpointVolume;
        }
        catch
        {
            return null;
        }
    }

    public int AdjustVolumePercent(double deltaPercent)
    {
        var ep = GetEndpoint();
        if (ep is null) return -1;

        try
        {
            ep.GetMasterVolumeLevelScalar(out float current);
            float next = Math.Clamp(current + (float)(deltaPercent / 100.0), 0f, 1f);
            Guid ctx = Guid.Empty;
            if (next > 0f)
            {
                ep.SetMute(false, ref ctx);
            }
            ep.SetMasterVolumeLevelScalar(next, ref ctx);
            return (int)Math.Round(next * 100);
        }
        catch
        {
            return -1;
        }
    }

    public bool? ToggleMute()
    {
        var ep = GetEndpoint();
        if (ep is null) return null;

        try
        {
            ep.GetMute(out bool isMuted);
            bool nextMuted = !isMuted;
            Guid ctx = Guid.Empty;
            ep.SetMute(nextMuted, ref ctx);
            return nextMuted;
        }
        catch
        {
            return null;
        }
    }

    public void Dispose() { }
}
