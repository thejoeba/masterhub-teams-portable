// omh-winaudio: reports Windows default speaker volume/mute, mic mute and the new-Teams
// meeting state as JSON lines over TCP (loopback only), for the MasterHUB helpers on this PC.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Windows.Automation;

namespace OmhWinAudio
{
    // ---------------------------------------------------------------- Core Audio interop
    [ComImport, Guid("BCDE0395-E52F-467C-8E3D-C4579291692E")]
    class MMDeviceEnumeratorCom { }

    [Guid("A95664D2-9614-4F35-A746-DE8DB63617E6"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDeviceEnumerator
    {
        void EnumAudioEndpoints(int dataFlow, int stateMask, out IntPtr devices);
        void GetDefaultAudioEndpoint(int dataFlow, int role, out IMMDevice device);
    }

    [Guid("D666063F-1587-4E43-81F1-B948E807363F"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IMMDevice
    {
        void Activate(ref Guid iid, int clsCtx, IntPtr activationParams,
                      [MarshalAs(UnmanagedType.IUnknown)] out object iface);
    }

    [Guid("5CDF2C82-841E-4546-9722-0CF74078229A"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
    interface IAudioEndpointVolume
    {
        void RegisterControlChangeNotify(IntPtr notify);
        void UnregisterControlChangeNotify(IntPtr notify);
        void GetChannelCount(out uint count);
        void SetMasterVolumeLevel(float levelDb, ref Guid ctx);
        void SetMasterVolumeLevelScalar(float level, ref Guid ctx);
        void GetMasterVolumeLevel(out float levelDb);
        void GetMasterVolumeLevelScalar(out float level);
        void SetChannelVolumeLevel(uint ch, float levelDb, ref Guid ctx);
        void SetChannelVolumeLevelScalar(uint ch, float level, ref Guid ctx);
        void GetChannelVolumeLevel(uint ch, out float levelDb);
        void GetChannelVolumeLevelScalar(uint ch, out float level);
        void SetMute([MarshalAs(UnmanagedType.Bool)] bool mute, ref Guid ctx);
        void GetMute([MarshalAs(UnmanagedType.Bool)] out bool mute);
    }

    // ---------------------------------------------------------------- State line
    public class AudioState
    {
        public int? Volume;
        public bool? Muted;
        public bool? MicMuted;
        public bool? TeamsInMeeting;
        public bool? TeamsMuted;
        public bool? TeamsCamera;
        public bool? TeamsHand;
        public string TeamsParticipantsJson; // pre-rendered JSON array, or null
        public string TeamsParticipantsSource; // "pane", "tiles", "kept", or null
        public int? TeamsChatUnread;
        public string TeamsChatsJson;        // pre-rendered JSON array, or null
        public bool? TeamsChatsStale;

        public bool SameAs(AudioState o)
        {
            return o != null && Volume == o.Volume && Muted == o.Muted && MicMuted == o.MicMuted &&
                   TeamsInMeeting == o.TeamsInMeeting && TeamsMuted == o.TeamsMuted && TeamsCamera == o.TeamsCamera && TeamsHand == o.TeamsHand &&
                   TeamsParticipantsJson == o.TeamsParticipantsJson && TeamsParticipantsSource == o.TeamsParticipantsSource && TeamsChatUnread == o.TeamsChatUnread &&
                   TeamsChatsJson == o.TeamsChatsJson && TeamsChatsStale == o.TeamsChatsStale;
        }

        static string B(bool? b) { return b.HasValue ? (b.Value ? "true" : "false") : "null"; }

        public string ToJson()
        {
            long t = DateTimeOffset.UtcNow.ToUnixTimeSeconds();
            return "{\"volume\":" + (Volume.HasValue ? Volume.Value.ToString() : "null") +
                   ",\"muted\":" + B(Muted) +
                   ",\"mic_muted\":" + B(MicMuted) +
                   ",\"teams_in_meeting\":" + B(TeamsInMeeting) +
                   ",\"teams_muted\":" + B(TeamsMuted) +
                   ",\"teams_camera\":" + B(TeamsCamera) +
                   ",\"teams_hand\":" + B(TeamsHand) +
                   ",\"teams_participants\":" + (TeamsParticipantsJson ?? "null") +
                   ",\"teams_participants_source\":" + (TeamsParticipantsSource == null ? "null" : "\"" + TeamsParticipantsSource + "\"") +
                   (TeamsInMeeting == true ? ",\"teams_reactions\":" + TeamsUia.ReactionsJson : "") +
                   ",\"teams_chat_unread\":" + (TeamsChatUnread.HasValue ? TeamsChatUnread.Value.ToString() : "null") +
                   ",\"teams_chats\":" + (TeamsChatsJson ?? "null") +
                   ",\"teams_chats_stale\":" + B(TeamsChatsStale) +
                   ",\"t\":" + t + "}";
        }
    }

    // ---------------------------------------------------------------- Windows audio endpoints
    public static class Audio
    {
        const int eRender = 0, eCapture = 1, eMultimedia = 1, CLSCTX_ALL = 23;
        static readonly Guid IID_IAudioEndpointVolume = new Guid("5CDF2C82-841E-4546-9722-0CF74078229A");

        // Reads the current default endpoints every call, so a headset switch is picked up.
        public static AudioState Read()
        {
            var s = new AudioState();
            IMMDeviceEnumerator en = null;
            try
            {
                en = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
                ReadEndpoint(en, eRender, s, true);
                ReadEndpoint(en, eCapture, s, false);
            }
            catch { }
            finally { if (en != null) Marshal.ReleaseComObject(en); }
            return s;
        }

        // Sets the mute flag on the CURRENT default capture endpoint.
        // value null = toggle. Returns the new flag, or null if it failed.
        public static bool? SetMicMute(bool? value)
        {
            IMMDeviceEnumerator en = null;
            IMMDevice dev = null;
            object o = null;
            try
            {
                en = (IMMDeviceEnumerator)(new MMDeviceEnumeratorCom());
                en.GetDefaultAudioEndpoint(eCapture, eMultimedia, out dev);
                Guid iid = IID_IAudioEndpointVolume;
                dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out o);
                var vol = (IAudioEndpointVolume)o;
                bool cur;
                vol.GetMute(out cur);
                bool target = value.HasValue ? value.Value : !cur;
                Guid ctx = Guid.Empty;
                vol.SetMute(target, ref ctx);
                return target;
            }
            catch { return null; }
            finally
            {
                if (o != null) Marshal.ReleaseComObject(o);
                if (dev != null) Marshal.ReleaseComObject(dev);
                if (en != null) Marshal.ReleaseComObject(en);
            }
        }

        static void ReadEndpoint(IMMDeviceEnumerator en, int flow, AudioState s, bool render)
        {
            IMMDevice dev = null;
            object o = null;
            try
            {
                en.GetDefaultAudioEndpoint(flow, eMultimedia, out dev);
                Guid iid = IID_IAudioEndpointVolume;
                dev.Activate(ref iid, CLSCTX_ALL, IntPtr.Zero, out o);
                var vol = (IAudioEndpointVolume)o;
                bool mute;
                vol.GetMute(out mute);
                if (render)
                {
                    float lvl;
                    vol.GetMasterVolumeLevelScalar(out lvl);
                    s.Volume = (int)Math.Round(lvl * 100.0);
                    s.Muted = mute;
                }
                else
                {
                    s.MicMuted = mute;
                }
            }
            catch { /* no device / unreadable: leave fields null */ }
            finally
            {
                if (o != null) Marshal.ReleaseComObject(o);
                if (dev != null) Marshal.ReleaseComObject(dev);
            }
        }
    }

    // ---------------------------------------------------------------- Window helpers
    public static class Win
    {
        delegate bool EnumProc(IntPtr h, IntPtr l);
        [DllImport("user32.dll")] static extern bool EnumWindows(EnumProc f, IntPtr l);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetWindowText(IntPtr h, StringBuilder s, int n);
        [DllImport("user32.dll")] static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] static extern bool IsIconic(IntPtr h);
        [DllImport("user32.dll")] static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll")] static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("kernel32.dll")] static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);

        [StructLayout(LayoutKind.Sequential)] struct POINT { public int X, Y; }
        [DllImport("user32.dll")] static extern bool GetCursorPos(out POINT p);
        [DllImport("user32.dll")] static extern bool SetCursorPos(int x, int y);
        public static void GetCursor(out int x, out int y) { POINT p; GetCursorPos(out p); x = p.X; y = p.Y; }
        public static void SetCursor(int x, int y) { SetCursorPos(x, y); }
        [DllImport("user32.dll")] static extern void mouse_event(uint f, int dx, int dy, uint d, UIntPtr e);
        public static void ClickAt(int x, int y)
        {
            SetCursorPos(x, y); Thread.Sleep(150);
            mouse_event(2, 0, 0, 0, UIntPtr.Zero); mouse_event(4, 0, 0, 0, UIntPtr.Zero); // left down/up
        }
        public static void Key(byte vk) { keybd_event(vk, 0, 0, UIntPtr.Zero); keybd_event(vk, 0, 2, UIntPtr.Zero); }
        public static bool IsForeground(IntPtr h) { return GetForegroundWindow() == h; }

        public static string Title(IntPtr h)
        {
            var sb = new StringBuilder(512); GetWindowText(h, sb, 512); return sb.ToString();
        }

        // Visible top-level windows of the new Teams (ms-teams) process.
        public static List<IntPtr> TeamsWindows()
        {
            var list = new List<IntPtr>();
            var pids = new HashSet<uint>();
            foreach (var p in System.Diagnostics.Process.GetProcessesByName("ms-teams")) { pids.Add((uint)p.Id); p.Dispose(); }
            if (pids.Count == 0) return null; // Teams not running
            EnumWindows((h, l) =>
            {
                uint pid; GetWindowThreadProcessId(h, out pid);
                if (pids.Contains(pid) && IsWindowVisible(h) && Title(h).EndsWith("Microsoft Teams")) list.Add(h);
                return true;
            }, IntPtr.Zero);
            return list;
        }

        public static string BringToFront(IntPtr target)
        {
            string which = "'" + Title(target) + "'";
            if (GetForegroundWindow() == target) return "OK (already foreground): " + which;
            if (IsIconic(target)) ShowWindow(target, 9 /* SW_RESTORE */); else ShowWindow(target, 5 /* SW_SHOW */);

            // 1) Attach to the foreground thread so the focus change is allowed.
            uint fgPid;
            uint fgThread = GetWindowThreadProcessId(GetForegroundWindow(), out fgPid);
            uint me = GetCurrentThreadId();
            bool attached = fgThread != 0 && fgThread != me && AttachThreadInput(me, fgThread, true);
            try { BringWindowToTop(target); SetForegroundWindow(target); }
            finally { if (attached) AttachThreadInput(me, fgThread, false); }
            if (GetForegroundWindow() == target) return "OK (attach-thread-input): " + which;

            // 2) Fallback: a synthetic Alt press lifts the foreground lock.
            keybd_event(0x12, 0, 0, UIntPtr.Zero);
            SetForegroundWindow(target);
            keybd_event(0x12, 0, 2, UIntPtr.Zero);
            if (GetForegroundWindow() == target) return "OK (alt-key): " + which;

            return "FAILED: Windows refused foreground change for " + which;
        }
    }

    // ---------------------------------------------------------------- Teams via UI Automation
    // Reads the new-Teams meeting window the way the Linux side reads Teams' DOM:
    // Leave button present = in meeting; mic button "Unmute..." = muted; camera "Turn camera off" = camera on.
    // Runs on its own thread; UIA calls never happen on the audio/client loop.
    public static class TeamsUia
    {
        class ButtonSpec
        {
            public string Which, Id; public string[] NamePrefixes;
            public ButtonSpec(string which, string id, params string[] names) { Which = which; Id = id; NamePrefixes = names; }
        }

        static readonly ButtonSpec Hangup = new ButtonSpec("leave", "hangup-button", "Leave", "Hang up", "End call");
        static readonly ButtonSpec Mic = new ButtonSpec("mic", "microphone-button", "Mute", "Unmute");
        static readonly ButtonSpec CamBtn = new ButtonSpec("camera", "video-button", "Turn camera", "Turn video", "Start video", "Stop video");

        static readonly object gate = new object();
        static bool? inMeeting, muted, camera, hand;
        static IntPtr meetingHwnd = IntPtr.Zero;
        static int version;
        static Action<string> log;
        static readonly ConcurrentQueue<string> commands = new ConcurrentQueue<string>();
        static readonly AutoResetEvent wake = new AutoResetEvent(false);
        static readonly HashSet<string> missingLogged = new HashSet<string>();

        static string participantsJson;        // JSON array of names, or null when unknown
        static string participantsSource;      // where that list came from: "pane", "tiles", "kept"
        static string selfName;

        public static string ParticipantsJson { get { lock (gate) return participantsJson; } }
        public static string ParticipantsSource { get { lock (gate) return participantsSource; } }

        static string JsonStr(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char ch in s)
            {
                if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
                else if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                else sb.Append(ch);
            }
            return sb.Append('"').ToString();
        }

        static readonly Regex SectionRx = new Regex(",\\s*\\d+\\s*\\S*\\s*$"); // "In this meeting, 1 total"

        // Reads names from the "In this meeting" section of the People pane; null if the pane isn't
        // open. It is never opened for this (only teams_kick opens it): the user opens it when they want.
        static List<string> ReadParticipants(AutomationElement w)
        {
            AutomationElement tree = w.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Tree),
                new PropertyCondition(AutomationElement.NameProperty, "Attendees")));
            if (tree == null) return null;

            var names = new List<string>();
            bool inMeetingSection = false, sawSection = false;
            foreach (AutomationElement item in tree.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem)))
            {
                string n = item.Current.Name ?? "";
                AutomationElement g = item.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group));
                string gid = g != null ? (g.Current.AutomationId ?? "") : "";
                bool isHeader = gid.StartsWith("roster-title-section") || (!gid.StartsWith("calling-roster-item") && SectionRx.IsMatch(n));
                if (isHeader)
                {
                    // "In this meeting" (or, localized, the first section) holds the people in the call.
                    inMeetingSection = n.StartsWith("In this meeting", StringComparison.OrdinalIgnoreCase) || (!sawSection && !n.StartsWith("Suggestions", StringComparison.OrdinalIgnoreCase));
                    sawSection = true;
                    continue;
                }
                if (!inMeetingSection) continue;
                int comma = n.IndexOf(',');
                string name = (comma > 0 ? n.Substring(0, comma) : n).Trim();
                if (name.Length == 0) continue;
                if (selfName != null && string.Equals(name, selfName, StringComparison.OrdinalIgnoreCase)) continue;
                names.Add(name);
            }
            if (!sawSection) { Missing("participants section", true); return null; }
            Missing("participants section", false);
            return names;
        }

        // Video-stage tiles: each other participant is a MenuItem named "<Name>, video is on, ...,
        // Context menu is available" (gallery, side gallery and the presenter's stage tile); the user's own
        // tile is an Image "Myself video, <Name>, ...". complete is false when the list may be partial:
        // a screen share ("Shared content view": stage plus a side gallery) or an overflow "+N" tile.
        static AutomationElement cStage; // the group that holds the tiles, cached like the mic button
        static readonly Regex OverflowRx = new Regex("^\\+\\s*\\d+|more participants|^View all", RegexOptions.IgnoreCase);
        static readonly Condition MenuItemCond = new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem);

        static List<string> TileNames(AutomationElementCollection items)
        {
            var names = new List<string>();
            foreach (AutomationElement item in items)
            {
                string n = item.Current.Name ?? "";
                if (n.IndexOf("Context menu", StringComparison.OrdinalIgnoreCase) < 0) continue;
                int comma = n.IndexOf(',');
                string name = (comma > 0 ? n.Substring(0, comma) : n).Trim();
                if (name.Length == 0 || (selfName != null && string.Equals(name, selfName, StringComparison.OrdinalIgnoreCase))) continue;
                if (!names.Contains(name)) names.Add(name);
            }
            return names;
        }

        static List<string> ReadTiles(AutomationElement w, out bool complete)
        {
            complete = false;
            List<string> names = null;
            if (cStage != null)
            {
                try { names = TileNames(cStage.FindAll(TreeScope.Descendants, MenuItemCond)); }
                catch { cStage = null; }
                if (names != null && names.Count == 0) { cStage = null; names = null; }
            }
            if (cStage == null)
            {
                AutomationElementCollection items = w.FindAll(TreeScope.Descendants, MenuItemCond);
                names = TileNames(items);
                if (names.Count == 0) return null;
                // tile MenuItem -> its Menu -> the layout group holding every tile
                foreach (AutomationElement item in items)
                {
                    if ((item.Current.Name ?? "").IndexOf("Context menu", StringComparison.OrdinalIgnoreCase) < 0) continue;
                    AutomationElement menu = TreeWalker.ControlViewWalker.GetParent(item);
                    cStage = menu == null ? null : TreeWalker.ControlViewWalker.GetParent(menu);
                    break;
                }
                if (cStage == null) return names;
            }
            bool share = string.Equals(cStage.Current.Name, "Shared content view", StringComparison.OrdinalIgnoreCase);
            bool overflow = false;
            foreach (AutomationElement e in cStage.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
                if (OverflowRx.IsMatch(e.Current.Name ?? "")) { overflow = true; break; }
            if (!overflow)
                foreach (AutomationElement e in cStage.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Text)))
                    if (OverflowRx.IsMatch(e.Current.Name ?? "")) { overflow = true; break; }
            complete = !share && !overflow;
            return names;
        }

        // The participant list per meeting window, kept while the pane is closed so a held call and
        // the active call never mix. Pane open: authoritative. Pane closed: tiles when they show
        // everyone, else the kept list plus any tile names (nobody dropped). Cleared when the window goes.
        static readonly Dictionary<IntPtr, List<string>> kept = new Dictionary<IntPtr, List<string>>();

        static void ForgetClosed(List<IntPtr> wins)
        {
            foreach (IntPtr h in new List<IntPtr>(kept.Keys)) if (!wins.Contains(h)) kept.Remove(h);
        }

        static string ToJsonList(List<string> names)
        {
            var sorted = new List<string>(names);
            sorted.Sort(StringComparer.OrdinalIgnoreCase);
            var parts = new List<string>();
            foreach (string s in sorted) parts.Add(JsonStr(s));
            return "[" + string.Join(",", parts) + "]";
        }

        static string UpdateParticipants(AutomationElement w, IntPtr hwnd, out string source)
        {
            source = null;
            List<string> pane = ReadParticipants(w);
            if (pane != null) { kept[hwnd] = pane; source = "pane"; return ToJsonList(pane); }
            bool complete;
            List<string> tiles = null;
            try { tiles = ReadTiles(w, out complete); } catch { cStage = null; complete = false; }
            List<string> had;
            kept.TryGetValue(hwnd, out had);
            if (tiles != null && complete) { kept[hwnd] = tiles; source = "tiles"; return ToJsonList(tiles); }
            if (tiles != null)
            {
                var merged = had != null ? new List<string>(had) : new List<string>();
                foreach (string n in tiles) if (!merged.Exists(m => string.Equals(m, n, StringComparison.OrdinalIgnoreCase))) merged.Add(n);
                kept[hwnd] = merged;
                source = "kept";
                return ToJsonList(merged);
            }
            if (had != null) { source = "kept"; return ToJsonList(had); }
            return null;
        }

        public static int Version { get { lock (gate) return version; } }
        public static bool? InMeeting { get { lock (gate) return inMeeting; } }
        public static bool? Muted { get { lock (gate) return muted; } }
        public static bool? Camera { get { lock (gate) return camera; } }
        public static bool? Hand { get { lock (gate) return hand; } }

        static string S(bool? b) { return b.HasValue ? b.Value.ToString() : "null"; }

        static void Set(bool? meet, bool? mute, bool? cam, bool? hnd, string people, IntPtr hwnd) { Set(meet, mute, cam, hnd, people, null, hwnd); }

        static void Set(bool? meet, bool? mute, bool? cam, bool? hnd, string people, string source, IntPtr hwnd)
        {
            lock (gate)
            {
                meetingHwnd = hwnd;
                if (source != participantsSource) { log("teams-uia: participants source " + (participantsSource ?? "null") + "->" + (source ?? "null")); participantsSource = source; version++; }
                if (meet == inMeeting && mute == muted && cam == camera && hnd == hand && people == participantsJson) return;
                log("teams-uia: in_meeting " + S(inMeeting) + "->" + S(meet) + ", muted " + S(muted) + "->" + S(mute) +
                    ", camera " + S(camera) + "->" + S(cam) + ", hand " + S(hand) + "->" + S(hnd) + ", participants " + (participantsJson ?? "null") + "->" + (people ?? "null"));
                inMeeting = meet; muted = mute; camera = cam; hand = hnd; participantsJson = people; version++;
            }
        }

        // Queue a command for the UIA thread; returns immediately.
        public static void Enqueue(string cmd) { commands.Enqueue(cmd); wake.Set(); }

        public static void Start(Action<string> logger)
        {
            log = logger;
            var t = new Thread(Loop);
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        static void Missing(string which, bool missing)
        {
            lock (missingLogged)
            {
                if (missing && missingLogged.Add(which)) log("teams-uia: button not found: " + which);
                if (!missing && missingLogged.Remove(which)) log("teams-uia: button found again: " + which);
            }
        }

        static AutomationElement Find(AutomationElement win, ButtonSpec spec)
        {
            var byId = new AndCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty, spec.Id),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            AutomationElement e = win.FindFirst(TreeScope.Descendants, byId);
            if (e != null) return e;
            // Fallback: any button whose localized name starts with one of the known prefixes.
            var buttons = win.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            foreach (AutomationElement b in buttons)
            {
                string n = b.Current.Name ?? "";
                foreach (string p in spec.NamePrefixes)
                    if (n.StartsWith(p, StringComparison.OrdinalIgnoreCase)) return b;
            }
            return null;
        }

        static bool? MicMutedFrom(AutomationElement b)
        {
            if (b == null) return null;
            string n = b.Current.Name ?? "";
            if (n.StartsWith("Unmute", StringComparison.OrdinalIgnoreCase)) return true;
            if (n.StartsWith("Mute", StringComparison.OrdinalIgnoreCase)) return false;
            object p;
            if (b.TryGetCurrentPattern(TogglePattern.Pattern, out p))
                return ((TogglePattern)p).Current.ToggleState == ToggleState.On; // pressed = muted
            return null;
        }

        static bool? CameraOnFrom(AutomationElement b)
        {
            if (b == null) return null;
            string n = (b.Current.Name ?? "").ToLowerInvariant();
            if (n.Contains("off") || n.StartsWith("stop")) return true;   // "Turn camera off" -> camera is on
            if (n.Contains(" on") || n.StartsWith("start")) return false; // "Turn camera on"  -> camera is off
            return null;
        }

        static bool Press(AutomationElement b)
        {
            object p;
            if (b.TryGetCurrentPattern(InvokePattern.Pattern, out p)) { ((InvokePattern)p).Invoke(); return true; }
            if (b.TryGetCurrentPattern(TogglePattern.Pattern, out p)) { ((TogglePattern)p).Toggle(); return true; }
            return false;
        }

        static AutomationElement FindId(AutomationElement root, string id)
        {
            return root.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
        }

        static AutomationElement FindName(AutomationElement root, ControlType type, string prefix)
        {
            foreach (AutomationElement e in root.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, type)))
                if ((e.Current.Name ?? "").StartsWith(prefix, StringComparison.OrdinalIgnoreCase)) return e;
            return null;
        }

        static AutomationElement WaitFor(Func<AutomationElement> f, int ms)
        {
            var sw = System.Diagnostics.Stopwatch.StartNew();
            while (true)
            {
                AutomationElement e = null;
                try { e = f(); } catch { }
                if (e != null || sw.ElapsedMilliseconds > ms) return e;
                Thread.Sleep(100);
            }
        }

        // Hand state: the React button's tooltip says "Your hand is raised" / "Your hand is not raised".
        // Fallback: the user's own People-pane entry contains "Hand raised".
        static bool? HandFrom(AutomationElement w)
        {
            foreach (AutomationElement t in w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.ToolTip)))
            {
                string n = t.Current.Name ?? "";
                if (n.IndexOf("hand is not raised", StringComparison.OrdinalIgnoreCase) >= 0) return false;
                if (n.IndexOf("hand is raised", StringComparison.OrdinalIgnoreCase) >= 0) return true;
            }
            if (selfName != null)
            {
                foreach (AutomationElement i in w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem)))
                {
                    string n = i.Current.Name ?? "";
                    if (n.StartsWith(selfName + ",", StringComparison.OrdinalIgnoreCase))
                        return n.IndexOf("Hand raised", StringComparison.OrdinalIgnoreCase) >= 0;
                }
            }
            return null;
        }

        // Raise/lower hand lives in the React menu: open it, press raisehands-button, close it again.
        static string ToggleHand(AutomationElement w)
        {
            AutomationElement react = FindId(w, "reaction-menu-button") ?? FindName(w, ControlType.Button, "React");
            if (react == null) { Missing("react", true); return "FAILED: button not found: react"; }
            object p;
            if (!react.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p)) return "FAILED: React has no ExpandCollapse pattern";
            var ec = (ExpandCollapsePattern)p;
            ec.Expand();
            AutomationElement hand = WaitFor(() => FindId(w, "raisehands-button") ?? FindName(w, ControlType.Button, "Raise") ?? FindName(w, ControlType.Button, "Lower"), 1500);
            if (hand == null) { try { ec.Collapse(); } catch { } Missing("raise hand", true); return "FAILED: button not found: raise hand"; }
            string n = hand.Current.Name;
            bool ok = Press(hand);
            Thread.Sleep(300);
            try { if (FindId(w, "raisehands-button") != null) ec.Collapse(); } catch { }
            return ok ? "pressed '" + n + "'" : "FAILED: raise hand has no Invoke pattern";
        }

        // The React menu's reactions, in Teams' order (the build of 2026-12): Teams creates these buttons
        // only while the menu is open, so status lines carry this fixed list rather than reading the menu.
        static readonly string[] ReactionNames = { "Like", "Love", "Applause", "Laugh", "Surprised" };
        public static readonly string ReactionsJson = "[\"" + string.Join("\",\"", ReactionNames) + "\"]";

        // Sends one reaction: open the React menu (UIA Expand: no focus or pointer change), press the
        // reaction button whose name matches (case-insensitive; Raise/Lower hand excluded), and make sure
        // the menu is closed again. No match: nothing is pressed. dryRun finds the button without pressing.
        static string React(AutomationElement w, string reaction, bool dryRun)
        {
            reaction = (reaction ?? "").Trim();
            if (reaction.Length == 0) return "FAILED: empty reaction";
            AutomationElement react = FindId(w, "reaction-menu-button") ?? FindName(w, ControlType.Button, "React");
            if (react == null) { Missing("react", true); return "FAILED: button not found: react"; }
            object p;
            if (!react.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p)) return "FAILED: React has no ExpandCollapse pattern";
            var ec = (ExpandCollapsePattern)p;
            Func<List<AutomationElement>> buttons = () =>
            {
                var list = new List<AutomationElement>();
                AutomationElement like = FindId(w, "like-button");
                AutomationElement bar = like == null ? null : TreeWalker.ControlViewWalker.GetParent(like);
                if (bar == null) return list;
                foreach (AutomationElement b in bar.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
                {
                    string id = b.Current.AutomationId ?? "";
                    if (id == "raisehands-button" || id == "reaction-menu-button") continue;
                    list.Add(b);
                }
                return list;
            };
            string result;
            try
            {
                ec.Expand();
                List<AutomationElement> found = null;
                WaitFor(() => { found = buttons(); return found.Count > 0 ? found[0] : null; }, 1500);
                if (found == null || found.Count == 0) { Missing("reactions", true); return result = "FAILED: reaction buttons not found"; }
                var names = new List<string>();
                AutomationElement match = null;
                foreach (AutomationElement b in found)
                {
                    string n = b.Current.Name ?? "";
                    names.Add(n);
                    if (match == null && string.Equals(n, reaction, StringComparison.OrdinalIgnoreCase)) match = b;
                }
                if (match == null) return result = "FAILED: no reaction named '" + reaction + "' (menu has " + string.Join(", ", names) + ")";
                if (dryRun) return result = "dry run: found '" + match.Current.Name + "' (menu has " + string.Join(", ", names) + ")";
                result = Press(match) ? "pressed '" + match.Current.Name + "'" : "FAILED: reaction has no Invoke pattern";
                Thread.Sleep(300);
                return result;
            }
            finally
            {
                try { if (ec.Current.ExpandCollapseState != ExpandCollapseState.Collapsed) ec.Collapse(); } catch { }
            }
        }

        // Removes one participant: People pane -> participant -> More options -> Remove from meeting.
        // Acts only on exactly one name match in the "In this meeting" section. dryRun stops before Remove.
        static string Kick(AutomationElement w, string name, bool dryRun)
        {
            name = (name ?? "").Trim();
            if (name.Length == 0) return "FAILED: empty name";
            if (selfName != null && string.Equals(name, selfName, StringComparison.OrdinalIgnoreCase)) return "FAILED: refusing to remove yourself";

            AutomationElement tree = FindName(w, ControlType.Tree, "Attendees");
            if (tree == null)
            {
                AutomationElement rb = FindId(w, "roster-button");
                object rp;
                if (rb != null && rb.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out rp)) ((ExpandCollapsePattern)rp).Expand();
                tree = WaitFor(() => FindName(w, ControlType.Tree, "Attendees"), 2000);
            }
            if (tree == null) { Missing("people", true); return "FAILED: People pane not available"; }

            var matches = new List<AutomationElement>();
            bool inMeetingSection = false, sawSection = false;
            foreach (AutomationElement item in tree.FindAll(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem)))
            {
                string n = item.Current.Name ?? "";
                AutomationElement g = item.FindFirst(TreeScope.Children, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Group));
                string gid = g != null ? (g.Current.AutomationId ?? "") : "";
                if (gid.StartsWith("roster-title-section") || (!gid.StartsWith("calling-roster-item") && SectionRx.IsMatch(n)))
                {
                    inMeetingSection = n.StartsWith("In this meeting", StringComparison.OrdinalIgnoreCase) || (!sawSection && !n.StartsWith("Suggestions", StringComparison.OrdinalIgnoreCase));
                    sawSection = true;
                    continue;
                }
                int comma = n.IndexOf(',');
                string pn = (comma > 0 ? n.Substring(0, comma) : n).Trim();
                if (inMeetingSection && string.Equals(pn, name, StringComparison.OrdinalIgnoreCase)) matches.Add(item);
            }
            if (matches.Count != 1) return "FAILED: " + matches.Count + " participants match '" + name + "' (need exactly 1)";
            AutomationElement person = matches[0];

            // The per-person "More options" button only exists while the mouse is over the row, and
            // Teams ignores a UIA Expand on it, so: bring the meeting to the front, hover the row, click
            // the button (opens the menu only), then press or Escape. The pointer is put back afterwards.
            IntPtr hwnd = new IntPtr(w.Current.NativeWindowHandle);
            string front = Win.BringToFront(hwnd);
            if (!front.StartsWith("OK")) return "FAILED: could not bring meeting to front (" + front + ")";

            int cx, cy;
            Win.GetCursor(out cx, out cy);
            try
            {
                System.Windows.Rect rc = person.Current.BoundingRectangle;
                if (rc.IsEmpty) return "FAILED: participant row has no screen position (scrolled out of view?)";
                Win.SetCursor((int)(rc.X + rc.Width * 0.5), (int)(rc.Y + rc.Height / 2));
                Thread.Sleep(300);
                Win.SetCursor((int)(rc.X + rc.Width * 0.6), (int)(rc.Y + rc.Height / 2));
                AutomationElement more = WaitFor(() => FindName(person, ControlType.Button, "More options") ?? FindName(person, ControlType.Button, "More"), 1500);
                if (more == null) { Missing("participant more options", true); return "FAILED: button not found: participant more options"; }
                Missing("participant more options", false);

                System.Windows.Rect b = more.Current.BoundingRectangle;
                if (b.IsEmpty || !rc.Contains(b)) return "FAILED: participant More options is outside the row; not clicking";
                if (!Win.IsForeground(hwnd)) return "FAILED: meeting window lost focus; not clicking";
                log("teams-uia: kick step: opening More options for '" + name + "'");
                Win.ClickAt((int)(b.X + b.Width / 2), (int)(b.Y + b.Height / 2));

                AutomationElement remove = WaitFor(() =>
                {
                    foreach (AutomationElement mi in w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.MenuItem)))
                    {
                        string mn = mi.Current.Name ?? "";
                        if (mn.Equals("Remove from meeting", StringComparison.OrdinalIgnoreCase) || mn.Equals("Remove participant", StringComparison.OrdinalIgnoreCase)) return mi;
                    }
                    return null;
                }, 2000);
                if (remove == null)
                {
                    if (Win.IsForeground(hwnd)) Win.Key(0x1B); // close whatever menu opened
                    Missing("remove from meeting", true);
                    return "FAILED: menu item not found: remove from meeting";
                }
                Missing("remove from meeting", false);
                string rn = remove.Current.Name;
                if (dryRun)
                {
                    if (Win.IsForeground(hwnd)) Win.Key(0x1B);
                    Thread.Sleep(400);
                    bool stillOpen = FindName(w, ControlType.MenuItem, rn) != null;
                    return "DRY RUN: found '" + rn + "' for '" + name + "', not clicked; menu " + (stillOpen ? "STILL OPEN" : "closed");
                }

                // Click the menu item like the menu button (UIA Invoke on Teams menu items can throw).
                System.Windows.Rect r = remove.Current.BoundingRectangle;
                if (r.IsEmpty) return "FAILED: '" + rn + "' has no screen position";
                if (!Win.IsForeground(hwnd)) return "FAILED: meeting window lost focus before clicking '" + rn + "'";
                log("teams-uia: kick step: clicking '" + rn + "' for '" + name + "'");
                Win.ClickAt((int)(r.X + r.Width / 2), (int)(r.Y + r.Height / 2));

                // Teams may ask to confirm; press its Remove button if that dialog appears.
                AutomationElement confirm = WaitFor(() =>
                {
                    foreach (AutomationElement cb in w.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)))
                        if (string.Equals(cb.Current.Name, "Remove", StringComparison.OrdinalIgnoreCase)) return cb;
                    return null;
                }, 1500);
                if (confirm != null)
                {
                    log("teams-uia: kick step: confirmation dialog found, pressing Remove");
                    System.Windows.Rect cr = confirm.Current.BoundingRectangle;
                    bool pressed = false;
                    try { pressed = Press(confirm); } catch (Exception e) { log("teams-uia: kick step: confirm Invoke failed (" + e.Message + "), clicking"); }
                    if (!pressed && !cr.IsEmpty && Win.IsForeground(hwnd)) Win.ClickAt((int)(cr.X + cr.Width / 2), (int)(cr.Y + cr.Height / 2));
                }
                // Verify: the person should leave the "In this meeting" list.
                // Only the "In this meeting" section counts: a removed person often reappears under Suggestions.
                bool gone = WaitFor(() =>
                {
                    List<string> listed = ReadParticipants(w);
                    if (listed == null) return null;
                    return listed.Exists(x => string.Equals(x, name, StringComparison.OrdinalIgnoreCase)) ? null : w;
                }, 8000) != null;
                return gone ? "removed '" + name + "'" + (confirm != null ? " (confirmed dialog)" : "") : "clicked Remove but '" + name + "' is still listed after 4 s" + (confirm != null ? " (dialog was confirmed)" : " (no dialog seen)");
            }
            finally { Win.SetCursor(cx, cy); }
        }

        static int meetingScans;
        static readonly string[] MainSections = { "Chat |", "Teams and Channels |", "Teams |", "Activity |", "Calendar |", "Calls |",
                                                  "OneDrive |", "Files |", "Apps |", "Copilot |", "Community |", "Communities |", "Search |", "Settings |" };
        static bool IsMainTitle(string t)
        {
            foreach (string s in MainSections) if (t.StartsWith(s, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        // Finds the window that actually has the Leave button. Checks the last known one first.
        // A call on hold (another call was taken) keeps its Leave button, but shows a Resume button
        // (resume-button) and an "On hold" label, and disables mic, camera, React and People.
        static bool IsHeld(AutomationElement w)
        {
            return w.FindFirst(TreeScope.Descendants, new AndCondition(
                new PropertyCondition(AutomationElement.AutomationIdProperty, "resume-button"),
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button))) != null;
        }

        // The meeting window to report and command: the active call, never one on hold while an active
        // one is open. Every candidate is checked (the last one found is tried first among equals); with
        // only held calls open, the held one is returned and held says so.
        static AutomationElement FindMeetingWindow(List<IntPtr> wins, out IntPtr hwnd) { bool held; return FindMeetingWindow(wins, out hwnd, out held); }

        static AutomationElement FindMeetingWindow(List<IntPtr> wins, out IntPtr hwnd, out bool held)
        {
            IntPtr last; lock (gate) last = meetingHwnd;
            if (last != IntPtr.Zero && wins.Contains(last)) { wins.Remove(last); wins.Insert(0, last); }
            bool scanMain = (++meetingScans % 10) == 0; // the main window is searched only every ~5 s
            AutomationElement heldWin = null; IntPtr heldHwnd = IntPtr.Zero;
            foreach (IntPtr h in wins)
            {
                // New Teams opens meetings in their own window; searching the big main window is costly.
                if (h != last && !scanMain && IsMainTitle(Win.Title(h))) continue;
                try
                {
                    AutomationElement w = AutomationElement.FromHandle(h);
                    var leave = w.FindFirst(TreeScope.Descendants, new AndCondition(
                        new PropertyCondition(AutomationElement.AutomationIdProperty, Hangup.Id),
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button)));
                    // Cheap fallback (exact localized names, matched inside UIA) instead of scanning every button.
                    if (leave == null)
                        leave = w.FindFirst(TreeScope.Descendants, new AndCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                            new OrCondition(
                                new PropertyCondition(AutomationElement.NameProperty, "Leave"),
                                new PropertyCondition(AutomationElement.NameProperty, "Hang up"),
                                new PropertyCondition(AutomationElement.NameProperty, "End call"))));
                    if (leave == null) continue;
                    if (!IsHeld(w)) { hwnd = h; held = false; return w; }
                    if (heldWin == null) { heldWin = w; heldHwnd = h; }
                }
                catch { }
            }
            hwnd = heldHwnd; held = heldWin != null;
            return heldWin;
        }

        // Elements cached between polls; re-found when the window changes or an element goes stale.
        static IntPtr cHwnd = IntPtr.Zero;
        static AutomationElement cWin, cLeave, cMic, cCam;
        static int pollCount;
        static bool forceParticipants;

        static bool cHeld;
        static void ClearCache() { cHwnd = IntPtr.Zero; cWin = cLeave = cMic = cCam = null; cHeld = false; cStage = null; }

        static void Poll()
        {
            List<IntPtr> wins = Win.TeamsWindows();
            if (wins == null) { ClearCache(); Set(null, null, null, null, null, IntPtr.Zero); return; } // Teams not running: unknown

            bool? micMuted = null, camOn = null;
            bool cached = false;
            if (cHwnd != IntPtr.Zero && wins.Contains(cHwnd) && cLeave != null)
            {
                try
                {
                    string leaveName = cLeave.Current.Name; // throws if Teams removed the button
                    if (cLeave.Current.IsOffscreen && cLeave.Current.BoundingRectangle.IsEmpty) throw new ElementNotAvailableException();
                    // Teams disables the mic of a call put on hold: look for another (active) call
                    // then, and while on hold, every 4th poll in case a new call became active.
                    bool heldNow = cMic != null ? !cMic.Current.IsEnabled : IsHeld(cWin);
                    if (heldNow != cHeld || (cHeld && pollCount % 4 == 0)) throw new ElementNotAvailableException();
                    micMuted = MicMutedFrom(cMic);
                    camOn = CameraOnFrom(cCam);
                    cached = true;
                }
                catch { ClearCache(); }
            }
            if (!cached)
            {
                IntPtr hwnd;
                bool held;
                AutomationElement w = FindMeetingWindow(wins, out hwnd, out held);
                if (w == null) { ForgetClosed(wins); Set(false, null, null, null, null, IntPtr.Zero); return; }
                if (hwnd != cLastLogged || held != cLastHeld) { log("teams-uia: meeting window '" + Win.Title(hwnd) + "'" + (held ? " (on hold)" : "")); cLastLogged = hwnd; cLastHeld = held; }
                if (hwnd != cHwnd) cStage = null;
                cHwnd = hwnd; cWin = w; cHeld = held;
                cLeave = Find(w, Hangup);
                cMic = Find(w, Mic);
                cCam = Find(w, CamBtn);
                Missing("mic", cMic == null);
                Missing("camera", cCam == null);
                micMuted = MicMutedFrom(cMic);
                camOn = CameraOnFrom(cCam);
                forceParticipants = true;
            }

            // The roster is the expensive part: read it every 2 s, or right after a change/command.
            string people = ParticipantsJson, source = ParticipantsSource;
            bool? hnd = Hand;
            if (forceParticipants || (++pollCount % 4) == 0)
            {
                forceParticipants = false;
                ForgetClosed(wins);
                try { people = UpdateParticipants(cWin, cHwnd, out source); } catch (Exception e) { log("teams-uia: participants error: " + e.Message); people = null; source = null; }
                try { hnd = HandFrom(cWin); } catch { hnd = null; }
            }
            Set(true, micMuted, camOn, hnd, people, source, cHwnd);
        }

        static IntPtr cLastLogged = IntPtr.Zero;
        static bool cLastHeld;

        // Commands act on the active call; with only a held call open they still run on it, and the
        // result says so.
        static string RunCommand(string cmd)
        {
            bool held;
            string r = RunCommand(cmd, out held);
            return held ? r + " [call is on hold]" : r;
        }

        static string RunCommand(string cmd, out bool held)
        {
            held = false;
            List<IntPtr> wins = Win.TeamsWindows();
            if (wins == null) return "FAILED: Teams is not running";
            IntPtr hwnd;
            AutomationElement w = FindMeetingWindow(wins, out hwnd, out held);

            if (cmd == "teams_focus")
            {
                if (hwnd != IntPtr.Zero) return "meeting window: " + Win.BringToFront(hwnd);
                if (wins.Count > 0) return "no meeting, main window: " + Win.BringToFront(wins[0]);
                return "FAILED: no Teams window found";
            }

            if (w == null) return "FAILED: not in a Teams meeting (no Leave button)";

            if (cmd == "teams_hand_toggle") return ToggleHand(w);
            if (cmd == "teams_share")
            {
                AutomationElement sb = FindId(w, "share-button") ?? FindName(w, ControlType.Button, "Share");
                if (sb == null) { Missing("share", true); return "FAILED: button not found: share"; }
                object sp;
                if (sb.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out sp)) { ((ExpandCollapsePattern)sp).Expand(); return "opened share tray (nothing selected)"; }
                return Press(sb) ? "pressed Share (nothing selected)" : "FAILED: Share has no Expand/Invoke pattern";
            }
            if (cmd == "teams_leave")
            {
                AutomationElement lb = Find(w, Hangup);
                if (lb == null) { Missing("leave", true); return "FAILED: button not found: leave"; }
                string ln = lb.Current.Name;
                return Press(lb) ? "pressed '" + ln + "'" : "FAILED: Leave has no Invoke pattern";
            }
            if (cmd.StartsWith("teams_react\u0001"))
            {
                string[] parts = cmd.Split('\u0001');
                return React(w, parts[1], parts.Length > 2 && parts[2] == "dry");
            }
            if (cmd.StartsWith("teams_kick\u0001"))
            {
                string[] parts = cmd.Split('\u0001');
                return Kick(w, parts[1], parts.Length > 2 && parts[2] == "dry");
            }

            ButtonSpec spec = cmd == "teams_mute_toggle" ? Mic : CamBtn;
            AutomationElement b = Find(w, spec);
            if (b == null) { Missing(spec.Which, true); return "FAILED: button not found: " + spec.Which; }
            string before = b.Current.Name;
            if (!Press(b)) return "FAILED: " + spec.Which + " button has no Invoke/Toggle pattern";
            return "pressed '" + before + "'";
        }

        static void Loop()
        {
            try { selfName = System.DirectoryServices.AccountManagement.UserPrincipal.Current.DisplayName; } catch { }
            log("teams-uia: self name for participant list = " + (selfName ?? "(unknown, not excluded)"));
            while (true)
            {
                string cmd;
                while (commands.TryDequeue(out cmd))
                {
                    string shown = cmd.Replace("\u0001dry", " (dry run)").Replace('\u0001', ' ');
                    try { log(shown + " -> " + RunCommand(cmd)); }
                    catch (Exception e) { log("teams-uia: " + shown + " error: " + e.Message); }
                    Thread.Sleep(150); // let Teams update the button label before re-reading
                    forceParticipants = true;
                }
                try { Poll(); }
                catch (Exception e) { log("teams-uia: poll error: " + e.Message); Set(null, null, null, null, null, IntPtr.Zero); }
                // Faster re-check right after a command; otherwise ~500 ms (2 s when Teams isn't running).
                bool teamsUp; lock (gate) teamsUp = inMeeting.HasValue;
                wake.WaitOne(teamsUp ? 500 : 2000);
            }
        }
    }

    // ---------------------------------------------------------------- Teams chats via UI Automation
    // Reads new Teams' MAIN window: the Chat rail badge and, while the Chat view is shown, the chat list.
    // Runs on its own thread every ~3.5 s; it never switches Teams' view by itself.
    public static class TeamsChats
    {
        // Teams' built-in Chat app id, the rail button's AutomationId: it differs between builds (newer
        // builds, with chats and channels combined, use the second). FindMain falls back to a Button
        // named exactly "Chat" with a GUID-shaped AutomationId.
        static readonly string[] ChatAppIds = { "86fcd49b-61a2-4701-b771-54728cd291fb", "3b64df9d-7e97-4d9c-ac5c-2e0a5d8e6f40" };
        static readonly Regex GuidRx = new Regex("^[0-9a-fA-F]{8}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{4}-[0-9a-fA-F]{12}$");
        static string cChatId; // the AutomationId the rail button was found by

        static readonly string[] Presences = {
            "Be right back", "Appear away", "Do not disturb", "Out of office", "In a meeting", "In a call",
            "Appear offline", "Status unknown", "Presenting", "Available", "Focusing", "Offline", "Unknown", "Away", "Busy" };
        static readonly string[] KnownFlags = {
            "Has pinned messages", "Unread message", "Unread", "Muted", "Has draft", "Draft", "Pinned", "External", "Has mentions", "Mentioned" };

        static readonly object gate = new object();
        static int? unread;
        static string chatsJson;   // last known list (JSON array) or null
        static bool? stale;
        static int version;
        static Action<string> log;
        static readonly ConcurrentQueue<string> commands = new ConcurrentQueue<string>();
        static readonly AutoResetEvent wake = new AutoResetEvent(false);
        static readonly HashSet<string> loggedOnce = new HashSet<string>();

        static IntPtr cHwnd = IntPtr.Zero;
        static AutomationElement cWin, cChatBtn;

        public static int Version { get { lock (gate) return version; } }
        public static int? Unread { get { lock (gate) return unread; } }
        public static string ChatsJson { get { lock (gate) return chatsJson; } }
        public static bool? Stale { get { lock (gate) return stale; } }

        public static void Enqueue(string cmd) { commands.Enqueue(cmd); wake.Set(); }

        public static void Start(Action<string> logger)
        {
            log = logger;
            var t = new Thread(Loop);
            t.IsBackground = true;
            t.SetApartmentState(ApartmentState.MTA);
            t.Start();
        }

        static void Once(string key, string msg) { lock (loggedOnce) { if (loggedOnce.Add(key)) log(msg); } }

        static void Set(int? u, string json, bool? st)
        {
            lock (gate)
            {
                if (u == unread && json == chatsJson && st == stale) return;
                if (u != unread || st != stale) log("teams-chats: unread " + (unread.HasValue ? unread.ToString() : "null") + "->" + (u.HasValue ? u.ToString() : "null") + ", stale " + (stale.HasValue ? stale.ToString() : "null") + "->" + (st.HasValue ? st.ToString() : "null"));
                unread = u; chatsJson = json; stale = st; version++;
            }
        }

        static string JsonStr(string s)
        {
            var sb = new StringBuilder("\"");
            foreach (char ch in s)
            {
                if (ch == '"' || ch == '\\') sb.Append('\\').Append(ch);
                else if (ch < 0x20) sb.Append("\\u").Append(((int)ch).ToString("x4"));
                else sb.Append(ch);
            }
            return sb.Append('"').ToString();
        }

        public class Chat { public string Title; public bool Unread; public string Presence; public bool Self; public AutomationElement Row; }

        // Row name examples:
        //   "Chat Alex Example Available Last message You: call me ... 9:29 AM"
        //   "Chat Sam Sample Has pinned messages Offline Last message ..."
        //   "Group chat Book Club Last message Jordan: just joined 5:02 PM"
        // Guests and other tenants' people carry their organisation, "Chat Alex Kim (Contoso) Available ...",
        // which stays in the title; your own self-chat adds "(You)" and is marked Self.
        public static Chat Parse(string name)
        {
            string n = (name ?? "").Trim();
            bool oneToOne = false;
            if (n.StartsWith("Group chat ", StringComparison.Ordinal)) n = n.Substring(11);
            else if (n.StartsWith("Meeting chat ", StringComparison.Ordinal)) n = n.Substring(13);
            else if (n.StartsWith("Chat ", StringComparison.Ordinal)) { n = n.Substring(5); oneToOne = true; }
            int lm = n.IndexOf(" Last message", StringComparison.Ordinal);
            string head = (lm >= 0 ? n.Substring(0, lm) : n).Trim();

            var c = new Chat();
            if (oneToOne)
            {
                foreach (string p in Presences)
                    if (head.EndsWith(" " + p, StringComparison.Ordinal)) { c.Presence = p; head = head.Substring(0, head.Length - p.Length - 1).TrimEnd(); break; }
                if (c.Presence == null) Once("nopres:" + head, "teams-chats: no presence label recognised in row '" + name + "'");
            }
            // Strip trailing flag phrases ("Has pinned messages", "Unread", ...); repeat until none match.
            bool again = true;
            while (again)
            {
                again = false;
                foreach (string f in KnownFlags)
                    if (head.EndsWith(" " + f, StringComparison.Ordinal))
                    {
                        if (f.StartsWith("Unread")) c.Unread = true;
                        head = head.Substring(0, head.Length - f.Length - 1).TrimEnd();
                        again = true;
                    }
            }
            if (Regex.IsMatch(n, "\\bUnread\\b")) c.Unread = true;
            if (Regex.IsMatch(head, "\\s\\(You\\)(\\s|$)"))
            {
                c.Self = true;
                head = Regex.Replace(head, "\\s\\(You\\)(?=\\s|$)", "").Trim();
            }
            c.Title = head;
            return c;
        }

        static bool FindMain()
        {
            if (cHwnd != IntPtr.Zero && cChatBtn != null)
            {
                try { string nm = cChatBtn.Current.Name; if (Win.Title(cHwnd).Length > 0) return true; } catch { }
            }
            cHwnd = IntPtr.Zero; cWin = cChatBtn = null; nChatBtn = null; cChatId = null;
            List<IntPtr> wins = Win.TeamsWindows();
            if (wins == null) return false;
            foreach (IntPtr h in wins)
            {
                try
                {
                    AutomationElement w = AutomationElement.FromHandle(h);
                    AutomationElement b = null;
                    foreach (string id in ChatAppIds)
                    {
                        b = w.FindFirst(TreeScope.Descendants, new PropertyCondition(AutomationElement.AutomationIdProperty, id));
                        if (b != null) break;
                    }
                    if (b == null)
                        foreach (AutomationElement e in w.FindAll(TreeScope.Descendants, new AndCondition(
                            new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button),
                            new PropertyCondition(AutomationElement.NameProperty, "Chat"))))
                            if (GuidRx.IsMatch(e.Current.AutomationId ?? "")) { b = e; break; }
                    if (b != null)
                    {
                        cHwnd = h; cWin = w; cChatBtn = b; cChatId = b.Current.AutomationId;
                        Once("chatbtn:" + cChatId, "teams-chats: chat rail button " + cChatId);
                        return true;
                    }
                }
                catch { }
            }
            Once("nochatbtn", "teams-chats: button not found: chat rail");
            return false;
        }

        static bool ChatViewShown()
        {
            object p;
            if (cChatBtn.TryGetCurrentPattern(TogglePattern.Pattern, out p)) return ((TogglePattern)p).Current.ToggleState == ToggleState.On;
            return Win.Title(cHwnd).StartsWith("Chat |", StringComparison.OrdinalIgnoreCase);
        }

        // Badge: Teams puts it in the rail button's FullDescription ("1 chat with new messages Has
        // context menu"), which System.Windows.Automation can't read, so it is read through the native
        // UI Automation COM interface (NativeUia). Older builds put a number in the name or help text.
        static NativeUia.IElement nChatBtn;

        static int ReadBadge()
        {
            try
            {
                if (nChatBtn == null && cChatId != null) nChatBtn = NativeUia.Find(cHwnd, cChatId);
                if (nChatBtn != null)
                {
                    string d = NativeUia.FullDescription(nChatBtn) ?? "";
                    Match md = Regex.Match(d, "(\\d+)\\+?\\s+chats?\\b", RegexOptions.IgnoreCase);
                    if (md.Success) return int.Parse(md.Groups[1].Value);
                    if (Regex.IsMatch(d, "new message", RegexOptions.IgnoreCase)) return 1;
                    if (d.Length > 0) return 0;
                }
            }
            catch (Exception e) { nChatBtn = null; Once("nativebadge", "teams-chats: native badge read failed: " + e.Message); }
            string s = (cChatBtn.Current.Name ?? "") + " " + (cChatBtn.Current.HelpText ?? "");
            Match m = Regex.Match(s, "(\\d+)");
            if (m.Success) return int.Parse(m.Groups[1].Value);
            AutomationElement parent = TreeWalker.ControlViewWalker.GetParent(cChatBtn);
            if (parent != null)
                foreach (AutomationElement e in parent.FindAll(TreeScope.Descendants, Condition.TrueCondition))
                {
                    Match m2 = Regex.Match(e.Current.Name ?? "", "^(\\d+)\\+?$");
                    if (m2.Success) return int.Parse(m2.Groups[1].Value);
                }
            return 0;
        }

        public static List<Chat> ReadChats()
        {
            var list = new List<Chat>();
            foreach (AutomationElement row in cWin.FindAll(TreeScope.Descendants, new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.TreeItem)))
            {
                object p;
                if (row.TryGetCurrentPattern(ExpandCollapsePattern.Pattern, out p) &&
                    ((ExpandCollapsePattern)p).Current.ExpandCollapseState != ExpandCollapseState.LeafNode) continue; // "Favorites", "Chats" headers
                string n = row.Current.Name ?? "";
                if (!(n.StartsWith("Chat ") || n.StartsWith("Group chat ") || n.StartsWith("Meeting chat "))) continue;
                Chat c = Parse(n);
                c.Row = row;
                if (c.Title.Length > 0 && !c.Self) list.Add(c);
            }
            return list;
        }

        static string ToJson(List<Chat> list)
        {
            var parts = new List<string>();
            foreach (Chat c in list)
                parts.Add("{\"title\":" + JsonStr(c.Title) + ",\"unread\":" + (c.Unread ? "true" : "false") + ",\"presence\":" + (c.Presence == null ? "null" : JsonStr(c.Presence)) + "}");
            return "[" + string.Join(",", parts) + "]";
        }

        static void Poll()
        {
            if (!FindMain()) { Set(null, ChatsJson, ChatsJson != null ? (bool?)true : null); return; }
            int? badge = null;
            try { badge = ReadBadge(); } catch { }
            if (ChatViewShown())
            {
                List<Chat> list = ReadChats();
                Set(badge, ToJson(list), false);
            }
            else Set(badge, ChatsJson, ChatsJson != null ? (bool?)true : null); // keep last list, marked stale
        }

        static string OpenChat(string title)
        {
            if (!FindMain()) return "FAILED: Teams main window not found";
            string front = Win.BringToFront(cHwnd);
            if (!ChatViewShown())
            {
                object tp;
                if (cChatBtn.TryGetCurrentPattern(TogglePattern.Pattern, out tp)) ((TogglePattern)tp).Toggle();
                else if (cChatBtn.TryGetCurrentPattern(InvokePattern.Pattern, out tp)) ((InvokePattern)tp).Invoke();
                else return "FAILED: chat rail button has no Toggle/Invoke pattern";
                var sw = System.Diagnostics.Stopwatch.StartNew();
                while (!ChatViewShown() && sw.ElapsedMilliseconds < 3000) Thread.Sleep(150);
                Thread.Sleep(500);
            }
            List<Chat> matches = ReadChats().FindAll(c => string.Equals(c.Title, title, StringComparison.Ordinal));
            if (matches.Count != 1) return "FAILED: " + matches.Count + " chats titled '" + title + "' (need exactly 1)";
            AutomationElement row = matches[0].Row;
            object sp;
            bool selected = false;
            if (row.TryGetCurrentPattern(SelectionItemPattern.Pattern, out sp)) { try { ((SelectionItemPattern)sp).Select(); selected = true; } catch { } }
            Thread.Sleep(700);
            string want = "Chat | " + title;
            if (Win.Title(cHwnd).StartsWith(want, StringComparison.Ordinal)) return "opened via select (" + front + ")";

            // Fallback: click the row (meeting/main window must be in front).
            System.Windows.Rect r = row.Current.BoundingRectangle;
            if (r.IsEmpty) return "FAILED: row has no screen position (scrolled out of view?)";
            if (!Win.IsForeground(cHwnd)) return "FAILED: Teams not in front; not clicking";
            int cx, cy; Win.GetCursor(out cx, out cy);
            try { Win.ClickAt((int)(r.X + r.Width * 0.4), (int)(r.Y + r.Height / 2)); } finally { Thread.Sleep(200); Win.SetCursor(cx, cy); }
            Thread.Sleep(700);
            return Win.Title(cHwnd).StartsWith(want, StringComparison.Ordinal)
                ? "opened via click" + (selected ? " (select had no effect)" : "")
                : "FAILED: window title is '" + Win.Title(cHwnd) + "' after select and click";
        }

        static void Loop()
        {
            while (true)
            {
                string cmd;
                while (commands.TryDequeue(out cmd))
                {
                    string title = cmd.Substring(cmd.IndexOf('\u0001') + 1);
                    try { log("teams_open_chat '" + title + "' -> " + OpenChat(title)); }
                    catch (Exception e) { log("teams-chats: open chat error: " + e.Message); cHwnd = IntPtr.Zero; }
                }
                try { Poll(); }
                catch (Exception e) { Once("pollerr:" + e.Message, "teams-chats: poll error: " + e.Message); cHwnd = IntPtr.Zero; }
                wake.WaitOne(3500);
            }
        }
    }

    // ---------------------------------------------------------------- TCP server
    class Client
    {
        public Socket Sock;
        public bool MayCommand;
        public string Who;
        public Decoder Dec = Encoding.UTF8.GetDecoder();
        public StringBuilder Buf = new StringBuilder();
        public byte[] RBuf = new byte[4096];
        public volatile bool Closed;
    }

    public static class Server
    {
        static readonly Regex CmdRx = new Regex("^\\{\\s*\"cmd\"\\s*:\\s*\"(mic_toggle|mic_mute|mic_unmute|teams_focus|teams_mute_toggle|teams_camera_toggle|teams_hand_toggle|teams_share|teams_leave)\"\\s*\\}$");
        static readonly Regex KickRx = new Regex("^\\{\\s*\"cmd\"\\s*:\\s*\"teams_kick\"\\s*,\\s*\"name\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*(?:,\\s*\"dry_run\"\\s*:\\s*(true|false)\\s*)?\\}$");
        static readonly Regex ReactRx = new Regex("^\\{\\s*\"cmd\"\\s*:\\s*\"teams_react\"\\s*,\\s*\"reaction\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*(?:,\\s*\"dry_run\"\\s*:\\s*(true|false)\\s*)?\\}$");
        static readonly Regex OpenChatRx = new Regex("^\\{\\s*\"cmd\"\\s*:\\s*\"teams_open_chat\"\\s*,\\s*\"title\"\\s*:\\s*\"((?:[^\"\\\\]|\\\\.)*)\"\\s*\\}$");
        const int MaxLine = 1024;

        static readonly List<Client> clients = new List<Client>();
        static readonly object gate = new object();
        static AudioState current = new AudioState();
        static string logPath;
        static readonly object logGate = new object();

        static void Log(string msg)
        {
            lock (logGate) { try { File.AppendAllText(logPath, DateTime.Now.ToString("s") + " " + msg + "\r\n"); } catch { } }
        }

        static string Clip(string s)
        {
            var sb = new StringBuilder();
            foreach (char ch in s.Length > 200 ? s.Substring(0, 200) + "..." : s)
                sb.Append(ch < 0x20 || ch == 0x7f ? '?' : ch);
            return sb.ToString();
        }

        // Non-blocking send: a client that is gone or not reading is dropped, never waited on.
        static bool TrySend(Socket c, byte[] data)
        {
            try { return c.Send(data, 0, data.Length, SocketFlags.None) == data.Length; }
            catch { return false; }
        }

        static void Drop(int i)
        {
            try { clients[i].Sock.Close(); } catch { }
            clients.RemoveAt(i);
        }

        static void Broadcast()
        {
            byte[] data = Encoding.UTF8.GetBytes(current.ToJson() + "\n");
            lock (gate)
            {
                for (int i = clients.Count - 1; i >= 0; i--)
                    if (!TrySend(clients[i].Sock, data)) Drop(i);
            }
        }

        static bool AllowedToCommand(IPAddress a)
        {
            if (a.IsIPv4MappedToIPv6) a = a.MapToIPv4();
            return IPAddress.IsLoopback(a);
        }

        // Every client always has one asynchronous receive posted, so incoming bytes are copied out as soon
        // as they arrive. A client that writes a command and closes at once (without reading our greeting)
        // makes its side send a reset, and Windows would discard unread data; reading on arrival avoids that.
        static readonly ConcurrentQueue<KeyValuePair<Client, string>> inbox = new ConcurrentQueue<KeyValuePair<Client, string>>();

        static void StartReceive(Client c)
        {
            try { c.Sock.BeginReceive(c.RBuf, 0, c.RBuf.Length, SocketFlags.None, OnReceive, c); }
            catch { Finish(c); }
        }

        static void Finish(Client c)
        {
            string rest = c.Buf.ToString().Trim(); // a last line without \n still counts
            c.Buf.Length = 0;
            if (rest.Length > 0) inbox.Enqueue(new KeyValuePair<Client, string>(c, rest));
            c.Closed = true;
        }

        static void OnReceive(IAsyncResult ar)
        {
            var c = (Client)ar.AsyncState;
            int n;
            try { n = c.Sock.EndReceive(ar); } catch { n = 0; }
            if (n <= 0) { Finish(c); return; }
            var chars = new char[c.RBuf.Length];
            int m = c.Dec.GetChars(c.RBuf, 0, n, chars, 0);
            for (int k = 0; k < m; k++)
            {
                char ch = chars[k];
                if (ch == '\n')
                {
                    string line = c.Buf.ToString().TrimEnd('\r');
                    c.Buf.Length = 0;
                    if (line.Trim().Length > 0) inbox.Enqueue(new KeyValuePair<Client, string>(c, line));
                }
                else if (c.Buf.Length < MaxLine) c.Buf.Append(ch);
                else { Log("line too long from " + c.Who + ", discarded"); c.Buf.Length = 0; }
            }
            StartReceive(c);
        }

        // Returns the complete command lines received since the last call, then drops closed clients.
        static List<KeyValuePair<Client, string>> CollectLines()
        {
            var lines = new List<KeyValuePair<Client, string>>();
            KeyValuePair<Client, string> kv;
            while (inbox.TryDequeue(out kv)) lines.Add(kv);
            lock (gate)
            {
                for (int i = clients.Count - 1; i >= 0; i--)
                    if (clients[i].Closed) Drop(i);
            }
            return lines;
        }
        static bool HandleCommands()
        {
            bool acted = false;
            foreach (var kv in CollectLines())
            {
                Client c = kv.Key;
                string line = kv.Value;
                if (!c.MayCommand) { Log("command refused from " + c.Who + ": " + Clip(line)); continue; }
                Match om = OpenChatRx.Match(line.Trim());
                if (om.Success)
                {
                    string title;
                    try { title = Regex.Unescape(om.Groups[1].Value); } catch { Log("ignored line from " + c.Who + ": bad title escape"); continue; }
                    Log("teams_open_chat from " + c.Who + " title='" + Clip(title) + "' (queued)");
                    TeamsChats.Enqueue("teams_open_chat\u0001" + title);
                    continue;
                }
                Match rm = ReactRx.Match(line.Trim());
                if (rm.Success)
                {
                    string rname;
                    try { rname = Regex.Unescape(rm.Groups[1].Value); } catch { Log("ignored line from " + c.Who + ": bad reaction escape"); continue; }
                    bool rdry = rm.Groups[2].Value == "true";
                    Log("teams_react from " + c.Who + " reaction='" + Clip(rname) + "'" + (rdry ? " (dry run)" : "") + " (queued)");
                    TeamsUia.Enqueue("teams_react\u0001" + rname + (rdry ? "\u0001dry" : ""));
                    continue;
                }
                Match km = KickRx.Match(line.Trim());
                if (km.Success)
                {
                    string kname;
                    try { kname = Regex.Unescape(km.Groups[1].Value); } catch { Log("ignored line from " + c.Who + ": bad name escape"); continue; }
                    bool dry = km.Groups[2].Value == "true";
                    Log("teams_kick from " + c.Who + " name='" + Clip(kname) + "'" + (dry ? " (dry run)" : "") + " (queued)");
                    TeamsUia.Enqueue("teams_kick\u0001" + kname + (dry ? "\u0001dry" : ""));
                    continue;
                }
                Match mt = CmdRx.Match(line.Trim());
                if (!mt.Success) { Log("ignored line from " + c.Who + ": " + Clip(line)); continue; }
                string cmd = mt.Groups[1].Value;

                if (cmd.StartsWith("teams_"))
                {
                    // Runs on the UIA thread; the state line is pushed when the new state is read.
                    Log(cmd + " from " + c.Who + " (queued)");
                    TeamsUia.Enqueue(cmd);
                    continue;
                }
                if (cmd == "mic_toggle")
                {
                    // Combined state: muted if the endpoint OR Teams' in-meeting mute is on.
                    bool? ep = Audio.Read().MicMuted;
                    bool? tm = TeamsUia.Muted;
                    if (ep == true || tm == true)
                    {
                        bool? r = Audio.SetMicMute(false);
                        if (tm == true) TeamsUia.Enqueue("teams_mute_toggle");
                        Log("mic_toggle from " + c.Who + " -> unmute: mic_muted=" + (r.HasValue ? r.Value.ToString() : "FAILED") +
                            (tm == true ? ", teams_mute_toggle queued" : ""));
                    }
                    else
                    {
                        bool? r = Audio.SetMicMute(true);
                        Log("mic_toggle from " + c.Who + " -> mute endpoint: mic_muted=" + (r.HasValue ? r.Value.ToString() : "FAILED"));
                    }
                    acted = true;
                    continue;
                }
                bool? result = Audio.SetMicMute(cmd == "mic_mute");
                Log(cmd + " from " + c.Who + " -> mic_muted=" + (result.HasValue ? result.Value.ToString() : "FAILED"));
                acted = true;
            }
            return acted;
        }

        static void AcceptLoop(TcpListener listener)
        {
            while (true)
            {
                Socket s;
                try { s = listener.AcceptSocket(); }
                catch (Exception e) { Log("accept: " + e.Message); Thread.Sleep(500); continue; }
                try
                {
                    s.NoDelay = true;
                    s.Blocking = false;
                    var ep = (IPEndPoint)s.RemoteEndPoint;
                    var c = new Client { Sock = s, MayCommand = AllowedToCommand(ep.Address), Who = ep.ToString() };
                    StartReceive(c); // post the read before anything else, so a quick command is never lost
                    lock (gate)
                    {
                        byte[] data = Encoding.UTF8.GetBytes(current.ToJson() + "\n");
                        if (!TrySend(s, data)) c.Closed = true; // still collect anything it already sent
                        clients.Add(c);
                    }
                }
                catch { try { s.Close(); } catch { } }
            }
        }

        public static void Run(int port, int pollMs, string log)
        {
            logPath = log;
            bool created;
            var mutex = new Mutex(true, "Local\\omh-winaudio-" + port, out created);
            if (!created) { Log("already running, exiting"); return; }

            current = Audio.Read();
            var listener = new TcpListener(IPAddress.Loopback, port);
            listener.Start();
            Log("listening on " + port);

            var t = new Thread(() => AcceptLoop(listener));
            t.IsBackground = true;
            t.Start();

            try { TeamsUia.Start(Log); } catch (Exception e) { Log("teams-uia start failed: " + e.Message); }
            try { TeamsChats.Start(Log); } catch (Exception e) { Log("teams-chats start failed: " + e.Message); }

            DateTime lastSend = DateTime.UtcNow;
            DateTime nextPoll = DateTime.UtcNow;
            int teamsVersion = TeamsUia.Version;
            int chatsVersion = TeamsChats.Version;
            while (true)
            {
                Thread.Sleep(20);
                bool acted = false;
                try { acted = HandleCommands(); } catch (Exception e) { Log("commands: " + e.Message); }
                int tv = TeamsUia.Version;
                if (tv != teamsVersion) { teamsVersion = tv; acted = true; }
                int cv = TeamsChats.Version;
                if (cv != chatsVersion) { chatsVersion = cv; acted = true; }
                if (!acted && DateTime.UtcNow < nextPoll) continue;
                nextPoll = DateTime.UtcNow.AddMilliseconds(pollMs);

                AudioState s = Audio.Read();
                s.TeamsInMeeting = TeamsUia.InMeeting;
                s.TeamsMuted = TeamsUia.Muted;
                s.TeamsCamera = TeamsUia.Camera;
                s.TeamsHand = TeamsUia.Hand;
                s.TeamsParticipantsJson = TeamsUia.ParticipantsJson;
                s.TeamsParticipantsSource = TeamsUia.ParticipantsSource;
                s.TeamsChatUnread = TeamsChats.Unread;
                s.TeamsChatsJson = TeamsChats.ChatsJson;
                s.TeamsChatsStale = TeamsChats.Stale;
                bool changed;
                lock (gate)
                {
                    changed = !s.SameAs(current);
                    current = s;
                }
                if (changed || acted || (DateTime.UtcNow - lastSend).TotalSeconds >= 10)
                {
                    Broadcast();
                    lastSend = DateTime.UtcNow;
                }
            }
        }
    }

    // Just enough of the native UI Automation COM API (UIAutomationClient.h) to read properties
    // System.Windows.Automation doesn't know, such as FullDescription. Unused vtable slots are
    // placeholders; only their count matters.
    public static class NativeUia
    {
        [ComImport, Guid("352ffba8-0973-437c-a61f-f64cafd81df9"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface ICondition { }

        [ComImport, Guid("d22108aa-8ac5-49a5-837b-37bbb3d7591e"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IElement
        {
            void _SetFocus();
            void _GetRuntimeId();
            IElement FindFirst(int scope, ICondition condition);
            void _FindAll();
            void _FindFirstBuildCache();
            void _FindAllBuildCache();
            void _BuildUpdatedCache();
            [return: MarshalAs(UnmanagedType.Struct)] object GetCurrentPropertyValue(int propertyId);
        }

        [ComImport, Guid("30cbe57d-d9d0-452a-ab13-7ac5ac4825ee"), InterfaceType(ComInterfaceType.InterfaceIsIUnknown)]
        public interface IAutomation
        {
            void _CompareElements();
            void _CompareRuntimeIds();
            void _GetRootElement();
            IElement ElementFromHandle(IntPtr hwnd);
            void _ElementFromPoint();
            void _GetFocusedElement();
            void _GetRootElementBuildCache();
            void _ElementFromHandleBuildCache();
            void _ElementFromPointBuildCache();
            void _GetFocusedElementBuildCache();
            void _CreateTreeWalker();
            void _ControlViewWalker();
            void _ContentViewWalker();
            void _RawViewWalker();
            void _RawViewCondition();
            void _ControlViewCondition();
            void _ContentViewCondition();
            void _CreateCacheRequest();
            void _CreateTrueCondition();
            void _CreateFalseCondition();
            ICondition CreatePropertyCondition(int propertyId, [MarshalAs(UnmanagedType.Struct)] object value);
        }

        const int TreeScopeDescendants = 4, AutomationIdProperty = 30011, FullDescriptionProperty = 30159;
        static IAutomation uia;

        static IAutomation Uia()
        {
            if (uia == null) uia = (IAutomation)Activator.CreateInstance(Type.GetTypeFromCLSID(new Guid("ff48dba4-60ef-4201-aa87-54103eef594e")));
            return uia;
        }

        // The element with this AutomationId under a window, or null.
        public static IElement Find(IntPtr hwnd, string automationId)
        {
            IElement w = Uia().ElementFromHandle(hwnd);
            return w == null ? null : w.FindFirst(TreeScopeDescendants, Uia().CreatePropertyCondition(AutomationIdProperty, automationId));
        }

        public static string FullDescription(IElement e)
        {
            return e.GetCurrentPropertyValue(FullDescriptionProperty) as string;
        }
    }
}
