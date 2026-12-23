// SPDX-License-Identifier: GPL-3.0-or-later
// Real Windows notifications with buttons, without any package: Windows' own interfaces are called directly (the numbers are
// their methods' places, from windows.ui.notifications.h). When Windows refuses, the caller shows a card of its own.
#nullable enable
using System.Drawing;
using System.Drawing.Imaging;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using OpenSmash.FriendsCore;

namespace OpenSmash.Launcher
{
    static unsafe class Toasts
    {
        public const string App = "OpenSmash.Friends";   // (its name for Windows; restore.ps1 takes it away again)
        const string Key = @"Software\Classes\AppUserModelId\" + App;
        static nint _notifier;
        static bool _no;
        static readonly Dictionary<string, (nint Toast, Activated Handler)> Up = new();

        [DllImport("combase.dll", CharSet = CharSet.Unicode)] static extern int WindowsCreateString(string text, int length, out nint s);
        [DllImport("combase.dll")] static extern int WindowsDeleteString(nint s);
        [DllImport("combase.dll")] static extern char* WindowsGetStringRawBuffer(nint s, out uint length);
        [DllImport("combase.dll")] static extern int RoGetActivationFactory(nint name, in Guid iid, out nint factory);
        [DllImport("combase.dll")] static extern int RoActivateInstance(nint name, out nint o);

