// The radio itself: what the server says, what goes out while the talk key is held, and what is heard. No window and no devices here.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using System.Web.Script.Serialization;

namespace RadioBridge
{
    // A frequency that can be chosen, and whose it is.
    public sealed class Near { public string Frequency = "", Name = ""; }

    // What the server last said about this player.
    public sealed class You
    {
        public string Kind = "none", Name = "", Says = "";
        public string[] Rx = new string[0], Tx = new string[0];
        public Dictionary<int, double> Loud = new Dictionary<int, double>(); // how far an aircraft's radios are turned up, by frequency in kHz
        public bool IsController { get { return Kind == "controller"; } }
    }

    public sealed class Radio
    {
        public readonly Mixer Mixer = new Mixer();
        public Action<byte[], bool> Send = delegate { }; // data, and whether it is text
        public event Action Changed = delegate { };
        readonly Coder coder = new Coder();
        readonly JavaScriptSerializer json = new JavaScriptSerializer();
        volatile You you = new You();
        volatile List<Near> near = new List<Near>();
        volatile List<Atis> atis = new List<Atis>();
        readonly HashSet<string> wanted = new HashSet<string>(); // airports whose ATIS the player has switched on
        string post = ""; // the position they did it at
        public readonly Announcer Announcer;
        public readonly Texts Texts;
        volatile string end = "";
        volatile bool stuck, talking;
        ushort number;
        double level;

        public Radio() : this(Voice.Read) { }
        // read: makes sound of words.
        public Radio(Func<string, float[]> read)
        {
            Announcer = new Announcer(data => Send(data, false), read);
            Texts = new Texts(words => Send(Encoding.UTF8.GetBytes(new JavaScriptSerializer().Serialize(words)), true), Mixer, () => you);
            // Windows makes ready what it has not used before, which takes most of a second. Now, and not during somebody's first words.
            new System.Threading.Thread(() =>
            {
                var ready = new Speaker();
                var first = new Coder();
                for (int i = 0; i < 6; i++) ready.Put(first.Encode(new float[Format.Frame]));
                var frame = new float[Format.Frame];
                while (ready.Next(frame, true)) { }
            }) { IsBackground = true }.Start();
        }

        public You You { get { return you; } }
        public List<Near> Near { get { return near; } }
        public List<Atis> Atis { get { return atis; } } // those that this controller may broadcast
        // Why the server has ended it: "", "members", "blocked", "elsewhere", with the words for the player.
        public string End { get { return end; } }
        public string EndWords = "";
        public bool Stuck { get { return stuck; } }
        public bool Talking { get { return talking; } }
        public double Level { get { return level; } } // of the microphone, from 0 to 1

        public static int Khz(string frequency)
        {
            double mhz;
            return double.TryParse(frequency, NumberStyles.AllowDecimalPoint, CultureInfo.InvariantCulture, out mhz) ? (int)Math.Round(mhz * 1000) : 0;
        }
        public static string Mhz(int khz) { return (khz / 1000).ToString(CultureInfo.InvariantCulture) + "." + (khz % 1000).ToString("000", CultureInfo.InvariantCulture); }

        static string Text(Dictionary<string, object> from, string key) { object found; return from.TryGetValue(key, out found) && found != null ? Convert.ToString(found, CultureInfo.InvariantCulture) : ""; }
        static string[] List(Dictionary<string, object> from, string key)
        {
            object found;
            var list = new List<string>();
            var all = from.TryGetValue(key, out found) ? found as System.Collections.IEnumerable : null;
            if (all != null && !(found is string)) foreach (var one in all) list.Add(Convert.ToString(one, CultureInfo.InvariantCulture));
            return list.ToArray();
        }

