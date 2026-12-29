// What is written on the radio: the messages, the private chats, and what a typed line means. No window here.
using System;
using System.Collections.Generic;
using System.Globalization;

namespace RadioBridge
{
    public enum Look { Radio, Direct, Own, Info, Bad }

    public sealed class Note { public string At = "", Words = ""; public Look Look; }

    // The radio (its name is "") or a private chat with a callsign.
    public sealed class Chat
    {
        public string Name = "";
        public bool Unread;
        public readonly List<Note> Notes = new List<Note>();
    }

    public sealed class Texts
    {
        const int MostNotes = 400, MostChats = 10;
        public const int Longest = 200; // letters, as on the server
        static readonly string[] Help =
        {
            "What you write goes out on the frequency that you talk on. In a private chat it goes to that callsign only.",
            ".msg BAW123 hello   private, to one callsign",
            ".chat BAW123   opens a private chat      .close   closes it",
            ".atis EGLL   .metar EGLL   the ATIS and the weather of an airport",
            ".com1 118.505   .com2 121.500   sets a radio      .com 1   .com 2   talks on that one",
            ".ignore BAW123   .unignore BAW123   you neither hear nor read them",
            ".wallop words   calls our staff      .copy   .clear   the messages you see",
        };

        readonly object gate = new object();
        readonly Action<Dictionary<string, object>> send;
        readonly Mixer mixer;
        readonly Func<You> you;
        readonly List<Chat> chats = new List<Chat> { new Chat() };
        readonly Dictionary<string, KeyValuePair<string, string>> tags = new Dictionary<string, KeyValuePair<string, string>>(); // callsign in capitals -> as it is written, and the tag
        readonly List<KeyValuePair<string, string>> wrote = new List<KeyValuePair<string, string>>();
        Chat now, asked;
        int version = 1, rings;
        public Action<string> Copy = delegate { };

        public Texts(Action<Dictionary<string, object>> send, Mixer mixer, Func<You> you)
        {
            this.send = send;
            this.mixer = mixer;
            this.you = you;
            now = asked = chats[0];
            Put(now, Look.Info, "Write below and press Enter. .help shows what else you can do. What you write is kept for a while, so that our staff can look into complaints.");
        }

        // Goes up with every change, so that the window knows when to draw.
        public int Version { get { lock (gate) return version; } }
        // Messages for this player since the last time that somebody asked.
        public int Rings { get { lock (gate) { int found = rings; rings = 0; return found; } } }
        // Who has written since the last time: name and tag.
        public List<KeyValuePair<string, string>> Wrote { get { lock (gate) { var found = new List<KeyValuePair<string, string>>(wrote); wrote.Clear(); return found; } } }
        public string Now { get { lock (gate) return now.Name; } }
        // The chats as they are now: name, and whether there is something new in it.
        public List<KeyValuePair<string, bool>> Chats { get { lock (gate) return chats.ConvertAll(one => new KeyValuePair<string, bool>(one.Name, one.Unread)); } }
        public List<Note> Notes { get { lock (gate) return new List<Note>(now.Notes); } }

        void Put(Chat chat, Look look, string words)
        {
            chat.Notes.Add(new Note { At = DateTime.Now.ToString("HH:mm", CultureInfo.InvariantCulture), Look = look, Words = words });
            if (chat.Notes.Count > MostNotes) chat.Notes.RemoveAt(0);
            version++;
        }

        // The private chat with somebody. If there are too many, the one that has been silent for the longest goes.
        Chat With(string name)
        {
            var found = chats.Find(one => one.Name.Equals(name, StringComparison.OrdinalIgnoreCase) && one.Name != "");
            if (found != null) return found;
            if (chats.Count > MostChats) { var old = chats.Find(one => one.Name != "" && one != now && !one.Unread) ?? chats.Find(one => one.Name != "" && one != now); chats.Remove(old); }
            found = new Chat { Name = name };
            chats.Add(found);
            version++;
            return found;
        }

        public void Show(string name)
        {
            lock (gate)
            {
                now = name == "" ? chats[0] : With(name);
                now.Unread = false;
                version++;
            }
        }

        public void Close()
        {
            lock (gate)
            {
                if (now.Name == "") return;
                chats.Remove(now);
                now = chats[0];
                now.Unread = false;
                version++;
            }
        }

        static string Text(Dictionary<string, object> from, string key) { object found; return from.TryGetValue(key, out found) && found != null ? Convert.ToString(found, CultureInfo.InvariantCulture) : ""; }
        static bool Yes(Dictionary<string, object> from, string key) { object found; return from.TryGetValue(key, out found) && found is bool && (bool)found; }

