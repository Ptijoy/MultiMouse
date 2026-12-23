// by Ptijoy
// MultiSouris 2 - plusieurs souris et claviers sur un seul PC Windows : chaque personne a son curseur,
// son clavier et sa fenêtre. Gratuit et libre.
// Compilation : csc /codepage:65001 /target:winexe /optimize /out:MultiSouris.exe MultiSouris.cs
//
// Architecture (pour la fluidité) :
//   - fil "Hooks"   : ne fait QUE bloquer l'entrée physique partagée -> jamais ralenti ;
//   - fil "Moteur"  : lit chaque souris/clavier (Raw Input), calcule les positions, injecte clics et touches ;
//   - fil "Rendu"   : déplace les curseurs dessinés une fois par image, synchronisé sur l'écran (DwmFlush) ;
//   - fil principal : l'interface.
// La personne qui bouge utilise le vrai curseur Windows (zéro latence) ; les autres sont dessinées.
// Le curseur Windows n'est jamais caché.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.Drawing.Drawing2D;
using System.Drawing.Imaging;
using System.Drawing.Text;
using System.Runtime.InteropServices;
using System.Threading;
using System.Windows.Forms;

namespace MultiSouris
{
    static class N
    {
        public const int WM_INPUT = 0x00FF, WM_HOTKEY = 0x0312, WM_TIMER = 0x0113, WM_APP = 0x8000, WM_QUIT = 0x12, WM_ERASEBKGND = 0x14;
        public const uint RID_INPUT = 0x10000003, RIDEV_INPUTSINK = 0x100;
        public const uint MOVE = 0x1, LDOWN = 0x2, LUP = 0x4, RDOWN = 0x8, RUP = 0x10, MDOWN = 0x20, MUP = 0x40,
                          XDOWN = 0x80, XUP = 0x100, WHEEL = 0x800, HWHEEL = 0x1000, VIRTUALDESK = 0x4000, ABSOLUTE = 0x8000;
        public const uint KEY_EXTENDED = 0x1, KEY_UP = 0x2, KEY_SCANCODE = 0x8;
        public const uint SWP_NOSIZE = 0x1, SWP_NOMOVE = 0x2, SWP_NOZORDER = 0x4, SWP_NOACTIVATE = 0x10, SWP_SHOWWINDOW = 0x40, SWP_HIDEWINDOW = 0x80, SWP_NOOWNERZORDER = 0x200;
        public static readonly IntPtr TOPMOST = new IntPtr(-1);
        public const int EX_OVERLAY = 0x80000 | 0x20 | 0x80 | 0x8000000 | 0x8; // LAYERED|TRANSPARENT|TOOLWINDOW|NOACTIVATE|TOPMOST

        [StructLayout(LayoutKind.Sequential)] public struct RAWINPUTDEVICE { public ushort UsagePage, Usage; public uint Flags; public IntPtr Target; }
        [StructLayout(LayoutKind.Sequential)] public struct MOUSEINPUT { public int dx, dy; public uint mouseData, dwFlags, time; public IntPtr extra; }
        [StructLayout(LayoutKind.Sequential)] public struct INPUT { public int type; public MOUSEINPUT mi; }
        [StructLayout(LayoutKind.Sequential)] public struct RECT { public int l, t, r, b; }
        [StructLayout(LayoutKind.Sequential)] public struct PT { public int x, y; }
        [StructLayout(LayoutKind.Sequential)] public struct SZ { public int cx, cy; }
        [StructLayout(LayoutKind.Sequential, Pack = 1)] public struct BLEND { public byte Op, Flags, Alpha, Format; }
        [StructLayout(LayoutKind.Sequential)] public struct MSG { public IntPtr hwnd; public uint message; public IntPtr wParam, lParam; public uint time; public int x, y; }
        [StructLayout(LayoutKind.Sequential)]
        public struct GUITHREADINFO { public uint cbSize, flags; public IntPtr hwndActive, hwndFocus, hwndCapture, hwndMenuOwner, hwndMoveSize, hwndCaret; public RECT rcCaret; }

        public delegate IntPtr HookProc(int code, IntPtr w, IntPtr l);