        static Dictionary<int, double> Volumes(Dictionary<string, object> about)
        {
            object found;
            var all = new Dictionary<int, double>();
            var said = about.TryGetValue("loud", out found) ? found as Dictionary<string, object> : null;
            double share;
            if (said != null) foreach (var one in said) if (double.TryParse(Convert.ToString(one.Value, CultureInfo.InvariantCulture), NumberStyles.Float, CultureInfo.InvariantCulture, out share)) all[Khz(one.Key)] = Math.Max(0, Math.Min(1, share));
            return all;
        }

        // A new connection: nothing from the last one counts any more.
        public void Begin()
        {
            end = EndWords = "";
            stuck = false;
            you = new You();
            near = new List<Near>();
            atis = new List<Atis>();
            Announcer.Set(atis);
            Mixer.Forget();
            Mixer.SetTurned(you.Loud);
            Changed();
        }

        public void HearText(string text)
        {
            Dictionary<string, object> said;
            try { said = json.DeserializeObject(text) as Dictionary<string, object>; }
            catch (ArgumentException) { return; }
            if (said == null) return;
            object inside;
            if (said.TryGetValue("you", out inside) && inside is Dictionary<string, object>)
            {
                var about = (Dictionary<string, object>)inside;
                you = new You { Kind = Text(about, "kind"), Name = Text(about, "name"), Says = Text(about, "says"), Rx = List(about, "rx"), Tx = List(about, "tx"), Loud = Volumes(about) };
                Mixer.SetTurned(you.Loud);
                var found = new List<Near>();
                object list;
                if (said.TryGetValue("near", out list) && list is object[])
                    foreach (var one in (object[])list)
                    {
                        var pair = one as object[];
                        if (pair != null && pair.Length == 2) found.Add(new Near { Frequency = Convert.ToString(pair[0], CultureInfo.InvariantCulture), Name = Convert.ToString(pair[1], CultureInfo.InvariantCulture) });
                    }
                near = found;
                HearAtis(said);
            }
            else if (said.ContainsKey("say"))
            {
                int number_;
                if (int.TryParse(Text(said, "say"), out number_)) Announcer.Say(number_, Text(said, "words"));
            }
            else if (said.ContainsKey("who"))
            {
                int who;
                if (int.TryParse(Text(said, "who"), out who)) Mixer.Meet(who, Text(said, "name"), Text(said, "tag"));
            }
            else if (said.TryGetValue("text", out inside) && inside is Dictionary<string, object>) Texts.Hear((Dictionary<string, object>)inside);
            else if (said.ContainsKey("told")) Texts.Told(Text(said, "told"), Yes(said, "bad"));
            else if (said.ContainsKey("stuck")) stuck = true;
            else if (said.ContainsKey("end"))
            {
                string why = Text(said, "end");
                double until;
                EndWords = why == "members" ? "Voice is for members of our Discord server. Link your Discord account on the website, then start this again."
                    : why == "elsewhere" ? "You have started RadioBridge somewhere else. Only the newest one counts."
                    : why == "blocked" ? "Our staff have stopped you from talking and writing" + (double.TryParse(Text(said, "until"), NumberStyles.Float, CultureInfo.InvariantCulture, out until) && until > 0 ? " until " + new DateTime(1970, 1, 1, 0, 0, 0, DateTimeKind.Utc).AddMilliseconds(until).ToLocalTime().ToString("g") : "") + ". Why: " + Text(said, "reason")
                    : "The server has ended the connection.";
                end = why;
            }
            Changed();
        }

        static bool Yes(Dictionary<string, object> from, string key) { object found; return from.TryGetValue(key, out found) && found is bool && (bool)found; }

