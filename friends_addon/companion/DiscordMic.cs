// SPDX-License-Identifier: GPL-3.0-or-later
// What Discord records on this PC, as Windows sees it: each program has a volume and a mute of its own on each microphone
// (Core Audio: mmdeviceapi.h, audiopolicy.h, audioclient.h). Nothing is recorded or heard here.
#nullable enable
using System.Runtime.InteropServices;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    sealed class DiscordMic : IDiscordMic
    {
        static readonly string[] Names = { "Discord", "DiscordPTB", "DiscordCanary", "DiscordDevelopment", "Vesktop" };
        readonly Func<int, bool> _is;
        public DiscordMic(Func<int, bool>? isDiscord = null) => _is = isDiscord ?? (id =>
        {
            try { using var p = System.Diagnostics.Process.GetProcessById(id); return Names.Contains(p.ProcessName, StringComparer.OrdinalIgnoreCase); }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException) { return false; }
        });

        public IReadOnlyList<DiscordSession> Sessions(out bool whole)
        {
            var all = new List<DiscordSession>();
            bool said = true;
            whole = Each((id, lasting, state, volume) => { if (volume.GetMute(out bool muted) >= 0) all.Add(new(id, lasting, state == 1, muted)); else said = false; });   // (one that does not say is left alone)
            whole &= said;
            return all;
        }

        public bool? Mute(string id, bool on)
        {
            bool set = false, sure = true;
            Each((other, _, _, volume) =>
            {
                if (other != id) return;
                bool did = volume.SetMute(on, Guid.Empty) >= 0;
                set |= did;
                sure &= did && volume.GetMute(out bool now) >= 0 && now == on;
            });
            return !set ? false : sure ? true : null;
        }

        /// <summary>false: something of it did not answer</summary>
        bool Each(Action<string, string, int, ISimpleAudioVolume> with)
        {
            var held = new List<object?>();
            bool whole = true;
            T Hold<T>(T o) { held.Add(o); return o; }
            try
            {
                var devices = Hold((IMMDeviceEnumerator)new MMDeviceEnumerator());
                if (devices.EnumAudioEndpoints(1, 1, out var ends) < 0) return false;   // (microphones that are there)
                Hold(ends).GetCount(out uint n);
                for (uint i = 0; i < n; i++)
                {
                    if (ends.Item(i, out var end) < 0) { whole = false; continue; }
                    if (Hold(end).Activate(typeof(IAudioSessionManager2).GUID, 23, 0, out var o) < 0 || Hold(o) is not IAudioSessionManager2 sessions || sessions.GetSessionEnumerator(out var list) < 0) { whole = false; continue; }
                    Hold(list).GetCount(out int m);
                    for (int k = 0; k < m; k++)
                    {
                        if (list.GetSession(k, out var s) < 0) { whole = false; continue; }
                        if (Hold(s) is not IAudioSessionControl2 session || session.GetProcessId(out uint pid) < 0 || pid == 0 || !_is((int)pid)) continue;
                        if (session.GetSessionInstanceIdentifier(out string id) >= 0 && session.GetSessionIdentifier(out string lasting) >= 0 && session.GetState(out int state) >= 0 && s is ISimpleAudioVolume volume) { if (state != 2) with(id, lasting, state, volume); }
                        else whole = false;
                    }
                }
                return whole;
            }
            catch (Exception e) when (e is COMException or InvalidCastException) { return false; }   // (no sound service, a microphone that was just pulled out)
            finally { foreach (var o in held) if (o != null && Marshal.IsComObject(o)) Marshal.ReleaseComObject(o); }
        }

        [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")] class MMDeviceEnumerator { }
        [ComImport, Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceEnumerator { [PreserveSig] int EnumAudioEndpoints(int flow, int states, out IMMDeviceCollection all); }
        [ComImport, Guid("0BD7A1BE-7A1A-44DB-8397-CC5392387B5E"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDeviceCollection { [PreserveSig] int GetCount(out uint n); [PreserveSig] int Item(uint i, out IMMDevice device); }
        [ComImport, Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IMMDevice { [PreserveSig] int Activate([MarshalAs(UnmanagedType.LPStruct)] Guid iid, int context, nint settings, [MarshalAs(UnmanagedType.IUnknown)] out object o); }
        [ComImport, Guid("77AA99A0-1BD6-484F-8BC7-2C654C9A9B6F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionManager2 { [PreserveSig] int A(); [PreserveSig] int B(); [PreserveSig] int GetSessionEnumerator(out IAudioSessionEnumerator all); }
        [ComImport, Guid("E2F5BB11-0570-40CA-ACDD-3AA01277DEE8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionEnumerator { [PreserveSig] int GetCount(out int n); [PreserveSig] int GetSession(int i, [MarshalAs(UnmanagedType.IUnknown)] out object session); }
        [ComImport, Guid("BFB7FF88-7239-4FC9-8FA2-07C950BE9C6D"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IAudioSessionControl2
        {
            [PreserveSig] int GetState(out int state);
            [PreserveSig] int A(); [PreserveSig] int B(); [PreserveSig] int C(); [PreserveSig] int D(); [PreserveSig] int E(); [PreserveSig] int F(); [PreserveSig] int G(); [PreserveSig] int H();
            [PreserveSig] int GetSessionIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetSessionInstanceIdentifier([MarshalAs(UnmanagedType.LPWStr)] out string id);
            [PreserveSig] int GetProcessId(out uint id);
        }
        [ComImport, Guid("87CE5498-68D6-44E5-9215-6DA47EF883D8"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface ISimpleAudioVolume
        {
            [PreserveSig] int SetMasterVolume(float level, [MarshalAs(UnmanagedType.LPStruct)] Guid context);
            [PreserveSig] int GetMasterVolume(out float level);
            [PreserveSig] int SetMute([MarshalAs(UnmanagedType.Bool)] bool on, [MarshalAs(UnmanagedType.LPStruct)] Guid context);
            [PreserveSig] int GetMute([MarshalAs(UnmanagedType.Bool)] out bool on);
        }
    }
}
