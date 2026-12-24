// SPDX-License-Identifier: GPL-3.0-or-later
// Discord's own Mute button, pressed for the player from the quick menu. Only Discord stops hearing them: the microphone itself,
// and with it the friends' voice chat, is not touched. (Windows' mute for one program would shut the whole microphone.)
// It is pressed the way a screen reader does it: no key is sent, no window comes up, and nothing is set up in Discord.
#nullable enable
using System.Runtime.InteropServices;
using System.Text;
using System.Windows.Automation;

namespace OpenSmash.Launcher
{
    interface IDiscordButton
    {
        /// <summary>null: Discord does not run, or its button is not to be found</summary>
        bool? Muted();
        /// <summary>one press at most; what is so afterwards</summary>
        bool? Set(bool muted);
    }

    sealed class DiscordButton : IDiscordButton
    {
        static readonly string[] Names = { "Discord", "DiscordPTB", "DiscordCanary" };

        public bool? Muted() => Try(b => On(b));
        public bool? Set(bool muted) => Try(b =>
        {
            if (On(b) == muted) return muted;
            ((TogglePattern)b.GetCurrentPattern(TogglePattern.Pattern)).Toggle();
            for (int i = 0; i < 10 && On(b) != muted; i++) Thread.Sleep(50);
            return On(b);
        });

        static bool On(AutomationElement b) => ((TogglePattern)b.GetCurrentPattern(TogglePattern.Pattern)).Current.ToggleState == ToggleState.On;

        static bool? Try(Func<AutomationElement, bool> what)
        {
            try { return Find() is { } b ? what(b) : null; }
            catch (Exception e) when (e is ElementNotAvailableException or InvalidOperationException or COMException or ArgumentException or TimeoutException) { return null; }   // (Discord was closed, or drew its window anew)
        }

        static AutomationElement? Find()
        {
            var condition = new AndCondition(new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button), new PropertyCondition(AutomationElement.IsTogglePatternAvailableProperty, true));
            foreach (nint window in Windows())   // (also when it is closed to the tray)
            {
                var top = AutomationElement.FromHandle(window);
                // Discord's page tells what is on it only once somebody asked: the first answer may be empty
                for (int i = 0; i < 6; i++)
                {
                    var all = top.FindAll(TreeScope.Descendants, condition).Cast<AutomationElement>().ToList();
                    // its two buttons beside the player's name: Mute, then Deafen. By their kind first, that is the same in every language
                    if (all.FirstOrDefault(b => b.Current.ClassName.Contains("audioButton", StringComparison.Ordinal)) is { } first) return first;
                    if (all.Where(b => b.Current.Name is "Mute" or "Unmute").ToList() is { Count: 1 } one) return one[0];
                    if (all.Count > 2) break;
                    Thread.Sleep(250);
                }
            }
            return null;
        }

        static List<nint> Windows()
        {
            var ids = new HashSet<int>();
            foreach (string name in Names) foreach (var p in System.Diagnostics.Process.GetProcessesByName(name)) { ids.Add(p.Id); p.Dispose(); }
            var all = new List<nint>();
            if (ids.Count == 0) return all;
            EnumWindows((w, _) =>
            {
                GetWindowThreadProcessId(w, out int id);
                var kind = new StringBuilder(64);
                if (ids.Contains(id) && GetClassName(w, kind, 64) > 0 && kind.ToString() == "Chrome_WidgetWin_1") all.Add(w);
                return true;
            }, 0);
            return all;
        }

        delegate bool Each(nint window, nint with);
        [DllImport("user32.dll")] static extern bool EnumWindows(Each each, nint with);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(nint window, out int process);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetClassName(nint window, StringBuilder name, int size);
    }

    /// <summary>The switch in the quick menu. Discord answers slowly sometimes, so all of it is beside the game, one thing after the
    /// other. What was muted here is on again when the game is closed; what the player muted in Discord stays theirs.</summary>
    sealed class DiscordSwitch
    {
        readonly IDiscordButton _button;
        readonly string _file;
        readonly object _one = new();
        volatile bool _busy;
        bool? _muted, _wanted;
        public DiscordSwitch(IDiscordButton button, string file) => (_button, _file) = (button, file);

        /// <summary>null: Discord is not there. A press shows at once, and what Discord then says counts</summary>
        public bool? Muted => _wanted ?? _muted;
        bool Ours { get => File.Exists(_file); set { try { if (value) File.WriteAllText(_file, ""); else File.Delete(_file); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { } } }

        /// <summary>asked when the menu opens, and now and then while it is open</summary>
        public void Look() { if (!_busy) Run(() => { if ((_muted = _button.Muted()) == false) Ours = false; }); }
        public void Set(bool muted)
        {
            _wanted = muted;
            Run(() =>
            {
                if (_wanted is not { } to) return;   // (pressed twice meanwhile: the last one was done already)
                bool? was = _button.Muted();
                if (to && was == false) Ours = true;   // (written down first: after a crash it is opened again)
                _muted = was == to ? was : _button.Set(to);
                if (_muted == false) Ours = false;
                if (_wanted == to) _wanted = null;
            });
        }

        /// <summary>the game was closed: only what was muted here is opened. Discord not there: tried again with the next look</summary>
        public Task End() => Ours ? Run(() => { _wanted = null; if (_button.Set(false) == false) { _muted = false; Ours = false; } }) : Task.CompletedTask;

        Task Run(Action what)
        {
            _busy = true;
            return Task.Run(() => { lock (_one) { try { what(); } finally { _busy = false; } } });
        }
    }
}