        void HearAtis(Dictionary<string, object> said)
        {
            var found = new List<Atis>();
            object list;
            if (said.TryGetValue("atis", out list) && list is object[])
                foreach (var one in (object[])list)
                {
                    var about = one as Dictionary<string, object>;
                    int who = 0;
                    if (about == null || Text(about, "id") == "") continue;
                    int.TryParse(Text(about, "who"), out who);
                    found.Add(new Atis { Airport = Text(about, "id"), Frequencies = List(about, "freqs"), On = Yes(about, "on"), Heard = Yes(about, "heard"), Number = who, Letter = Text(about, "letter"), By = Text(about, "by"), Duty = Text(about, "duty") });
                }
            atis = found;
            Announcer.Set(found);
            bool again = false;
            lock (wanted)
            {
                // At another position, or none, it has to be switched on anew. After a lost connection it goes on by itself.
                if (you.Name != post) { wanted.Clear(); post = you.Name; }
                foreach (var one in found)
                {
                    if (one.On || !wanted.Contains(one.Airport)) continue;
                    if (one.By != "") wanted.Remove(one.Airport); // somebody who comes first has taken it over
                    else again = true;
                }
                wanted.RemoveWhere(id => !found.Exists(one => one.Airport == id));
            }
            if (again) TellAtis();
        }

        // Switches the ATIS of an airport on or off.
        public void Broadcast(string airport, bool on)
        {
            lock (wanted) { if (on) wanted.Add(airport); else wanted.Remove(airport); }
            TellAtis();
        }
        void TellAtis()
        {
            List<string> on;
            lock (wanted) on = new List<string>(wanted);
            Send(Encoding.UTF8.GetBytes(json.Serialize(new Dictionary<string, object> { { "do", "atis" }, { "on", on } })), true);
        }

        // Kind, who (2 bytes), frequency (3), how good (1), number (2), sound.
        public void HearSound(byte[] data)
        {
            if (data.Length < 9 || (data[0] != 1 && data[0] != 2)) return;
            byte[] sound = null;
            if (data[0] == 1)
            {
                sound = new byte[data.Length - 9];
                Buffer.BlockCopy(data, 9, sound, 0, sound.Length);
            }
            Mixer.Put(data[1] << 8 | data[2], data[3] << 16 | data[4] << 8 | data[5], data[6], sound);
        }

        // 20 ms from the microphone. held: whether the talk key is down. gain: of the microphone. It is only sent while the key is held.
        public void Microphone(float[] frame, bool held, double gain)
        {
            double most = 0;
            for (int i = 0; i < frame.Length; i++)
            {
                double x = frame[i] * gain;
                frame[i] = (float)Math.Max(-1, Math.Min(1, x));
                most = Math.Max(most, Math.Abs(frame[i]));
            }
            level = Math.Max(most, level * 0.85);
            var now = you;
            bool on = held && now.Tx.Length > 0 && end == "";
            if (on != talking)
            {
                talking = on;
                Mixer.SetDeaf(on ? Array.ConvertAll(now.Tx, Khz) : new int[0]);
                if (!on) { stuck = false; Send(new byte[] { 2, (byte)(number >> 8), (byte)number }, false); }
                Changed();
            }
            if (!on) return;
            number++;
            var sound = coder.Encode(frame);
            var data = new byte[sound.Length + 3];
            data[0] = 1;
            data[1] = (byte)(number >> 8);
            data[2] = (byte)number;
            Buffer.BlockCopy(sound, 0, data, 3, sound.Length);
            Send(data, false);
        }

        // Which frequencies a controller hears and talks on, besides that of the position.
        public void Choose(IEnumerable<string> rx, IEnumerable<string> tx)
        {
            Send(Encoding.UTF8.GetBytes(json.Serialize(new Dictionary<string, object> { { "do", "freqs" }, { "rx", new List<string>(rx) }, { "tx", new List<string>(tx) } })), true);
        }

        // A pilot turns the radio: the aircraft gets the frequency too.
        public void Tune(string frequency) { Send(Encoding.UTF8.GetBytes(json.Serialize(new Dictionary<string, object> { { "do", "tune" }, { "freq", frequency } })), true); }

        public void Here() { Send(Encoding.UTF8.GetBytes("{\"do\":\"here\"}"), true); }
    }
}
