// What Windows gives: microphone, headphones, the talk key, and a place for the settings.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using System.Threading;

namespace RadioBridge
{
    // Sound devices by their old and simple functions (winmm), which every Windows has.
    static class Wave
    {
        public const int Done = 1, Event = 0x50000;

        [StructLayout(LayoutKind.Sequential, Pack = 1)]
        public struct Kind { public ushort Tag, Channels; public uint Rate, Bytes; public ushort Block, Bits, More; }
        [StructLayout(LayoutKind.Sequential)]
        public struct Head { public IntPtr Data; public uint Length, Got; public IntPtr User; public uint Flags, Loops; public IntPtr Next, Kept; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct InCaps { public ushort Maker, Product; public uint Driver; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public uint Formats; public ushort Channels, Kept; }
        [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
        public struct OutCaps { public ushort Maker, Product; public uint Driver; [MarshalAs(UnmanagedType.ByValTStr, SizeConst = 32)] public string Name; public uint Formats; public ushort Channels, Kept; public uint Support; }

        [DllImport("winmm.dll")] public static extern uint waveInGetNumDevs();
        [DllImport("winmm.dll")] public static extern uint waveOutGetNumDevs();
        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "waveInGetDevCapsW")] public static extern uint waveInGetDevCaps(IntPtr id, out InCaps caps, uint size);
        [DllImport("winmm.dll", CharSet = CharSet.Unicode, EntryPoint = "waveOutGetDevCapsW")] public static extern uint waveOutGetDevCaps(IntPtr id, out OutCaps caps, uint size);
        [DllImport("winmm.dll")] public static extern uint waveInOpen(out IntPtr handle, IntPtr id, ref Kind kind, IntPtr call, IntPtr user, uint flags);
        [DllImport("winmm.dll")] public static extern uint waveInPrepareHeader(IntPtr handle, IntPtr head, uint size);
        [DllImport("winmm.dll")] public static extern uint waveInUnprepareHeader(IntPtr handle, IntPtr head, uint size);
        [DllImport("winmm.dll")] public static extern uint waveInAddBuffer(IntPtr handle, IntPtr head, uint size);
        [DllImport("winmm.dll")] public static extern uint waveInStart(IntPtr handle);
        [DllImport("winmm.dll")] public static extern uint waveInReset(IntPtr handle);
        [DllImport("winmm.dll")] public static extern uint waveInClose(IntPtr handle);
        [DllImport("winmm.dll")] public static extern uint waveOutOpen(out IntPtr handle, IntPtr id, ref Kind kind, IntPtr call, IntPtr user, uint flags);
        [DllImport("winmm.dll")] public static extern uint waveOutPrepareHeader(IntPtr handle, IntPtr head, uint size);
        [DllImport("winmm.dll")] public static extern uint waveOutUnprepareHeader(IntPtr handle, IntPtr head, uint size);
        [DllImport("winmm.dll")] public static extern uint waveOutWrite(IntPtr handle, IntPtr head, uint size);
        [DllImport("winmm.dll")] public static extern uint waveOutReset(IntPtr handle);
        [DllImport("winmm.dll")] public static extern uint waveOutClose(IntPtr handle);

        public static Kind Ours { get { return new Kind { Tag = 1, Channels = 1, Rate = Format.Rate, Bytes = Format.Rate * 2, Block = 2, Bits = 16 }; } }
    }

    // A microphone or headphones. frame: called every 20 ms, on a thread of its own, with sound to read or to fill.
    public sealed class Device : IDisposable
    {
        const int Buffers = 4;
        readonly bool input;
        readonly Action<float[]> frame;
        readonly AutoResetEvent ready = new AutoResetEvent(false);
        readonly Thread thread;
        volatile bool stopping;
        IntPtr handle;
        public readonly bool Works;
        public volatile bool Gone; // unplugged, for example

        public static uint Count(bool input) { return input ? Wave.waveInGetNumDevs() : Wave.waveOutGetNumDevs(); }

        public static List<string> Names(bool input)
        {
            var found = new List<string>();
            uint count = Count(input);
            for (uint i = 0; i < count; i++)
            {
                Wave.InCaps a;
                Wave.OutCaps b;
                if (input) found.Add(Wave.waveInGetDevCaps((IntPtr)i, out a, (uint)Marshal.SizeOf(typeof(Wave.InCaps))) == 0 ? a.Name : "?");
                else found.Add(Wave.waveOutGetDevCaps((IntPtr)i, out b, (uint)Marshal.SizeOf(typeof(Wave.OutCaps))) == 0 ? b.Name : "?");
            }
            return found;
        }