        [ComImport, Guid("ab54de2d-97d9-5528-b6ad-105afe156530"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        interface IActivated { [PreserveSig] int Invoke(nint sender, nint args); }

        [ComVisible(true), ClassInterface(ClassInterfaceType.None)]
        sealed class Activated : IActivated
        {
            public Action<string> Act = _ => { };
            public int Invoke(nint sender, nint args)
            {   // (on a thread of Windows')
                string said = "";
                try
                {
                    nint a = Ask(args, new Guid("e3bf92f3-c197-436f-8265-0625824f8dac")), s;
                    try { Ok(((delegate* unmanaged[Stdcall]<nint, nint*, int>)Slot(a, 6))(a, &s)); said = Read(s); WindowsDeleteString(s); }
                    finally { Marshal.Release(a); }
                }
                catch (Exception e) when (e is COMException or InvalidCastException) { }
                Act(said);
                return 0;
            }
        }

        static nint Slot(nint o, int n) => (*(nint**)o)[n];
        static void Ok(int hr) => Marshal.ThrowExceptionForHR(hr);
        static string Read(nint s) { char* c = WindowsGetStringRawBuffer(s, out uint n); return new string(c, 0, (int)n); }
        static nint Ask(nint o, Guid iid) { Ok(Marshal.QueryInterface(o, in iid, out nint i)); return i; }
        static T With<T>(string text, Func<nint, T> what) { Ok(WindowsCreateString(text, text.Length, out nint s)); try { return what(s); } finally { WindowsDeleteString(s); } }
        static nint Factory(string name, string iid) => With(name, n => { Ok(RoGetActivationFactory(n, new Guid(iid), out nint f)); return f; });

        static bool Ready(Icon icon)
        {
            if (_no) return false;
            if (_notifier != 0) return true;
            try
            {
                // Windows shows notifications only of programs it has a name and a picture for (this user only)
                string picture = Path.Combine(FriendsPlace.Folder, "icon.png");
                if (!File.Exists(picture)) { using var big = new Icon(icon, 128, 128); using var b = big.ToBitmap(); b.Save(picture, ImageFormat.Png); }
                using (var k = Registry.CurrentUser.CreateSubKey(Key)) { k.SetValue("DisplayName", "OpenSmash"); k.SetValue("IconUri", picture); }
                nint manager = Factory("Windows.UI.Notifications.ToastNotificationManager", "50ac103f-d235-4598-bbef-98fe4d1a3ad4");
                try { _notifier = With(App, id => { nint n; Ok(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(manager, 7))(manager, id, &n)); return n; }); }
                finally { Marshal.Release(manager); }
                return true;
            }
            catch (Exception e) when (e is COMException or IOException or UnauthorizedAccessException or DllNotFoundException or EntryPointNotFoundException or InvalidCastException or NotSupportedException or ExternalException or ArgumentException) { _no = true; return false; }
        }

        // Windows has no word on a program that never showed one (0x80070490, element not found): it shows them all the same.
        static bool Allowed()
        {
            int setting, said = ((delegate* unmanaged[Stdcall]<nint, int*, int>)Slot(_notifier, 8))(_notifier, &setting);
            return said == unchecked((int)0x80070490) || said >= 0 && setting == 0;
        }

        /// <summary>they are not turned off in Windows</summary>
        public static bool Works(Icon icon)
        {
            return Ready(icon) && Allowed();
        }

        /// <summary>false: Windows does not show it. act gets the pressed button's word ("" or the first word for the notification
        /// itself), on another thread. Not popup: it only waits in the notification center.</summary>
        public static bool Show(Icon icon, string id, string title, string text, (string Label, string Word)[] buttons, string word, bool popup, bool call, Action<string> act)
        {
            if (!Ready(icon)) return false;
            try
            {
                if (!Allowed()) return false;   // (the player turned them off)
                Hide(id);
                static string X(string s) => SecurityElement.Escape(string.Concat(s.Where(c => !char.IsControl(c))));
                string xml = "<toast launch=\"" + X(word) + "\"" + (call ? " scenario=\"incomingCall\"" : "") + "><visual><binding template=\"ToastGeneric\"><text>" + X(title) + "</text><text>" + X(text) + "</text></binding></visual><actions>"
                    + string.Concat(buttons.Select(b => "<action content=\"" + X(b.Label) + "\" arguments=\"" + X(b.Word) + "\"/>")) + "</actions><audio silent=\"true\"/></toast>";
                nint doc = With("Windows.Data.Xml.Dom.XmlDocument", n => { Ok(RoActivateInstance(n, out nint o)); return o; }), io = 0, page = 0, factory = 0, toast = 0;
                try
                {
                    io = Ask(doc, new Guid("6cd0e74e-ee65-4489-9ebf-ca43e87ba637"));
                    With(xml, s => { Ok(((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(io, 6))(io, s)); return 0; });
                    page = Ask(doc, new Guid("f7f3a506-1e87-42d6-bcfb-b8c809fa5494"));
                    factory = Factory("Windows.UI.Notifications.ToastNotification", "04124b20-82c6-4229-b109-fd9ed4662b53");
                    Ok(((delegate* unmanaged[Stdcall]<nint, nint, nint*, int>)Slot(factory, 6))(factory, page, &toast));
                    if (!popup)
                    {
                        nint more = Ask(toast, new Guid("9dfb9fd1-143a-490e-90bf-b9fba7132de7"));
                        try { Ok(((delegate* unmanaged[Stdcall]<nint, byte, int>)Slot(more, 10))(more, 1)); } finally { Marshal.Release(more); }
                    }
                    var handler = new Activated { Act = act };
                    nint h = Marshal.GetComInterfaceForObject(handler, typeof(IActivated));
                    long token;
                    try { Ok(((delegate* unmanaged[Stdcall]<nint, nint, long*, int>)Slot(toast, 11))(toast, h, &token)); } finally { Marshal.Release(h); }
                    Ok(((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(_notifier, 6))(_notifier, toast));
                    Up[id] = (toast, handler);   // (kept: a late press in the notification center still finds it)
                    toast = 0;
                    return true;
                }
                finally { foreach (nint o in new[] { toast, factory, page, io, doc }) if (o != 0) Marshal.Release(o); }
            }
            catch (Exception e) when (e is COMException or InvalidCastException or ArgumentException or UnauthorizedAccessException) { return false; }
        }

        public static void Hide(string id)
        {
            if (!Up.Remove(id, out var t)) return;
            if (_notifier != 0) ((delegate* unmanaged[Stdcall]<nint, nint, int>)Slot(_notifier, 7))(_notifier, t.Toast);
            Marshal.Release(t.Toast);
        }

        public static void End() { foreach (var id in Up.Keys.ToList()) Hide(id); if (_notifier != 0) Marshal.Release(_notifier); _notifier = 0; }
    }
}
