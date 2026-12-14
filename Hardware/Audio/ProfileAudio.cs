using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using NAudio.CoreAudioApi;

namespace FancyEngine;

public static partial class VolumeEngine
{
    internal static List<(string Id, string Name)> Outputs()
    {
        var devices = new List<(string, string)>();
        ForEachActive(DataFlow.Render, d => devices.Add((d.ID, d.FriendlyName)));
        return devices;
    }

    internal static bool MicMuted => WithDefault(DataFlow.Capture, d => d.AudioEndpointVolume.Mute);
    internal static void ToggleMic() => WithDefault(DataFlow.Capture, d => d.AudioEndpointVolume.Mute = !d.AudioEndpointVolume.Mute);
    internal static string? OutputId => WithDefault(DataFlow.Render, d => d.ID);
    internal static void SetProfileVolume(float volume) => WithDefault(DataFlow.Render, d => d.AudioEndpointVolume.MasterVolumeLevelScalar = volume);
}

internal static class ProfileAudio
{
    static string? previous, selected;
    static float? previousVolume;
    static float appliedVolume;

    internal static void Apply(DesktopProfile profile)
    {
        Restore();
        var original = VolumeEngine.OutputId;
        if (!string.IsNullOrEmpty(profile.OutputId) && original != profile.OutputId &&
            VolumeEngine.Outputs().Any(d => d.Id == profile.OutputId) && Select(profile.OutputId))
            previous = original;
        selected = VolumeEngine.OutputId;
        if (selected == null || profile.Volume is < 0 or > 100) return;
        previousVolume = VolumeEngine.GetOutput();
        appliedVolume = profile.Volume / 100f;
        VolumeEngine.SetProfileVolume(appliedVolume);
    }

    internal static void Restore()
    {
        if (selected != null && selected == VolumeEngine.OutputId)
        {
            if (previousVolume.HasValue && Math.Abs(VolumeEngine.GetOutput() - appliedVolume) < 0.005f)
                VolumeEngine.SetProfileVolume(previousVolume.Value);
            if (previous != null) Select(previous);
        }
        previousVolume = null;
        previous = selected = null;
    }

    // Optionale Windows-Schnittstelle. Nur die Multimedia-Rolle ändern, Telefonie bleibt unverändert.
    static bool Select(string id)
    {
        try
        {
            var policy = (IPolicyConfig)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("870AF99C-171D-4F9E-AF0D-E63DF40C2BC9"), true)!)!;
            try { return policy.SetDefaultEndpoint(id, Role.Multimedia) >= 0; }
            finally { Marshal.ReleaseComObject(policy); }
        }
        catch (Exception ex) { Config.Log(ex); return false; }
    }

    [ComImport, Guid("F8679F50-850A-41CF-9C72-430F290290C8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IPolicyConfig
    {
        void GetMixFormat(); void GetDeviceFormat(); void ResetDeviceFormat(); void SetDeviceFormat();
        void GetProcessingPeriod(); void SetProcessingPeriod(); void GetShareMode(); void SetShareMode();
        void GetPropertyValue(); void SetPropertyValue();
        [PreserveSig] int SetDefaultEndpoint([MarshalAs(UnmanagedType.LPWStr)] string id, Role role);
    }
}