        // name: one of Names, or "" for the one that Windows has chosen.
        public Device(bool input, string name, Action<float[]> frame)
        {
            this.input = input;
            this.frame = frame;
            int id = name == "" ? -1 : Names(input).IndexOf(name);
            var kind = Wave.Ours;
            var call = ready.SafeWaitHandle.DangerousGetHandle();
            Works = (input ? Wave.waveInOpen(out handle, (IntPtr)id, ref kind, call, IntPtr.Zero, Wave.Event) : Wave.waveOutOpen(out handle, (IntPtr)id, ref kind, call, IntPtr.Zero, Wave.Event)) == 0;
            if (!Works) return;
            thread = new Thread(Run) { IsBackground = true, Priority = ThreadPriority.Highest, Name = input ? "microphone" : "headphones" };
            thread.Start();
        }

        void Run()
        {
            int size = Marshal.SizeOf(typeof(Wave.Head)), flags = (int)Marshal.OffsetOf(typeof(Wave.Head), "Flags"), bytes = Format.Frame * 2;
            var heads = new IntPtr[Buffers];
            var data = new IntPtr[Buffers];
            var room = new short[Format.Frame];
            var sound = new float[Format.Frame];
            for (int i = 0; i < Buffers; i++)
            {
                data[i] = Marshal.AllocHGlobal(bytes);
                heads[i] = Marshal.AllocHGlobal(size);
                Marshal.Copy(room, 0, data[i], room.Length);
                Marshal.StructureToPtr(new Wave.Head { Data = data[i], Length = (uint)bytes }, heads[i], false);
                if (input) { Wave.waveInPrepareHeader(handle, heads[i], (uint)size); Wave.waveInAddBuffer(handle, heads[i], (uint)size); }
                else { Wave.waveOutPrepareHeader(handle, heads[i], (uint)size); Wave.waveOutWrite(handle, heads[i], (uint)size); }
            }
            if (input) Wave.waveInStart(handle);
            int next = 0, last = Environment.TickCount;
            while (!stopping)
            {
                if ((Marshal.ReadInt32(heads[next], flags) & Wave.Done) == 0)
                {
                    ready.WaitOne(100);
                    if (unchecked(Environment.TickCount - last) > 3000) { Gone = true; break; }
                    continue;
                }
                last = Environment.TickCount;
                uint wrong;
                if (input)
                {
                    Marshal.Copy(data[next], room, 0, room.Length);
                    for (int i = 0; i < room.Length; i++) sound[i] = room[i] / 32768f;
                    Marshal.WriteInt32(heads[next], flags, Marshal.ReadInt32(heads[next], flags) & ~Wave.Done);
                    wrong = Wave.waveInAddBuffer(handle, heads[next], (uint)size);
                    frame(sound);
                }
                else
                {
                    frame(sound);
                    for (int i = 0; i < room.Length; i++) room[i] = (short)Math.Max(-32768, Math.Min(32767, sound[i] * 32767));
                    Marshal.Copy(room, 0, data[next], room.Length);
                    wrong = Wave.waveOutWrite(handle, heads[next], (uint)size);
                }
                if (wrong != 0) { Gone = true; break; }
                next = (next + 1) % Buffers;
            }
            if (input) Wave.waveInReset(handle); else Wave.waveOutReset(handle);
            for (int i = 0; i < Buffers; i++)
            {
                if (input) Wave.waveInUnprepareHeader(handle, heads[i], (uint)size); else Wave.waveOutUnprepareHeader(handle, heads[i], (uint)size);
                Marshal.FreeHGlobal(heads[i]);
                Marshal.FreeHGlobal(data[i]);
            }
            if (input) Wave.waveInClose(handle); else Wave.waveOutClose(handle);
        }

        public void Dispose()
        {
            stopping = true;
            ready.Set();
            if (thread != null && thread != Thread.CurrentThread) thread.Join(2000);
        }
    }

    // The key, mouse button or stick button that is held to talk: "key 17" or "stick 0 3". Only that one is looked at.
    public static class TalkKey
    {
        [StructLayout(LayoutKind.Sequential)]
        struct Stick { public uint Size, Flags, X, Y, Z, R, U, V, Buttons, Number, Hat, Kept1, Kept2; }
        [DllImport("user32.dll")] static extern short GetAsyncKeyState(int key);
        [DllImport("user32.dll")] static extern uint MapVirtualKey(uint key, uint kind);
        [DllImport("user32.dll", CharSet = CharSet.Unicode)] static extern int GetKeyNameText(int code, StringBuilder name, int size);
        [DllImport("winmm.dll")] static extern uint joyGetPosEx(uint id, ref Stick stick);