        // A message from the server: { from, words, freq or to, tag, mine, direct, alone }.
        public void Hear(Dictionary<string, object> said)
        {
            string from = Text(said, "from"), words = Text(said, "words"), to = Text(said, "to"), tag = Text(said, "tag");
            bool mine = Yes(said, "mine"), direct = Yes(said, "direct");
            if (words == "" || from == "") return;
            if (!mine && mixer.IsMuted(tag)) return;
            lock (gate)
            {
                var chat = to == "" ? chats[0] : With(mine ? to : from);
                // With several frequencies one wants to know which it was.
                string which = to == "" && you().Rx.Length > 1 ? Text(said, "freq") + "  " : "";
                Put(chat, mine ? Look.Own : direct ? Look.Direct : Look.Radio, which + from + ": " + words + (Yes(said, "alone") ? "   (nobody can read it here)" : ""));
                if (mine) return;
                tags[from.ToUpperInvariant()] = new KeyValuePair<string, string>(from, tag);
                wrote.Add(new KeyValuePair<string, string>(from, tag));
                if (chat != now) chat.Unread = true;
                if (direct) rings++;
            }
        }

        // An answer to something that was asked: { told, bad }.
        public void Told(string words, bool bad) { lock (gate) Put(chats.Contains(asked) ? asked : now, bad ? Look.Bad : Look.Info, words); }

        void Say(string words, bool bad) { lock (gate) Put(now, bad ? Look.Bad : Look.Info, words); }

        void Ask(params object[] pairs)
        {
            lock (gate) asked = now;
            if (you().Kind == "none") { Say("You are neither flying nor controlling in the mode sim.", true); return; }
            var all = new Dictionary<string, object>();
            for (int i = 0; i < pairs.Length; i += 2) if (pairs[i + 1] != null) all[(string)pairs[i]] = pairs[i + 1];
            send(all);
        }

        // A line that the player has typed. Returns false if it should stay in the box, because something is wrong with it.
        public bool Enter(string typed)
        {
            string line = typed.Trim();
            if (line == "") return true;
            if (line[0] != '.') return Write(line, Now == "" ? null : Now);
            int gap = line.IndexOf(' ');
            string name = (gap < 0 ? line : line.Substring(0, gap)).ToLowerInvariant(), rest = gap < 0 ? "" : line.Substring(gap + 1).Trim();
            int next = rest.IndexOf(' ');
            string first = next < 0 ? rest : rest.Substring(0, next), more = next < 0 ? "" : rest.Substring(next + 1).Trim();
            switch (name)
            {
                case ".help": foreach (var one in Help) Say(one, false); return true;
                case ".msg":
                    if (more == "") return Wrong("Write it like: .msg BAW123 hello");
                    return Write(more, first.ToUpperInvariant());
                case ".chat":
                    if (first == "") return Wrong("Write it like: .chat BAW123");
                    Show(first.ToUpperInvariant());
                    return true;
                case ".close": Close(); return true;
                case ".clear": lock (gate) { now.Notes.Clear(); version++; } return true;
                case ".copy": Copy(string.Join("\r\n", Notes.ConvertAll(one => "[" + one.At + "] " + one.Words))); Say("Copied.", false); return true;
                case ".atis": case ".metar": case ".wx":
                    if (first.Length < 4) return Wrong("Write it like: " + name + " EGLL");
                    Ask("do", "find", "what", name == ".atis" ? "atis" : "metar", "id", first.Substring(0, 4).ToUpperInvariant());
                    return true;
                case ".wallop":
                    if (rest == "") return Wrong("Say what is wrong, like: .wallop BAW123 blocks the runway");
                    Ask("do", "call", "words", rest);
                    return true;
                case ".com1": case ".com2": case ".com": return Com(name, first);
                case ".ignore": case ".unignore": return Ignore(first, name == ".ignore");
                default: return Wrong("There is no " + name + ". Type .help to see what there is.");
            }
        }

        bool Wrong(string words) { Say(words, true); return false; }

        bool Write(string words, string to)
        {
            if (words.Length > Longest) return Wrong("A message has up to " + Longest + " letters. This one has " + words.Length + ".");
            Ask("do", "text", "words", words, "to", to);
            return true;
        }

        bool Com(string name, string first)
        {
            if (you().Kind == "controller") return Wrong("Only an aircraft has two radios. Tick the frequencies in the list instead.");
            if (name == ".com")
            {
                if (first != "1" && first != "2") return Wrong("Write it like: .com 2");
                Ask("do", "tune", "radio", int.Parse(first));
                return true;
            }
            int khz = Radio.Khz(first.Replace(',', '.'));
            if (khz < 118000 || khz >= 137000) return Wrong("A frequency is like 118.505.");
            Ask("do", "tune", "freq", Radio.Mhz(khz), "radio", name == ".com1" ? 1 : 2);
            return true;
        }

        bool Ignore(string first, bool on)
        {
            KeyValuePair<string, string> found;
            string tag;
            lock (gate) tag = tags.TryGetValue(first.ToUpperInvariant(), out found) ? found.Value : mixer.TagOf(first);
            if (string.IsNullOrEmpty(tag)) return Wrong(first == "" ? "Write it like: .ignore BAW123" : "Nobody called " + first.ToUpperInvariant() + " has written or talked.");
            mixer.Mute(tag, on);
            Say(on ? "You neither hear nor read " + first.ToUpperInvariant() + " any more." : "You hear and read " + first.ToUpperInvariant() + " again.", false);
            return true;
        }
    }
}