        [DllImport("user32.dll")] public static extern bool RegisterRawInputDevices(RAWINPUTDEVICE[] d, uint n, uint size);
        [DllImport("user32.dll")] public static extern uint GetRawInputData(IntPtr h, uint cmd, IntPtr data, ref uint size, uint hdr);
        [DllImport("user32.dll")] public static extern uint SendInput(uint n, INPUT[] inputs, int size);
        [DllImport("user32.dll")] public static extern IntPtr SetWindowsHookEx(int id, HookProc proc, IntPtr mod, uint thread);
        [DllImport("user32.dll")] public static extern bool UnhookWindowsHookEx(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr CallNextHookEx(IntPtr h, int code, IntPtr w, IntPtr l);
        [DllImport("kernel32.dll")] public static extern IntPtr GetModuleHandle(string name);
        [DllImport("kernel32.dll")] public static extern uint GetCurrentThreadId();
        [DllImport("user32.dll")] public static extern int GetMessage(out MSG m, IntPtr h, uint a, uint b);
        [DllImport("user32.dll")] public static extern bool PeekMessage(out MSG m, IntPtr h, uint a, uint b, uint remove);
        [DllImport("user32.dll")] public static extern bool TranslateMessage(ref MSG m);
        [DllImport("user32.dll")] public static extern IntPtr DispatchMessage(ref MSG m);
        [DllImport("user32.dll")] public static extern bool PostThreadMessage(uint thread, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern bool PostMessage(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] public static extern UIntPtr SetTimer(IntPtr h, UIntPtr id, uint ms, IntPtr proc);
        [DllImport("user32.dll")] public static extern bool RegisterHotKey(IntPtr h, int id, uint mod, uint vk);
        [DllImport("user32.dll")] public static extern bool UnregisterHotKey(IntPtr h, int id);
        [DllImport("user32.dll")] public static extern bool SetProcessDPIAware();
        [DllImport("user32.dll")] public static extern bool SystemParametersInfo(uint action, uint p, IntPtr pv, uint win);
        [DllImport("user32.dll")] public static extern bool GetCursorPos(out PT p);
        [DllImport("user32.dll")] public static extern bool SetWindowPos(IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern IntPtr BeginDeferWindowPos(int n);
        [DllImport("user32.dll")] public static extern IntPtr DeferWindowPos(IntPtr d, IntPtr h, IntPtr after, int x, int y, int cx, int cy, uint flags);
        [DllImport("user32.dll")] public static extern bool EndDeferWindowPos(IntPtr d);
        [DllImport("user32.dll")] public static extern bool InvalidateRect(IntPtr h, IntPtr r, bool erase);
        [DllImport("user32.dll")] public static extern bool SetLayeredWindowAttributes(IntPtr h, int key, byte alpha, int flags);
        [DllImport("user32.dll")] public static extern IntPtr GetForegroundWindow();
        [DllImport("user32.dll")] public static extern bool SetForegroundWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr SetFocus(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsHungAppWindow(IntPtr h);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int ToUnicodeEx(uint vk, uint scan, byte[] state, System.Text.StringBuilder buf, int cch, uint flags, IntPtr hkl);
        [DllImport("user32.dll")] public static extern IntPtr GetKeyboardLayout(uint thread);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] public static extern int GetClassName(IntPtr h, System.Text.StringBuilder s, int n);
        [DllImport("user32.dll")] public static extern bool BringWindowToTop(IntPtr h);
        [DllImport("user32.dll")] public static extern IntPtr SendMessageTimeout(IntPtr h, int msg, IntPtr w, IntPtr l, int flags, int timeout, out IntPtr result);
        [DllImport("user32.dll")] public static extern void SwitchToThisWindow(IntPtr h, bool altTab);
        [DllImport("user32.dll")] public static extern IntPtr SetActiveWindow(IntPtr h);
        [DllImport("user32.dll")] public static extern bool ShowWindow(IntPtr h, int cmd);
        [DllImport("user32.dll", EntryPoint = "SystemParametersInfo")] public static extern bool SystemParametersInfoGet(uint action, uint p, ref int pv, uint win);
        [DllImport("user32.dll")] public static extern short GetKeyState(int vk);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, IntPtr pid);
        [DllImport("user32.dll")] public static extern uint GetWindowThreadProcessId(IntPtr h, out uint pid);
        [DllImport("user32.dll")] public static extern IntPtr WindowFromPoint(PT p);
        [DllImport("user32.dll")] public static extern IntPtr GetAncestor(IntPtr h, uint flags);
        [DllImport("user32.dll")] public static extern bool AttachThreadInput(uint a, uint b, bool attach);
        [DllImport("user32.dll")] public static extern bool GetGUIThreadInfo(uint thread, ref GUITHREADINFO info);
        [DllImport("user32.dll")] public static extern bool GetWindowRect(IntPtr h, out RECT r);
        [DllImport("user32.dll")] public static extern bool IsWindowVisible(IntPtr h);
        [DllImport("user32.dll")] public static extern bool IsIconic(IntPtr h);
        [DllImport("dwmapi.dll")] public static extern int DwmGetWindowAttribute(IntPtr h, int attr, out RECT r, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmSetWindowAttribute(IntPtr h, int attr, ref int v, int size);
        [DllImport("dwmapi.dll")] public static extern int DwmFlush();
        [DllImport("user32.dll")] public static extern IntPtr GetDC(IntPtr h);
        [DllImport("user32.dll")] public static extern int ReleaseDC(IntPtr h, IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr CreateCompatibleDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern bool DeleteDC(IntPtr dc);
        [DllImport("gdi32.dll")] public static extern IntPtr SelectObject(IntPtr dc, IntPtr obj);
        [DllImport("gdi32.dll")] public static extern bool DeleteObject(IntPtr obj);
        [DllImport("user32.dll")] public static extern bool UpdateLayeredWindow(IntPtr h, IntPtr dst, IntPtr ptDst, ref SZ size, IntPtr src, ref PT ptSrc, int key, ref BLEND blend, int flags);
    }

    // Fenêtre Win32 native (sans WinForms) : utilisable depuis n'importe quel fil sans blocage.
    abstract class RawWindow
    {
        delegate IntPtr WndProcD(IntPtr h, int msg, IntPtr w, IntPtr l);
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        struct WNDCLASSEX { public int cbSize, style; public IntPtr proc; public int cls, wnd; public IntPtr inst, icon, cursor, brush; public string menu, name; public IntPtr iconSm; }
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern ushort RegisterClassEx(ref WNDCLASSEX c);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern IntPtr CreateWindowEx(int ex, string cls, string name, int style, int x, int y, int w, int h, IntPtr parent, IntPtr menu, IntPtr inst, IntPtr param);
        [DllImport("user32.dll")] static extern IntPtr DefWindowProc(IntPtr h, int msg, IntPtr w, IntPtr l);
        [DllImport("user32.dll")] static extern bool DestroyWindow(IntPtr h);

        static readonly WndProcD proc = Proc;
        static readonly Dictionary<IntPtr, RawWindow> map = new Dictionary<IntPtr, RawWindow>();
        static readonly object sync = new object();
        static bool registered;
        [ThreadStatic] static RawWindow creating;
        const string ClassName = "MultiSourisWnd";

        public IntPtr Handle;

        protected void Create(int exStyle, int style, int w, int h, IntPtr parent)
        {
            lock (sync)
            {
                if (!registered)
                {
                    var c = new WNDCLASSEX { cbSize = Marshal.SizeOf(typeof(WNDCLASSEX)), proc = Marshal.GetFunctionPointerForDelegate(proc), inst = N.GetModuleHandle(null), name = ClassName };
                    RegisterClassEx(ref c); registered = true;
                }
            }
            creating = this;
            Handle = CreateWindowEx(exStyle, ClassName, "", style, 0, 0, w, h, parent, IntPtr.Zero, N.GetModuleHandle(null), IntPtr.Zero);
            creating = null;
            lock (sync) map[Handle] = this;
        }

        public void Destroy() { lock (sync) map.Remove(Handle); DestroyWindow(Handle); }

        static IntPtr Proc(IntPtr h, int msg, IntPtr w, IntPtr l)
        {
            RawWindow rw;
            lock (sync) map.TryGetValue(h, out rw);
            if (rw == null) rw = creating;
            if (rw != null) { IntPtr r; if (rw.OnMessage(h, msg, w, l, out r)) return r; }
            return DefWindowProc(h, msg, w, l);
        }

        protected virtual bool OnMessage(IntPtr h, int msg, IntPtr w, IntPtr l, out IntPtr result) { result = IntPtr.Zero; return false; }
    }

    // Attente qui laisse l'interface traiter ses messages (évite les blocages entre fils).
    static class Pump
    {
        public static void Until(Func<bool> done, int timeoutMs = 5000)
        {
            int start = Environment.TickCount;
            while (!done() && Environment.TickCount - start < timeoutMs) { Application.DoEvents(); Thread.Sleep(1); }
        }
    }

    static class Theme
    {
        public static readonly Color Bg = Color.FromArgb(24, 26, 33);
        public static readonly Color Card = Color.FromArgb(34, 37, 46);
        public static readonly Color Border = Color.FromArgb(52, 56, 68);
        public static readonly Color Text = Color.FromArgb(232, 234, 240);
        public static readonly Color Muted = Color.FromArgb(150, 156, 172);
        public static readonly Color Accent = Color.FromArgb(99, 102, 241);
        public static readonly Color Stop = Color.FromArgb(225, 72, 88);
        public static readonly Color On = Color.FromArgb(52, 211, 153);
        public static readonly Color Wait = Color.FromArgb(245, 158, 11);
        public static readonly Color[] People = {
            Color.FromArgb(239, 68, 68), Color.FromArgb(59, 130, 246), Color.FromArgb(34, 197, 94), Color.FromArgb(245, 158, 11),
            Color.FromArgb(168, 85, 247), Color.FromArgb(236, 72, 153), Color.FromArgb(20, 184, 166), Color.FromArgb(234, 179, 8) };

        public static GraphicsPath Round(RectangleF r, float rad)
        {
            var p = new GraphicsPath(); float d = rad * 2;
            p.AddArc(r.X, r.Y, d, d, 180, 90); p.AddArc(r.Right - d, r.Y, d, d, 270, 90);
            p.AddArc(r.Right - d, r.Bottom - d, d, d, 0, 90); p.AddArc(r.X, r.Bottom - d, d, d, 90, 90);
            p.CloseFigure(); return p;
        }
    }

    // ===================================================================== données partagées

    class Pointer
    {
        public IntPtr Device;
        public int Index;
        public Color Color;
        public double FX, FY;                 // position précise (moteur)
        public volatile int X, Y;             // position lue par le rendu
        public volatile bool IsDriver;        // a le vrai curseur Windows
        public uint Held;
        public int LastMove;
        public IntPtr FocusTop, FocusCtl;     // fenêtre / champ de cette personne
        public int ClickTick;                 // moment du dernier clic (l'activation de la fenêtre arrive juste après)
    }

    class KeyboardDev
    {
        public IntPtr Device;
        public int Index;
        public int MouseIndex;                // personne associée (0 = aucune)
        public string LastKey = ""; public int LastKeyTick;
        public char Dead;                                                     // accent en attente (^, ¨…)
        public readonly HashSet<int> CharDown = new HashSet<int>();           // touches envoyées comme caractère
        public readonly Dictionary<int, IntPtr> PostedDown = new Dictionary<int, IntPtr>(); // touches envoyées à une fenêtre
        public readonly HashSet<int> Mods = new HashSet<int>();
    }

    class PersonInfo
    {
        public int Index, Keyboard;           // Keyboard = numéro du clavier associé (0 = aucun)
        public Color Color;
        public string LastKey;
        public int LastKeyTick;
        public bool Pairing;
    }

    class UiState
    {
        public bool Active, Multi, KeysOn, Pairing;
        public int KeyboardCount;
        public List<PersonInfo> People = new List<PersonInfo>();
        public string Warning;
    }

    // ===================================================================== fil "Hooks"

    static class Hooks
    {
        public static volatile bool BlockMouse, BlockKeys;
        public static int BlockedMouse, BlockedKeys; // nombre d'événements bloqués (sécurité)
        static N.HookProc mouseProc = MouseProc, keyProc = KeyProc;
        static uint threadId;
        static Thread thread;

        public static void Start()
        {
            var ready = new ManualResetEvent(false);
            thread = new Thread(() =>
            {
                threadId = N.GetCurrentThreadId();
                IntPtr mod = N.GetModuleHandle(null);
                IntPtr hm = N.SetWindowsHookEx(14, mouseProc, mod, 0);
                IntPtr hk = N.SetWindowsHookEx(13, keyProc, mod, 0);
                ready.Set();
                N.MSG m;
                while (N.GetMessage(out m, IntPtr.Zero, 0, 0) > 0) { }
                N.UnhookWindowsHookEx(hm); N.UnhookWindowsHookEx(hk);
            }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Hooks" };
            thread.Start();
            ready.WaitOne();
        }

        public static void Stop()
        {
            BlockMouse = BlockKeys = false;
            N.PostThreadMessage(threadId, N.WM_QUIT, IntPtr.Zero, IntPtr.Zero);
            thread.Join(1000);
        }

        // Les événements physiques sont bloqués ; seuls les nôtres (injectés) passent.
        // Marque posée sur chaque touche/clic envoyé par MultiSouris (dwExtraInfo), pour savoir quand Windows l'a livré.
        public const int Magic = 0x4D534F55;
        public static int SeenOurs;   // nombre de nos touches/clics que Windows a effectivement traités

        static readonly int MouseExtraOffset = IntPtr.Size == 8 ? 24 : 20;

        static IntPtr MouseProc(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0)
            {
                if ((Marshal.ReadInt32(l, 12) & 1) == 0)
                {
                    if (BlockMouse) { Interlocked.Increment(ref BlockedMouse); return new IntPtr(1); }
                }
                else if (w.ToInt32() != 0x0200 && Marshal.ReadIntPtr(l, MouseExtraOffset) == new IntPtr(Magic))
                    Interlocked.Increment(ref SeenOurs);
            }
            return N.CallNextHookEx(IntPtr.Zero, code, w, l);
        }
        static IntPtr KeyProc(int code, IntPtr w, IntPtr l)
        {
            if (code >= 0)
            {
                if ((Marshal.ReadInt32(l, 8) & 0x10) == 0)
                {
                    if (BlockKeys) { Interlocked.Increment(ref BlockedKeys); return new IntPtr(1); }
                }
                else if (Marshal.ReadIntPtr(l, 16) == new IntPtr(Magic))
                    Interlocked.Increment(ref SeenOurs);
            }
            return N.CallNextHookEx(IntPtr.Zero, code, w, l);
        }
    }

    // ===================================================================== fil "Moteur"

    class Engine
    {
        public const int MSG_QUIT = N.WM_APP + 1, MSG_TOGGLE = N.WM_APP + 2, MSG_UPDATE = N.WM_APP + 3, MSG_PAIR = N.WM_APP + 4, MSG_PAIR_CANCEL = N.WM_APP + 5;
        const int LSHIFT = 0x2A, RSHIFT = 0x36, LCTRL = 0x1D, RCTRL = 0x11D, LALT = 0x38, RALT = 0x138, LWIN = 0x15B, RWIN = 0x15C;
        static readonly int[] ModKeys = { LSHIFT, RSHIFT, LCTRL, RCTRL, LALT, RALT, LWIN, RWIN };
        const int DriverSwitchDelay = 60;

        // Réglages (écrits par l'interface)
        public volatile bool PerKeyboard = true, ShowFrames = true, Simultaneous = true, KeepActive = true;
        public double Speed = 1.0;
        public IntPtr UiHandle;
        public event Action<UiState> Changed;

        // État lu par le rendu
        public volatile bool Multi;
        public volatile Pointer[] Snapshot = new Pointer[0];

        bool active;
        readonly Dictionary<IntPtr, Pointer> mice = new Dictionary<IntPtr, Pointer>();
        readonly List<Pointer> miceList = new List<Pointer>();
        readonly uint myPid = (uint)System.Diagnostics.Process.GetCurrentProcess().Id;
        readonly Dictionary<IntPtr, KeyboardDev> kbs = new Dictionary<IntPtr, KeyboardDev>();
        readonly List<KeyboardDev> kbList = new List<KeyboardDev>();
        readonly HashSet<int> injectedMods = new HashSet<int>();
        Pointer owner, driver, focusOwner, lastClicker; // focusOwner = personne à qui appartient la fenêtre au premier plan
        KeyboardDev directKb;                           // clavier dont les modificateurs sont appliqués à Windows
        Pointer pairTarget;                   // personne qui attend son clavier
        int rawMouse, rawKeys, lastBlockedMouse, lastBlockedKeys, lastRawMouse, lastRawKeys, mouseStrikes, keyStrikes;
        bool keysFailed; string warning;
        IntPtr buf = Marshal.AllocHGlobal(512); uint bufSize = 512;
        Rectangle[] screens; Rectangle vs; volatile bool screensDirty = true;
        int lastX = int.MinValue, lastY = int.MinValue;
        readonly N.INPUT[] one = new N.INPUT[1];
        static readonly int InputSize = Marshal.SizeOf(typeof(N.INPUT));

        MsgWindow win;
        Thread thread;

        class MsgWindow : RawWindow
        {
            readonly Engine e;
            public MsgWindow(Engine e) { this.e = e; Create(0, 0, 0, 0, new IntPtr(-3)); } // HWND_MESSAGE
            protected override bool OnMessage(IntPtr h, int msg, IntPtr w, IntPtr l, out IntPtr r) { r = IntPtr.Zero; e.OnMessage(msg, w, l); return false; }
        }
        volatile bool quit;

        public void Start()
        {
            Microsoft.Win32.SystemEvents.DisplaySettingsChanged += (s, a) => screensDirty = true;
            var ready = new ManualResetEvent(false);
            thread = new Thread(() =>
            {
                win = new MsgWindow(this);
                var dev = new[] {
                    new N.RAWINPUTDEVICE { UsagePage = 1, Usage = 2, Flags = N.RIDEV_INPUTSINK, Target = win.Handle },
                    new N.RAWINPUTDEVICE { UsagePage = 1, Usage = 6, Flags = N.RIDEV_INPUTSINK, Target = win.Handle } };
                N.RegisterRawInputDevices(dev, 2, (uint)Marshal.SizeOf(typeof(N.RAWINPUTDEVICE)));
                N.RegisterHotKey(win.Handle, 1, 0x1 | 0x2 | 0x4000, (uint)Keys.M);   // Ctrl+Alt+M
                N.SetTimer(win.Handle, new UIntPtr(1), 150, IntPtr.Zero);
                ready.Set();
                N.MSG msg;
                while (!quit && N.GetMessage(out msg, IntPtr.Zero, 0, 0) > 0) { N.TranslateMessage(ref msg); N.DispatchMessage(ref msg); }
                win.Destroy();
            }) { IsBackground = true, Priority = ThreadPriority.Highest, Name = "Moteur" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
            Pump.Until(() => ready.WaitOne(0)); // l'interface doit continuer à répondre pendant l'attente
        }

        public void Post(int msg, int arg = 0) { N.PostMessage(win.Handle, msg, new IntPtr(arg), IntPtr.Zero); }
        public void Stop() { Post(MSG_QUIT); Pump.Until(() => !thread.IsAlive, 1500); }

        void OnMessage(int msgId, IntPtr wParam, IntPtr lParam)
        {
            switch (msgId)
            {
                case N.WM_INPUT: OnRawInput(lParam); break;
                case N.WM_HOTKEY: case MSG_TOGGLE: Toggle(); break;
                case N.WM_TIMER: OnTimer(); break;
                case MSG_UPDATE: UpdateMode(); KeepActiveLook(); Notify(); break;
                case MSG_PAIR: pairTarget = PointerByIndex(wParam.ToInt32()); Notify(); break;
                case MSG_PAIR_CANCEL: pairTarget = null; Notify(); break;
                case MSG_QUIT:
                    if (active) Toggle();
                    Hooks.BlockMouse = Hooks.BlockKeys = false;
                    N.UnregisterHotKey(win.Handle, 1);
                    quit = true;
                    break;
            }
        }

        // ---------------------------------------------------------------- état général

        void Toggle()
        {
            active = !active;
            if (active) { keysFailed = false; warning = null; mouseStrikes = keyStrikes = 0; lastBlockedMouse = Hooks.BlockedMouse; lastBlockedKeys = Hooks.BlockedKeys; lastRawMouse = rawMouse; lastRawKeys = rawKeys; }
            UpdateMode();
            Notify();
        }

        // Le mode multi ne s'enclenche qu'avec au moins 2 souris ; le mode clavier qu'avec au moins 2 claviers.
        void UpdateMode()
        {
            bool multi = active && miceList.Count >= 2;
            if (multi && !Multi)
            {
                N.PT c; N.GetCursorPos(out c);
                foreach (var p in miceList) { p.FX = c.x; p.FY = c.y; p.X = c.x; p.Y = c.y; p.Held = 0; p.IsDriver = false; p.FocusTop = IntPtr.Zero; }
                owner = driver = focusOwner = null;
            }
            if (!multi && Multi)
            {
                RestoreActiveLook();
                foreach (var p in miceList) { if (p.Held != 0) ReleaseAll(p); p.IsDriver = false; }
                owner = driver = focusOwner = null;
            }
            Multi = multi;
            Hooks.BlockMouse = multi;

            bool anyPaired = false; foreach (var k in kbList) if (k.MouseIndex != 0) anyPaired = true;
            bool keys = multi && PerKeyboard && !keysFailed && kbList.Count >= 2 && anyPaired;
            if (keys != Hooks.BlockKeys)
            {
                foreach (var m in new List<int>(injectedMods)) SendKey(m, true);
                injectedMods.Clear();
                foreach (var k in kbList) { k.Mods.Clear(); k.CharDown.Clear(); k.PostedDown.Clear(); k.Dead = '\0'; }
                directKb = null;
            }
            Hooks.BlockKeys = keys;
        }

        void Notify()
        {
            var h = Changed; if (h == null) return;
            var s = new UiState { Active = active, Multi = Multi, KeysOn = Hooks.BlockKeys, Pairing = pairTarget != null, KeyboardCount = kbList.Count, Warning = warning };
            foreach (var p in miceList)
            {
                var info = new PersonInfo { Index = p.Index, Color = p.Color, Pairing = pairTarget == p };
                foreach (var k in kbList) if (k.MouseIndex == p.Index) { info.Keyboard = k.Index; info.LastKey = k.LastKey; info.LastKeyTick = k.LastKeyTick; }
                s.People.Add(info);
            }
            h(s);
        }

        // ---- Fenêtres « actives » en même temps -------------------------------------------------
        // Windows n'a qu'une vraie fenêtre active. On redessine les autres fenêtres de chaque personne
        // comme actives (barre de titre, cadre), et la vraie activation bascule instantanément à la frappe.
        IntPtr lastFg;
        readonly HashSet<IntPtr> lookedActive = new HashSet<IntPtr>();

        void KeepActiveLook()
        {
            IntPtr fg = N.GetForegroundWindow();
            var still = new HashSet<IntPtr>();
            if (KeepActive && Multi)
                foreach (var p in miceList)
                {
                    IntPtr top = p.FocusTop;
                    if (top == IntPtr.Zero || top == fg || top == UiHandle || !N.IsWindow(top) || !N.IsWindowVisible(top)) continue;
                    IntPtr r;
                    N.SendMessageTimeout(top, 0x0086, new IntPtr(1), IntPtr.Zero, 0x2, 60, out r); // WM_NCACTIVATE(actif)
                    still.Add(top);
                }
            // Les fenêtres qui ne sont plus à personne reprennent leur aspect normal.
            foreach (var h in lookedActive)
                if (!still.Contains(h) && h != fg && N.IsWindow(h)) { IntPtr r; N.SendMessageTimeout(h, 0x0086, IntPtr.Zero, IntPtr.Zero, 0x2, 60, out r); }
            lookedActive.Clear();
            foreach (var h in still) lookedActive.Add(h);
        }

        void RestoreActiveLook()
        {
            IntPtr fg = N.GetForegroundWindow();
            foreach (var h in lookedActive)
                if (h != fg && N.IsWindow(h)) { IntPtr r; N.SendMessageTimeout(h, 0x0086, IntPtr.Zero, IntPtr.Zero, 0x2, 60, out r); }
            lookedActive.Clear();
            lastFg = IntPtr.Zero;
        }

        void OnTimer()
        {
            if (Multi)
            {
                SaveFocus();
                IntPtr fg = N.GetForegroundWindow();
                if (fg != lastFg) { lastFg = fg; KeepActiveLook(); } // la fenêtre active a changé : on repeint les autres
            }

            int bm = Hooks.BlockedMouse, bk = Hooks.BlockedKeys;
            mouseStrikes = (Hooks.BlockMouse && bm != lastBlockedMouse && rawMouse == lastRawMouse) ? mouseStrikes + 1 : 0;
            keyStrikes = (Hooks.BlockKeys && bk != lastBlockedKeys && rawKeys == lastRawKeys) ? keyStrikes + 1 : 0;
            lastBlockedMouse = bm; lastBlockedKeys = bk; lastRawMouse = rawMouse; lastRawKeys = rawKeys;

            if (mouseStrikes >= 3)
            {
                warning = "Windows ne transmet pas les mouvements des souris : mode multi arrêté par sécurité.";
                active = false; UpdateMode(); Notify();
            }
            else if (keyStrikes >= 3)
            {
                keysFailed = true;
                warning = "Windows ne transmet pas les touches séparément : claviers remis en mode normal par sécurité.";
                UpdateMode(); Notify();
            }
        }

        // ---------------------------------------------------------------- entrée brute

        void OnRawInput(IntPtr hRaw)
        {
            uint hdr = (uint)(8 + 2 * IntPtr.Size), size = 0;
            N.GetRawInputData(hRaw, N.RID_INPUT, IntPtr.Zero, ref size, hdr);
            if (size > bufSize) { Marshal.FreeHGlobal(buf); buf = Marshal.AllocHGlobal((int)size); bufSize = size; }
            if (N.GetRawInputData(hRaw, N.RID_INPUT, buf, ref size, hdr) == unchecked((uint)-1)) return;
            IntPtr dev = Marshal.ReadIntPtr(buf, 8);
            if (dev == IntPtr.Zero) return; // nos propres événements injectés
            int type = Marshal.ReadInt32(buf, 0);
            if (type == 0) OnMouse(dev, (int)hdr);
            else if (type == 1) OnKey(dev, (int)hdr);
        }

        Pointer PointerByIndex(int i) { foreach (var p in miceList) if (p.Index == i) return p; return null; }

        // ---------------------------------------------------------------- souris

        void OnMouse(IntPtr dev, int o)
        {
            ushort usFlags = (ushort)Marshal.ReadInt16(buf, o);
            ushort bf = (ushort)Marshal.ReadInt16(buf, o + 4);
            short data = Marshal.ReadInt16(buf, o + 6);
            int lx = Marshal.ReadInt32(buf, o + 12), ly = Marshal.ReadInt32(buf, o + 16);

            Pointer p;
            if (!mice.TryGetValue(dev, out p))
            {
                p = new Pointer { Device = dev, Index = miceList.Count + 1 };
                p.Color = Theme.People[(p.Index - 1) % Theme.People.Length];
                N.PT c; N.GetCursorPos(out c); p.FX = p.X = c.x; p.FY = p.Y = c.y;
                mice[dev] = p; miceList.Add(p);
                Snapshot = miceList.ToArray();
                UpdateMode(); Notify();
            }

            rawMouse++;
            if ((bf & 0x0155) != 0) lastClicker = p;
            if (!Multi) return;   // une seule souris : Windows gère tout normalement

            if (lx != 0 || ly != 0)
            {
                if (screensDirty) RefreshScreens();
                double nx, ny;
                if ((usFlags & 1) != 0) { nx = vs.Left + lx * (vs.Width - 1) / 65535.0; ny = vs.Top + ly * (vs.Height - 1) / 65535.0; }
                else { nx = p.FX + lx * Speed; ny = p.FY + ly * Speed; }
                Clamp(p, ref nx, ref ny);
                p.FX = nx; p.FY = ny; p.X = (int)nx; p.Y = (int)ny;
                int now = Environment.TickCount;
                p.LastMove = now;
                if (owner == null && driver != p && (driver == null || now - driver.LastMove > DriverSwitchDelay)) SetDriver(p);
                if (driver == p) Send(p, 0, 0);
            }

            if (bf == 0) return;
            bool mayAct = owner == null || owner == p;
            Btn(p, bf, 0x0001, 0x0002, N.LDOWN, N.LUP, 0, mayAct);
            Btn(p, bf, 0x0004, 0x0008, N.RDOWN, N.RUP, 0, mayAct);
            Btn(p, bf, 0x0010, 0x0020, N.MDOWN, N.MUP, 0, mayAct);
            Btn(p, bf, 0x0040, 0x0080, N.XDOWN, N.XUP, 1, mayAct);
            Btn(p, bf, 0x0100, 0x0200, N.XDOWN, N.XUP, 2, mayAct);
            if (mayAct && (bf & 0x0C00) != 0) { SetDriver(p); Send(p, (bf & 0x0400) != 0 ? N.WHEEL : N.HWHEEL, (uint)data); }
        }

        void SetDriver(Pointer p)
        {
            if (driver == p) return;
            if (driver != null) driver.IsDriver = false;
            driver = p; p.IsDriver = true;
            Send(p, 0, 0);
        }

        void Btn(Pointer p, ushort bf, ushort rawDown, ushort rawUp, uint down, uint up, uint x, bool mayAct)
        {
            if ((bf & rawDown) != 0 && mayAct)
            {
                if (focusOwner != p) { SaveFocus(); focusOwner = p; } // le clic donne le premier plan à cette personne
                // La fenêtre de cette personne = celle sous SON clic, tout de suite (sans attendre que Windows l'active).
                IntPtr under = N.GetAncestor(N.WindowFromPoint(new N.PT { x = p.X, y = p.Y }), 2); // GA_ROOT
                uint pid;
                if (under != IntPtr.Zero && under != UiHandle && N.GetWindowThreadProcessId(under, out pid) != 0 && pid != myPid)
                {
                    if (under != p.FocusTop) p.FocusCtl = IntPtr.Zero;
                    p.FocusTop = under;
                    foreach (var o in miceList) if (o != p && o.FocusTop == under) { o.FocusTop = IntPtr.Zero; o.FocusCtl = IntPtr.Zero; } // une fenêtre = une personne
                }
                p.ClickTick = Environment.TickCount;
                foreach (var kb in kbList) if (kb.MouseIndex == p.Index && Hooks.BlockKeys) { directKb = kb; SyncMods(kb); } // Maj+clic, Ctrl+clic
                SetDriver(p);
                p.Held |= rawDown; owner = p;
                Send(p, down, x);
            }
            if ((bf & rawUp) != 0 && (p.Held & rawDown) != 0)
            {
                p.Held &= ~(uint)rawDown;
                Send(p, up, x);
                if (p.Held == 0 && owner == p) owner = null;
            }
        }

        void ReleaseAll(Pointer p)
        {
            if ((p.Held & 0x01) != 0) Send(p, N.LUP, 0);
            if ((p.Held & 0x04) != 0) Send(p, N.RUP, 0);
            if ((p.Held & 0x10) != 0) Send(p, N.MUP, 0);
            if ((p.Held & 0x40) != 0) Send(p, N.XUP, 1);
            if ((p.Held & 0x100) != 0) Send(p, N.XUP, 2);
            p.Held = 0;
        }

        void RefreshScreens()
        {
            var all = Screen.AllScreens; screens = new Rectangle[all.Length];
            for (int i = 0; i < all.Length; i++) screens[i] = all[i].Bounds;
            vs = SystemInformation.VirtualScreen; screensDirty = false;
        }

        void Clamp(Pointer p, ref double x, ref double y)
        {
            int ix = (int)Math.Floor(x), iy = (int)Math.Floor(y);
            foreach (var s in screens) if (s.Contains(ix, iy)) return;
            Rectangle b = screens[0];
            foreach (var s in screens) if (s.Contains((int)p.FX, (int)p.FY)) { b = s; break; }
            x = Math.Max(b.Left, Math.Min(b.Right - 1, x));
            y = Math.Max(b.Top, Math.Min(b.Bottom - 1, y));
        }

        // Place le vrai curseur sur cette personne et envoie l'action (un seul appel système).
        void Send(Pointer p, uint flags, uint mouseData)
        {
            if (screensDirty) RefreshScreens();
            int x = p.X, y = p.Y;
            if (flags == 0 && x == lastX && y == lastY) return;
            lastX = x; lastY = y;
            one[0].type = 0;
            one[0].mi.dx = (int)Math.Ceiling((x - vs.Left) * 65536.0 / vs.Width);
            one[0].mi.dy = (int)Math.Ceiling((y - vs.Top) * 65536.0 / vs.Height);
            one[0].mi.dwFlags = N.MOVE | N.ABSOLUTE | N.VIRTUALDESK | flags;
            one[0].mi.mouseData = mouseData;
            one[0].mi.time = 0;
            one[0].mi.extra = new IntPtr(Hooks.Magic);
            if (flags != 0) sentOurs++;          // clic / molette : on suivra sa livraison
            N.SendInput(1, one, InputSize);
        }

        // ---- Livraison : Windows traite nos touches/clics un peu après SendInput, et les donne à la fenêtre
        // active À CE MOMENT-LÀ. Avant de changer de fenêtre, on attend qu'ils soient tous livrés.
        int sentOurs;

        void WaitDelivered()
        {
            int start = Environment.TickCount;
            while (Thread.VolatileRead(ref Hooks.SeenOurs) - sentOurs < 0)
            {
                if (Environment.TickCount - start > 80) { sentOurs = Thread.VolatileRead(ref Hooks.SeenOurs); break; } // sécurité
                Thread.Sleep(0);
            }
            // Le programme de la fenêtre actuelle choisit la fenêtre cible quand IL LIT la touche (deux fenêtres Chrome
            // partagent le même fil) : on le fait répondre trois fois pour être sûr qu'il a tout lu avant la bascule.
            IntPtr fg = N.GetForegroundWindow(), r;
            if (fg != IntPtr.Zero)
                for (int i = 0; i < 3; i++) N.SendMessageTimeout(fg, 0, IntPtr.Zero, IntPtr.Zero, 0x2, 50, out r);
        }

        // ---------------------------------------------------------------- claviers

        void OnKey(IntPtr dev, int o)
        {
            ushort make = (ushort)Marshal.ReadInt16(buf, o);
            ushort kf = (ushort)Marshal.ReadInt16(buf, o + 2);
            ushort vkey = (ushort)Marshal.ReadInt16(buf, o + 6);
            bool up = (kf & 1) != 0, e0 = (kf & 2) != 0, e1 = (kf & 4) != 0;
            if (vkey == 0xFF || vkey == 0) return;

            KeyboardDev k;
            if (!kbs.TryGetValue(dev, out k))
            {
                k = new KeyboardDev { Device = dev, Index = kbList.Count + 1 };
                kbs[dev] = k; kbList.Add(k);
                UpdateMode(); Notify();
            }

            rawKeys++;

            // Association : la prochaine touche désigne le clavier de la personne choisie.
            if (pairTarget != null)
            {
                if (!up)
                {
                    foreach (var other in kbList) if (other.MouseIndex == pairTarget.Index) other.MouseIndex = 0;
                    k.MouseIndex = pairTarget.Index;
                    k.LastKey = KeyName(vkey); k.LastKeyTick = Environment.TickCount;
                    pairTarget = null;
                    UpdateMode(); Notify();
                }
                return;
            }

            if (!up && k.MouseIndex != 0) { k.LastKey = KeyName(vkey); k.LastKeyTick = Environment.TickCount; Notify(); }

            if (!Hooks.BlockKeys) return; // un seul clavier (ou mode désactivé) : Windows gère tout normalement

            int key = make | (e0 ? 0x100 : 0);
            if (vkey == 0x5B) key = LWIN; else if (vkey == 0x5C) key = RWIN;

            if (Array.IndexOf(ModKeys, key) >= 0)
            {
                if (up) k.Mods.Remove(key); else k.Mods.Add(key);
                if (k == directKb) SyncMods(k); // les autres claviers gardent leurs modificateurs pour eux
                return;
            }

            if (!up && vkey == (ushort)Keys.M && (k.Mods.Contains(LCTRL) || k.Mods.Contains(RCTRL)) && (k.Mods.Contains(LALT) || k.Mods.Contains(RALT)))
            {
                Toggle(); // Ctrl+Alt+M : arrêt d'urgence depuis n'importe quel clavier
                return;
            }

            Pointer p = PointerByIndex(k.MouseIndex);

            if (up)
            {
                IntPtr h;
                if (k.CharDown.Remove(key)) return;
                if (k.PostedDown.TryGetValue(key, out h)) { k.PostedDown.Remove(key); PostKey(h, k, vkey, key, true); return; }
                if (e1) SendKeyboard(vkey, 0, N.KEY_UP); else SendKey(key, true);
                return;
            }

            if (p != null && p != focusOwner)
            {
                // Champ de texte Windows classique : envoi direct en arrière-plan, sans changer de fenêtre.
                if (Simultaneous && CanPost(p)) { PostKeyDown(k, p, vkey, key); return; }
                // Chrome, Discord, jeux, applis modernes : la fenêtre de cette personne repasse au premier plan.
                FocusFor(p);
            }
            directKb = k;
            SyncMods(k);
            if (e1) SendKeyboard(vkey, 0, 0); else SendKey(key, false);
        }

        // Les navigateurs (Chrome, Edge), Discord et la plupart des applis modernes ignorent les touches
        // reçues en arrière-plan (vérifié) : l'envoi direct est réservé aux champs de texte classiques.
        static readonly string[] PostableClasses = { "Edit", "RichEdit20W", "RichEdit20A", "RICHEDIT50W", "Scintilla", "WindowsForms10.EDIT" };
        readonly System.Text.StringBuilder clsBuf = new System.Text.StringBuilder(256);

        bool CanPost(Pointer p)
        {
            IntPtr top = p.FocusTop, ctl = p.FocusCtl;
            if (top == IntPtr.Zero || !N.IsWindow(top) || top == N.GetForegroundWindow()) return false;
            if (ctl == IntPtr.Zero || !N.IsWindow(ctl)) return false;
            clsBuf.Length = 0; N.GetClassName(ctl, clsBuf, 256);
            string c = clsBuf.ToString();
            foreach (var pc in PostableClasses) if (c.StartsWith(pc, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        static IntPtr FocusedControl(IntPtr top)
        {
            var gti = new N.GUITHREADINFO { cbSize = (uint)Marshal.SizeOf(typeof(N.GUITHREADINFO)) };
            return N.GetGUIThreadInfo(N.GetWindowThreadProcessId(top, IntPtr.Zero), ref gti) ? gti.hwndFocus : IntPtr.Zero;
        }

        void PostKeyDown(KeyboardDev k, Pointer p, ushort vk, int key)
        {
            IntPtr target = p.FocusCtl != IntPtr.Zero && N.IsWindow(p.FocusCtl) ? p.FocusCtl : p.FocusTop;
            string text = Translate(k, vk, key, target);
            if (text != null)
            {
                bool control = text.Length == 1 && (text[0] == (char)13 || text[0] == (char)9 || text[0] == (char)8 || text[0] == (char)27);
                if (!control)
                {
                    foreach (char c in text) N.PostMessage(target, 0x0102, new IntPtr(c), KeyLParam(key, false, false)); // WM_CHAR
                    k.CharDown.Add(key);
                    return;
                }
            }
            k.PostedDown[key] = target;
            PostKey(target, k, vk, key, false);
        }

        static bool Has(KeyboardDev k, int a, int b) { return k.Mods.Contains(a) || k.Mods.Contains(b); }

        void PostKey(IntPtr target, KeyboardDev k, ushort vk, int key, bool up)
        {
            bool sys = Has(k, LALT, RALT) && !Has(k, LCTRL, RCTRL);
            int msg = up ? (sys ? 0x0105 : 0x0101) : (sys ? 0x0104 : 0x0100); // WM_(SYS)KEYUP / WM_(SYS)KEYDOWN
            N.PostMessage(target, msg, new IntPtr(vk), KeyLParam(key, up, sys));
        }

        static IntPtr KeyLParam(int key, bool up, bool alt)
        {
            uint lp = 1u | ((uint)(key & 0xFF) << 16);
            if ((key & 0x100) != 0) lp |= 1u << 24;
            if (alt) lp |= 1u << 29;
            if (up) lp |= (1u << 30) | (1u << 31);
            return new IntPtr(unchecked((int)lp));
        }

        // Caractère produit par cette touche avec les modificateurs DE CE CLAVIER et la disposition (AZERTY…)
        // de la fenêtre cible. "" = accent mort en attente, null = pas un caractère.
        readonly System.Text.StringBuilder tbuf = new System.Text.StringBuilder(8);
        string Translate(KeyboardDev k, ushort vk, int key, IntPtr target)
        {
            var ks = new byte[256];
            if (Has(k, LSHIFT, RSHIFT)) { ks[0x10] = 0x80; ks[k.Mods.Contains(RSHIFT) ? 0xA1 : 0xA0] = 0x80; }
            if (Has(k, LCTRL, RCTRL)) { ks[0x11] = 0x80; ks[k.Mods.Contains(RCTRL) ? 0xA3 : 0xA2] = 0x80; }
            if (Has(k, LALT, RALT)) { ks[0x12] = 0x80; ks[k.Mods.Contains(RALT) ? 0xA5 : 0xA4] = 0x80; }
            if ((N.GetKeyState(0x14) & 1) != 0) ks[0x14] = 0x01; // Verr. Maj
            ks[vk] = 0x80;
            IntPtr hkl = N.GetKeyboardLayout(N.GetWindowThreadProcessId(target, IntPtr.Zero));
            tbuf.Length = 0;
            int n = N.ToUnicodeEx(vk, (uint)(key & 0xFF), ks, tbuf, 8, 4, hkl); // 4 = ne pas modifier l'état du vrai clavier
            if (n < 0) { k.Dead = tbuf.Length > 0 ? tbuf[0] : '\0'; return ""; }
            if (n == 0) return null;
            string t = tbuf.ToString(0, Math.Min(n, tbuf.Length));
            if (k.Dead != '\0') { t = Compose(k.Dead, t); k.Dead = '\0'; }
            return t;
        }

        // Accents morts : ^ + e = ê, ¨ + i = ï, etc.
        static string Compose(char dead, string t)
        {
            if (t == " ") return dead.ToString();
            char comb;
            switch (dead)
            {
                case '^': comb = (char)0x0302; break;
                case '¨': comb = (char)0x0308; break;
                case '`': comb = (char)0x0300; break;
                case '´': comb = (char)0x0301; break;
                case '~': comb = (char)0x0303; break;
                case '¸': comb = (char)0x0327; break;
                default: return dead + t;
            }
            string c = (t + comb).Normalize(System.Text.NormalizationForm.FormC);
            return c.Length == 1 ? c : dead + t;
        }

        static string KeyName(ushort vk)
        {
            if (vk == 0x20) return "Espace";
            if (vk == 0x0D) return "Entrée";
            if (vk == 0x08) return "Retour";
            if (vk >= 0x30 && vk <= 0x5A) return ((char)vk).ToString();
            var n = ((Keys)vk).ToString();
            return n.Length > 8 ? n.Substring(0, 8) : n;
        }

        void SyncMods(KeyboardDev k)
        {
            foreach (var m in ModKeys)
            {
                bool want = k.Mods.Contains(m), have = injectedMods.Contains(m);
                if (want && !have) { SendKey(m, false); injectedMods.Add(m); }
                else if (!want && have) { SendKey(m, true); injectedMods.Remove(m); }
            }
        }

        void SendKey(int key, bool up)
        {
            SendKeyboard(0, (ushort)(key & 0xFF), N.KEY_SCANCODE | (up ? N.KEY_UP : 0) | ((key & 0x100) != 0 ? N.KEY_EXTENDED : 0));
        }

        void SendKeyboard(ushort vk, ushort scan, uint flags)
        {
            // KEYBDINPUT a la même disposition que le début de MOUSEINPUT : wVk+wScan -> dx, dwFlags -> dy.
            one[0].type = 1;
            one[0].mi.dx = vk | (scan << 16);
            one[0].mi.dy = (int)flags;
            one[0].mi.mouseData = 0; one[0].mi.dwFlags = 0;
            one[0].mi.time = Hooks.Magic;        // = KEYBDINPUT.dwExtraInfo (même emplacement mémoire)
            sentOurs++;
            N.SendInput(1, one, InputSize);
        }

        // ---------------------------------------------------------------- fenêtre de chaque personne

        void SaveFocus()
        {
            if (focusOwner == null) return;
            IntPtr fg = N.GetForegroundWindow();
            if (fg == IntPtr.Zero || fg == UiHandle) return;
            // Juste après un clic, Windows n'a pas encore activé la fenêtre cliquée : ne pas prendre l'ancienne pour la sienne.
            if (focusOwner.FocusTop != IntPtr.Zero && fg != focusOwner.FocusTop && Environment.TickCount - focusOwner.ClickTick < 400) return;
            if (fg != focusOwner.FocusTop)
                foreach (var o in miceList) if (o != focusOwner && o.FocusTop == fg) return; // c'est la fenêtre d'une autre personne
            var gti = new N.GUITHREADINFO { cbSize = (uint)Marshal.SizeOf(typeof(N.GUITHREADINFO)) };
            focusOwner.FocusTop = fg;
            focusOwner.FocusCtl = N.GetGUIThreadInfo(N.GetWindowThreadProcessId(fg, IntPtr.Zero), ref gti) ? gti.hwndFocus : IntPtr.Zero;
        }

        int switchOk, switchFails, lastFailNotify;

        void NotifySwitch()
        {
            if (Environment.TickCount - lastFailNotify < 1000) return;
            lastFailNotify = Environment.TickCount;
            warning = "Windows a refusé " + switchFails + " changement(s) de fenêtre sur " + (switchOk + switchFails) + ".";
            Notify();
        }

        void Vk(ushort vk, bool up)
        {
            one[0].type = 1;
            one[0].mi.dx = vk;                    // wVk (wScan = 0)
            one[0].mi.dy = (int)(up ? N.KEY_UP : 0);
            one[0].mi.mouseData = 0; one[0].mi.dwFlags = 0;
            one[0].mi.time = Hooks.Magic;
            sentOurs++;
            N.SendInput(1, one, InputSize);
        }

        // Fait passer une fenêtre au premier plan malgré le verrou de Windows.
        bool ForceForeground(IntPtr top)
        {
            if (N.GetForegroundWindow() == top) return true;
            if (N.IsIconic(top)) N.ShowWindow(top, 9); // SW_RESTORE

            // 1) s'attacher au fil de la fenêtre active + touche Alt simulée (lève le verrou de premier plan)
            IntPtr fg = N.GetForegroundWindow();
            uint me = N.GetCurrentThreadId();
            uint fgThread = fg == IntPtr.Zero ? 0 : N.GetWindowThreadProcessId(fg, IntPtr.Zero);
            bool att = fgThread != 0 && fgThread != me && !N.IsHungAppWindow(fg) && N.AttachThreadInput(me, fgThread, true);
            bool altHeld = injectedMods.Contains(LALT) || injectedMods.Contains(RALT);
            if (!altHeld) Vk(0x12, false);
            N.SetForegroundWindow(top);
            N.BringWindowToTop(top);
            if (!altHeld) { Vk(0xE8, false); Vk(0xE8, true); Vk(0x12, true); } // touche neutre : Alt seul n'ouvre pas de menu
            if (att) N.AttachThreadInput(me, fgThread, false);
            if (N.GetForegroundWindow() == top) return true;

            // 2) méthode utilisée par Alt+Tab
            N.SwitchToThisWindow(top, true);
            if (N.GetForegroundWindow() == top) return true;

            // 3) dernière tentative : s'attacher au fil de la fenêtre cible
            uint tThread = N.GetWindowThreadProcessId(top, IntPtr.Zero);
            bool att2 = tThread != me && N.AttachThreadInput(me, tThread, true);
            N.SetForegroundWindow(top);
            N.SetActiveWindow(top);
            if (att2) N.AttachThreadInput(me, tThread, false);
            return N.GetForegroundWindow() == top;
        }

        // Ne bascule que lorsqu'une AUTRE personne avait le focus : sinon on ne touche à rien.
        void FocusFor(Pointer p)
        {
            if (p == null || focusOwner == p) return;
            IntPtr top = p.FocusTop;
            // Pas encore de fenêtre (jamais cliqué) : on écrit dans la fenêtre active sans se l'approprier.
            if (top == IntPtr.Zero || !N.IsWindow(top) || N.IsHungAppWindow(top)) return;
            SaveFocus();
            focusOwner = p;

            uint me = N.GetCurrentThreadId();
            uint tThread = N.GetWindowThreadProcessId(top, IntPtr.Zero);
            WaitDelivered(); // les touches de la personne précédente doivent arriver dans SA fenêtre avant la bascule
            if (!ForceForeground(top)) { switchFails++; NotifySwitch(); }
            else { switchOk++; lastFg = top; KeepActiveLook(); } // l'ancienne fenêtre reste affichée active
            if (p.FocusCtl != IntPtr.Zero && N.IsWindow(p.FocusCtl))
            {
                var gti = new N.GUITHREADINFO { cbSize = (uint)Marshal.SizeOf(typeof(N.GUITHREADINFO)) };
                if (N.GetGUIThreadInfo(tThread, ref gti) && gti.hwndFocus != p.FocusCtl && N.AttachThreadInput(me, tThread, true))
                {
                    N.SetFocus(p.FocusCtl);
                    N.AttachThreadInput(me, tThread, false);
                }
            }
        }
    }

    // ===================================================================== fil "Rendu"

    // Fenêtre transparente par pixel, traversée par les clics.
    class LayerWindow : RawWindow
    {
        public LayerWindow(int w, int h) { Create(N.EX_OVERLAY, unchecked((int)0x80000000), w, h, IntPtr.Zero); }
        public void SetBitmap(Bitmap bmp)
        {
            IntPtr screen = N.GetDC(IntPtr.Zero), mem = N.CreateCompatibleDC(screen);
            IntPtr hb = bmp.GetHbitmap(Color.FromArgb(0)), old = N.SelectObject(mem, hb);
            var size = new N.SZ { cx = bmp.Width, cy = bmp.Height }; var src = new N.PT();
            var blend = new N.BLEND { Alpha = 255, Format = 1 };
            N.UpdateLayeredWindow(Handle, screen, IntPtr.Zero, ref size, mem, ref src, 0, ref blend, 2);
            N.SelectObject(mem, old); N.DeleteObject(hb); N.DeleteDC(mem); N.ReleaseDC(IntPtr.Zero, screen);
        }
    }

    // Bande de couleur unie (bord du cadre de fenêtre).
    class StripWindow : RawWindow
    {
        readonly Color color;
        public StripWindow(Color c)
        {
            color = c;
            Create(N.EX_OVERLAY, unchecked((int)0x80000000), 1, 1, IntPtr.Zero);
            N.SetLayeredWindowAttributes(Handle, 0, 255, 2);
        }
        protected override bool OnMessage(IntPtr h, int msg, IntPtr w, IntPtr l, out IntPtr r)
        {
            r = IntPtr.Zero;
            if (msg == N.WM_ERASEBKGND) { using (var g = Graphics.FromHdc(w)) g.Clear(color); r = new IntPtr(1); return true; }
            return false;
        }
    }

    class Overlay
    {
        class Visual
        {
            public Pointer P;
            public LayerWindow Cur;
            public Bitmap Arrow, Badge;
            public StripWindow[] Strips;
            public LayerWindow Tag;         // pastille numérotée dans le coin de la fenêtre de la personne
            public int Mode = -1, LastX = int.MinValue, LastY;
            public bool Shown, FrameShown;
            public Rectangle FrameRect;
        }

        const int Thick = 3, HotX = 2, HotY = 2;
        readonly Engine engine;
        readonly List<Visual> visuals = new List<Visual>();
        volatile bool running = true;
        Thread thread;

        public Overlay(Engine e) { engine = e; }

        public void Start()
        {
            thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.AboveNormal, Name = "Rendu" };
            thread.SetApartmentState(ApartmentState.STA);
            thread.Start();
        }
        public void Stop() { running = false; Pump.Until(() => !thread.IsAlive, 1000); }

        void Run()
        {
            int lastSlow = 0;
            while (running)
            {
                N.MSG m;
                while (N.PeekMessage(out m, IntPtr.Zero, 0, 0, 1)) { N.TranslateMessage(ref m); N.DispatchMessage(ref m); }

                var snap = engine.Snapshot;
                while (visuals.Count < snap.Length) visuals.Add(Create(snap[visuals.Count]));

                if (!engine.Multi)
                {
                    foreach (var v in visuals) HideAll(v);
                    Thread.Sleep(30);
                    continue;
                }

                // Tous les curseurs déplacés en un seul appel, une fois par image.
                IntPtr d = N.BeginDeferWindowPos(visuals.Count);
                foreach (var v in visuals)
                {
                    int mode = v.P.IsDriver ? 1 : 0;
                    if (mode != v.Mode) { v.Cur.SetBitmap(mode == 1 ? v.Badge : v.Arrow); v.Mode = mode; }
                    int x = v.P.X - HotX, y = v.P.Y - HotY;
                    if (!v.Shown)
                    {
                        N.SetWindowPos(v.Cur.Handle, N.TOPMOST, x, y, 0, 0, N.SWP_NOSIZE | N.SWP_NOACTIVATE | N.SWP_SHOWWINDOW);
                        v.Shown = true; v.LastX = x; v.LastY = y;
                    }
                    else if (x != v.LastX || y != v.LastY)
                    {
                        if (d != IntPtr.Zero) d = N.DeferWindowPos(d, v.Cur.Handle, IntPtr.Zero, x, y, 0, 0, N.SWP_NOSIZE | N.SWP_NOZORDER | N.SWP_NOACTIVATE | N.SWP_NOOWNERZORDER);
                        v.LastX = x; v.LastY = y;
                    }
                }
                if (d != IntPtr.Zero) N.EndDeferWindowPos(d);

                int now = Environment.TickCount;
                if (now - lastSlow > 150) { lastSlow = now; foreach (var v in visuals) Slow(v, snap.Length); }

                if (N.DwmFlush() != 0) Thread.Sleep(4); // attend la prochaine image de l'écran
            }
            foreach (var v in visuals) { v.Cur.Destroy(); v.Tag.Destroy(); foreach (var s in v.Strips) s.Destroy(); }
        }

        Visual Create(Pointer p)
        {
            var v = new Visual { P = p, Arrow = Draw(p, false), Badge = Draw(p, true) };
            v.Cur = new LayerWindow(v.Arrow.Width, v.Arrow.Height);
            v.Tag = new LayerWindow(v.Badge.Width, v.Badge.Height);
            v.Tag.SetBitmap(v.Badge);
            v.Strips = new StripWindow[4];
            for (int i = 0; i < 4; i++) v.Strips[i] = new StripWindow(p.Color);
            return v;
        }

        void HideAll(Visual v)
        {
            if (v.Shown) { N.SetWindowPos(v.Cur.Handle, IntPtr.Zero, 0, 0, 0, 0, N.SWP_NOSIZE | N.SWP_NOMOVE | N.SWP_NOZORDER | N.SWP_NOACTIVATE | N.SWP_HIDEWINDOW); v.Shown = false; }
            HideFrame(v);
        }

        void HideFrame(Visual v)
        {
            if (!v.FrameShown) return;
            foreach (var s in v.Strips) N.SetWindowPos(s.Handle, IntPtr.Zero, 0, 0, 0, 0, N.SWP_NOSIZE | N.SWP_NOMOVE | N.SWP_NOZORDER | N.SWP_NOACTIVATE | N.SWP_HIDEWINDOW);
            N.SetWindowPos(v.Tag.Handle, IntPtr.Zero, 0, 0, 0, 0, N.SWP_NOSIZE | N.SWP_NOMOVE | N.SWP_NOZORDER | N.SWP_NOACTIVATE | N.SWP_HIDEWINDOW);
            v.FrameShown = false;
        }

        // Toutes les 150 ms : rester au premier plan, et suivre la fenêtre active de chaque personne.
        void Slow(Visual v, int count)
        {
            if (v.Shown) N.SetWindowPos(v.Cur.Handle, N.TOPMOST, 0, 0, 0, 0, N.SWP_NOSIZE | N.SWP_NOMOVE | N.SWP_NOACTIVATE);

            IntPtr t = v.P.FocusTop;
            N.RECT r;
            if (!engine.ShowFrames || count < 2 || t == IntPtr.Zero || t == engine.UiHandle || !N.IsWindow(t) || !N.IsWindowVisible(t) || N.IsIconic(t)) { HideFrame(v); return; }
            if (N.DwmGetWindowAttribute(t, 9, out r, Marshal.SizeOf(typeof(N.RECT))) != 0) N.GetWindowRect(t, out r);
            var b = new Rectangle(r.l, r.t, r.r - r.l, r.b - r.t);
            uint fl = N.SWP_NOACTIVATE | N.SWP_SHOWWINDOW;
            if (b != v.FrameRect || !v.FrameShown)
            {
                v.FrameRect = b;
                Place(v.Strips[0], b.Left - Thick, b.Top - Thick, b.Width + 2 * Thick, Thick, fl);
                Place(v.Strips[1], b.Left - Thick, b.Bottom, b.Width + 2 * Thick, Thick, fl);
                Place(v.Strips[2], b.Left - Thick, b.Top, Thick, b.Height, fl);
                Place(v.Strips[3], b.Right, b.Top, Thick, b.Height, fl);
                // Pastille au coin haut-gauche, à l'intérieur du cadre (la pilule est à x=18, y=22 dans l'image).
                N.SetWindowPos(v.Tag.Handle, N.TOPMOST, b.Left - 18 + 6, b.Top - 22 + 6, 0, 0, N.SWP_NOSIZE | N.SWP_NOACTIVATE | N.SWP_SHOWWINDOW);
                v.FrameShown = true;
            }
            else
            {
                foreach (var s in v.Strips) N.SetWindowPos(s.Handle, N.TOPMOST, 0, 0, 0, 0, N.SWP_NOSIZE | N.SWP_NOMOVE | N.SWP_NOACTIVATE);
                N.SetWindowPos(v.Tag.Handle, N.TOPMOST, 0, 0, 0, 0, N.SWP_NOSIZE | N.SWP_NOMOVE | N.SWP_NOACTIVATE);
            }
        }

        static void Place(StripWindow s, int x, int y, int w, int h, uint fl)
        {
            N.SetWindowPos(s.Handle, N.TOPMOST, x, y, Math.Max(1, w), Math.Max(1, h), fl);
            N.InvalidateRect(s.Handle, IntPtr.Zero, true);
        }

        // Curseur lisse : flèche colorée, contour blanc, ombre douce et pastille numérotée.
        static Bitmap Draw(Pointer p, bool badgeOnly)
        {
            var bmp = new Bitmap(48, 44, PixelFormat.Format32bppArgb);
            using (var g = Graphics.FromImage(bmp))
            {
                g.SmoothingMode = SmoothingMode.AntiAlias;
                g.TextRenderingHint = TextRenderingHint.AntiAliasGridFit;
                g.Clear(Color.Transparent);
                if (!badgeOnly)
                {
                    PointF[] a = { new PointF(2, 2), new PointF(2, 22), new PointF(7.5f, 17), new PointF(11, 25), new PointF(14.5f, 23.5f), new PointF(11, 15.5f), new PointF(18, 15.5f) };
                    using (var path = new GraphicsPath())
                    {
                        path.AddPolygon(a);
                        using (var sh = (GraphicsPath)path.Clone())
                        {
                            var mx = new Matrix(); mx.Translate(1.5f, 2f); sh.Transform(mx);
                            using (var b = new SolidBrush(Color.FromArgb(90, 0, 0, 0))) g.FillPath(b, sh);
                        }
                        using (var b = new SolidBrush(p.Color)) g.FillPath(b, path);
                        using (var pen = new Pen(Color.White, 1.6f) { LineJoin = LineJoin.Round }) g.DrawPath(pen, path);
                    }
                }
                var pill = new RectangleF(18, 22, 22, 17);
                using (var sh = Theme.Round(new RectangleF(pill.X + 1, pill.Y + 1.5f, pill.Width, pill.Height), 8.5f))
                using (var b = new SolidBrush(Color.FromArgb(80, 0, 0, 0))) g.FillPath(b, sh);
                using (var path = Theme.Round(pill, 8.5f))
                {
                    using (var b = new SolidBrush(p.Color)) g.FillPath(b, path);
                    using (var pen = new Pen(Color.White, 1.4f)) g.DrawPath(pen, path);
                }
                using (var f = new Font("Segoe UI", 8.5f, FontStyle.Bold))
                using (var sf = new StringFormat { Alignment = StringAlignment.Center, LineAlignment = StringAlignment.Center })
                    g.DrawString(p.Index.ToString(), f, Brushes.White, new RectangleF(pill.X, pill.Y + 0.5f, pill.Width, pill.Height), sf);
            }
            return bmp;
        }
    }

    // ===================================================================== interface

    class FlatBtn : Button
    {
        public FlatBtn(Color back)
        {
            FlatStyle = FlatStyle.Flat; FlatAppearance.BorderSize = 0; BackColor = back; ForeColor = Color.White;
            Cursor = Cursors.Hand; Font = new Font("Segoe UI Semibold", 10f);
        }
        protected override bool ShowFocusCues { get { return false; } }
    }

    class Switch : CheckBox
    {
        public Switch(string text) { Text = text; Checked = true; Height = 28; Cursor = Cursors.Hand; ForeColor = Theme.Text; Font = new Font("Segoe UI", 9.5f); DoubleBuffered = true; }
        protected override void OnCheckedChanged(EventArgs e) { base.OnCheckedChanged(e); Invalidate(); }
        protected override void OnPaint(PaintEventArgs e)
        {
            var g = e.Graphics; g.Clear(Theme.Bg); g.SmoothingMode = SmoothingMode.AntiAlias;
            var track = new RectangleF(1, (Height - 18) / 2f, 34, 18);
            using (var path = Theme.Round(track, 9)) using (var b = new SolidBrush(Checked ? Theme.Accent : Theme.Border)) g.FillPath(b, path);
            g.FillEllipse(Brushes.White, Checked ? track.Right - 16 : track.X + 2, track.Y + 2, 14, 14);
            TextRenderer.DrawText(g, Text, Font, new Rectangle(44, 0, Width - 44, Height), ForeColor, TextFormatFlags.VerticalCenter | TextFormatFlags.Left);
        }
    }

    // Carte d'une personne : couleur, souris, clavier associé et dernière touche reçue.
    class PersonCard : Control
    {
        public PersonInfo Info;
        public readonly FlatBtn Button = new FlatBtn(Theme.Accent);
        public PersonCard()
        {
            DoubleBuffered = true; BackColor = Theme.Bg; Height = 66; Font = new Font("Segoe UI", 9.5f);
            Button.Font = new Font("Segoe UI Semibold", 9f);
            Controls.Add(Button);
        }
        protected override void OnResize(EventArgs e) { base.OnResize(e); Button.SetBounds(Width - 150, 17, 138, 32); }

        public void SetInfo(PersonInfo i)
        {
            Info = i;
            if (i.Pairing) { Button.Text = "Annuler"; Button.BackColor = Theme.Border; }
            else if (i.Keyboard == 0) { Button.Text = "Choisir son clavier"; Button.BackColor = Theme.Accent; }
            else { Button.Text = "Changer de clavier"; Button.BackColor = Theme.Border; }
            Invalidate();
        }

        protected override void OnPaint(PaintEventArgs e)
        {
            if (Info == null) return;
            var g = e.Graphics; g.SmoothingMode = SmoothingMode.AntiAlias; g.Clear(Theme.Bg);
            var card = new RectangleF(0.5f, 0.5f, Width - 1, Height - 1);
            using (var path = Theme.Round(card, 10))
            {
                using (var b = new SolidBrush(Theme.Card)) g.FillPath(b, path);
                using (var pen = new Pen(Info.Pairing ? Theme.Accent : Theme.Border, Info.Pairing ? 2 : 1)) g.DrawPath(pen, path);
            }
            using (var b = new SolidBrush(Info.Color)) g.FillEllipse(b, 14, 15, 36, 36);
            using (var f = new Font("Segoe UI", 12f, FontStyle.Bold))
                TextRenderer.DrawText(g, Info.Index.ToString(), f, new Rectangle(14, 15, 36, 36), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);

            using (var f = new Font("Segoe UI Semibold", 10.5f))
                TextRenderer.DrawText(g, "Personne " + Info.Index, f, new Point(62, 12), Theme.Text);

            string line; Color col = Theme.Muted;
            if (Info.Pairing) { line = "Tapez sur son clavier…"; col = Theme.Accent; }
            else if (Info.Keyboard == 0) line = "Souris ✓   ·   pas de clavier";
            else
            {
                line = "Souris ✓   ·   Clavier " + Info.Keyboard + " ✓";
                col = Theme.On;
            }
            TextRenderer.DrawText(g, line, Font, new Rectangle(62, 34, Width - 150 - 70, 22), col, TextFormatFlags.EndEllipsis | TextFormatFlags.VerticalCenter);

            // Petit témoin : dernière touche reçue de ce clavier (s'allume quand on tape).
            if (!Info.Pairing && Info.Keyboard != 0 && !string.IsNullOrEmpty(Info.LastKey))
            {
                bool fresh = Environment.TickCount - Info.LastKeyTick < 700;
                var sz = TextRenderer.MeasureText(Info.LastKey, Font);
                var r = new RectangleF(150, 11, sz.Width + 12, 21);
                using (var path = Theme.Round(r, 5))
                using (var b = new SolidBrush(fresh ? Info.Color : Theme.Border)) g.FillPath(b, path);
                TextRenderer.DrawText(g, Info.LastKey, Font, Rectangle.Round(r), Color.White, TextFormatFlags.HorizontalCenter | TextFormatFlags.VerticalCenter);
            }
        }
    }

    class MainForm : Form
    {
        readonly Engine engine = new Engine();
        Overlay overlay;
        readonly FlatBtn btn = new FlatBtn(Theme.Accent);
        readonly Label status = new Label();
        readonly Label warning = new Label();
        readonly Switch perKeyboard = new Switch("Un clavier par personne");
        readonly Switch showFrames = new Switch("Cadre coloré autour de la fenêtre de chacun");
        readonly Switch simultaneous = new Switch("Envoi en arrière-plan (applis classiques)");
        readonly Switch keepActive = new Switch("Fenêtres de chacun affichées actives en même temps");
        readonly TrackBar speedBar = new TrackBar();
        readonly Label speedLabel = new Label();
        readonly Panel people = new Panel();
        readonly Label peopleHelp = new Label();
        readonly List<PersonCard> cards = new List<PersonCard>();
        readonly System.Windows.Forms.Timer blink = new System.Windows.Forms.Timer { Interval = 120 };
        UiState last = new UiState();

        public MainForm()
        {
            Text = "MultiSouris";
            ClientSize = new Size(440, 760);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            BackColor = Theme.Bg; ForeColor = Theme.Text;
            Font = new Font("Segoe UI", 9.5f);

            var title = new Label { Text = "MultiSouris", Font = new Font("Segoe UI Semibold", 18f), ForeColor = Theme.Text, AutoSize = true, Location = new Point(18, 14) };
            var sub = new Label { Text = "Plusieurs personnes sur le même PC, chacune sa souris et son clavier.", ForeColor = Theme.Muted, AutoSize = true, Location = new Point(20, 52) };
            status.SetBounds(20, 80, 400, 22);
            btn.SetBounds(18, 106, 404, 46); btn.Click += (s, e) => engine.Post(Engine.MSG_TOGGLE);
            var hint = new Label { Text = "Arrêt d'urgence depuis n'importe quel clavier :  Ctrl + Alt + M", ForeColor = Theme.Muted, AutoSize = true, Location = new Point(20, 158) };

            var hp = new Label { Text = "PERSONNES", ForeColor = Theme.Muted, Font = new Font("Segoe UI Semibold", 8.5f), AutoSize = true, Location = new Point(20, 190) };
            peopleHelp.SetBounds(20, 210, 400, 40); peopleHelp.ForeColor = Theme.Muted;
            people.SetBounds(18, 252, 404, 290); people.AutoScroll = true; people.BackColor = Theme.Bg;

            warning.SetBounds(20, 548, 400, 36); warning.ForeColor = Theme.Wait;

            perKeyboard.SetBounds(18, 586, 404, 28);
            perKeyboard.CheckedChanged += (s, e) => { engine.PerKeyboard = perKeyboard.Checked; engine.Post(Engine.MSG_UPDATE); };
            showFrames.SetBounds(18, 616, 404, 28);
            showFrames.CheckedChanged += (s, e) => engine.ShowFrames = showFrames.Checked;
            simultaneous.SetBounds(18, 646, 404, 28);
            simultaneous.CheckedChanged += (s, e) => engine.Simultaneous = simultaneous.Checked;
            keepActive.SetBounds(18, 676, 404, 28);
            keepActive.CheckedChanged += (s, e) => { engine.KeepActive = keepActive.Checked; engine.Post(Engine.MSG_UPDATE); };
            speedLabel.SetBounds(20, 712, 160, 20);
            speedBar.SetBounds(180, 708, 246, 36); speedBar.Minimum = 2; speedBar.Maximum = 40; speedBar.Value = 10; speedBar.TickStyle = TickStyle.None;
            speedBar.BackColor = Theme.Bg; speedBar.ValueChanged += (s, e) => UpdateSpeed();

            Controls.AddRange(new Control[] { title, sub, status, btn, hint, hp, peopleHelp, people, warning, perKeyboard, showFrames, simultaneous, keepActive, speedLabel, speedBar });
            blink.Tick += (s, e) => { foreach (var c in cards) c.Invalidate(); };
            blink.Start();
            UpdateSpeed();
            Apply(last);
        }

        void UpdateSpeed() { engine.Speed = speedBar.Value / 10.0; speedLabel.Text = "Vitesse :  x" + engine.Speed.ToString("0.0"); }

        void Apply(UiState s)
        {
            last = s;
            if (!s.Active) { status.Text = "○  Arrêté"; status.ForeColor = Theme.Muted; }
            else if (!s.Multi) { status.Text = "●  En attente d'une 2e souris : bougez-la"; status.ForeColor = Theme.Wait; }
            else { status.Text = "●  Actif" + (s.KeysOn ? " — souris et claviers séparés" : " — souris séparées"); status.ForeColor = Theme.On; }
            btn.Text = s.Active ? "Arrêter" : "Démarrer";
            btn.BackColor = s.Active ? Theme.Stop : Theme.Accent;

            if (s.People.Count == 0)
                peopleHelp.Text = "Bougez chaque souris : chacune devient une personne.";
            else if (s.Pairing)
                peopleHelp.Text = "Appuyez sur n'importe quelle touche du clavier de cette personne.";
            else
                peopleHelp.Text = "Pour chaque personne, cliquez « Choisir son clavier » puis tapez une touche sur SON clavier. (" + s.KeyboardCount + " clavier(s) détecté(s))";
            warning.Text = s.Warning ?? "";

            while (cards.Count < s.People.Count)
            {
                var c = new PersonCard { Width = people.ClientSize.Width - 4, Left = 0, Top = cards.Count * 72 };
                c.Button.Click += (o, e) =>
                {
                    if (c.Info == null) return;
                    if (c.Info.Pairing) engine.Post(Engine.MSG_PAIR_CANCEL);
                    else engine.Post(Engine.MSG_PAIR, c.Info.Index);
                };
                cards.Add(c); people.Controls.Add(c);
            }
            for (int i = 0; i < cards.Count; i++) cards[i].SetInfo(s.People[i]);
        }

        protected override void OnHandleCreated(EventArgs e)
        {
            base.OnHandleCreated(e);
            int dark = 1; N.DwmSetWindowAttribute(Handle, 20, ref dark, 4);
            engine.UiHandle = Handle;
            engine.Changed += st => { try { BeginInvoke((Action)(() => Apply(st))); } catch { } };
            Hooks.Start();
            engine.Start();
            overlay = new Overlay(engine);
            overlay.Start();
        }

        protected override void OnFormClosing(FormClosingEventArgs e)
        {
            engine.Stop();
            overlay.Stop();
            Hooks.Stop();
            base.OnFormClosing(e);
        }
    }

    static class Program
    {
        [STAThread]
        static void Main()
        {
            N.SetProcessDPIAware();
            N.SystemParametersInfo(0x57, 0, IntPtr.Zero, 0); // répare un curseur rendu invisible par la 1re version
            try { Process.GetCurrentProcess().PriorityClass = ProcessPriorityClass.High; } catch { }
            Application.EnableVisualStyles();
            Application.SetCompatibleTextRenderingDefault(false);
            Application.ThreadException += (s, e) => MessageBox.Show(e.Exception.Message, "MultiSouris");

            // Verrou de premier plan : au lancement, MultiSouris est au premier plan, donc Windows l'autorise à
            // mettre ce délai à 0 (= il pourra changer de fenêtre active). Non enregistré : restauré à la fermeture.
            int oldLock = 200000;
            N.SystemParametersInfoGet(0x2000, 0, ref oldLock, 0);                 // SPI_GETFOREGROUNDLOCKTIMEOUT
            N.SystemParametersInfo(0x2001, 0, IntPtr.Zero, 2);                     // SPI_SETFOREGROUNDLOCKTIMEOUT = 0
            try { Application.Run(new MainForm()); }
            finally { N.SystemParametersInfo(0x2001, 0, new IntPtr(oldLock), 2); } // remet la valeur d'origine
        }
    }
}