        static uint Buttons(uint stick)
        {
            var now = new Stick { Size = (uint)Marshal.SizeOf(typeof(Stick)), Flags = 0x80 }; // only the buttons
            return joyGetPosEx(stick, ref now) == 0 ? now.Buttons : 0;
        }

        public static bool Held(string what)
        {
            var parts = what.Split(' ');
            int a, b;
            if (parts.Length < 2 || !int.TryParse(parts[1], out a)) return false;
            if (parts[0] == "key") return (GetAsyncKeyState(a) & 0x8000) != 0;
            return parts.Length == 3 && int.TryParse(parts[2], out b) && b >= 0 && b < 32 && (Buttons((uint)a) & 1u << b) != 0;
        }

        // Everything that is down now. Only used while the player chooses a key.
        public static List<string> Down()
        {
            var found = new List<string>();
            for (int key = 2; key < 255; key++) // 1 is the left mouse button, which presses our own buttons
            {
                if (key == 16 || key == 17 || key == 18) continue; // both sides of Shift, Ctrl and Alt have numbers of their own
                if ((GetAsyncKeyState(key) & 0x8000) != 0) found.Add("key " + key);
            }
            for (uint stick = 0; stick < 16; stick++)
            {
                uint down = Buttons(stick);
                for (int i = 0; i < 32 && down != 0; i++) if ((down & 1u << i) != 0) found.Add("stick " + stick + " " + i);
            }
            return found;
        }

        public static string Words(string what)
        {
            var parts = what.Split(' ');
            int a, b;
            if (parts.Length == 3 && int.TryParse(parts[1], out a) && int.TryParse(parts[2], out b)) return "Stick " + (a + 1) + ", button " + (b + 1);
            if (parts.Length != 2 || !int.TryParse(parts[1], out a)) return "none";
            var mouse = new Dictionary<int, string> { { 2, "Right mouse button" }, { 4, "Middle mouse button" }, { 5, "Mouse button 4 (back)" }, { 6, "Mouse button 5 (forward)" } };
            if (mouse.ContainsKey(a)) return mouse[a];
            var name = new StringBuilder(64);
            uint code = MapVirtualKey((uint)a, 4); // with E0 for the keys on the right
            return code != 0 && GetKeyNameText((int)((code & 0xff) << 16 | ((code & 0xe000) != 0 ? 1u << 24 : 0)), name, name.Capacity) > 0 ? name.ToString() : "Key " + a;
        }
    }

    // One small file of "name=value" lines in %APPDATA%\RadioBridge. The key of the sign-in is locked with the Windows account (DPAPI).
    public sealed class Settings
    {
        readonly string file;
        readonly Dictionary<string, string> values = new Dictionary<string, string>();

        public Settings(string folder)
        {
            file = Path.Combine(folder, "settings.txt");
            try
            {
                if (!File.Exists(file)) return;
                foreach (var line in File.ReadAllLines(file))
                {
                    int at = line.IndexOf('=');
                    if (at > 0) values[line.Substring(0, at)] = line.Substring(at + 1);
                }
            }
            catch (IOException) { }
            catch (UnauthorizedAccessException) { }
        }

        public string this[string name]
        {
            get { string found; return values.TryGetValue(name, out found) ? found : ""; }
            set
            {
                if (this[name] == value) return;
                values[name] = value.Replace("\r", " ").Replace("\n", " ");
                try
                {
                    Directory.CreateDirectory(Path.GetDirectoryName(file));
                    var lines = new List<string>();
                    foreach (var one in values) if (one.Value != "") lines.Add(one.Key + "=" + one.Value);
                    File.WriteAllLines(file, lines);
                }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        public double Number(string name, double otherwise)
        {
            double found;
            return double.TryParse(this[name], NumberStyles.Float, CultureInfo.InvariantCulture, out found) ? found : otherwise;
        }
        public void SetNumber(string name, double value) { this[name] = value.ToString(CultureInfo.InvariantCulture); }

        public string Secret
        {
            get
            {
                try { return this["key"] == "" ? "" : Encoding.UTF8.GetString(ProtectedData.Unprotect(Convert.FromBase64String(this["key"]), null, DataProtectionScope.CurrentUser)); }
                catch (CryptographicException) { return ""; }
                catch (FormatException) { return ""; }
            }
            set { this["key"] = value == "" ? "" : Convert.ToBase64String(ProtectedData.Protect(Encoding.UTF8.GetBytes(value), null, DataProtectionScope.CurrentUser)); }
        }
    }
}
