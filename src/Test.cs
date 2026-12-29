// Tests without a window, a microphone or a server: build.ps1 -Test
// With words it is a pretend player instead:   radio-test.exe talk SITE KEY HERTZ SECONDS   sends a tone and says what it hears.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Text;
using System.Threading;

namespace RadioBridge
{
    static class Test
    {
        static int passed, failed;

        static void Check(string name, bool fine)
        {
            if (fine) passed++;
            else { failed++; Console.WriteLine("FAIL " + name); }
        }

        static float[] Tone(double hertz, int frame, double size)
        {
            var sound = new float[Format.Frame];
            for (int i = 0; i < sound.Length; i++) sound[i] = (float)(size * Math.Sin(2 * Math.PI * hertz * (frame * Format.Frame + i) / Format.Rate));
            return sound;
        }

        // How much of a tone is in a sound (Goertzel).
        static double Strength(IList<float> sound, double hertz)
        {
            double k = 2 * Math.Cos(2 * Math.PI * hertz / Format.Rate), a = 0, b = 0;
            foreach (var x in sound) { double c = x + k * a - b; b = a; a = c; }
            return Math.Sqrt(Math.Max(0, a * a + b * b - k * a * b)) * 2 / Math.Max(1, sound.Count);
        }

        static double Loud(IEnumerable<float> sound) { double most = 0; foreach (var x in sound) most = Math.Max(most, Math.Abs(x)); return most; }

        public static int Run(string[] words)
        {
            if (words.Length == 5 && words[0] == "talk") return Talk(words[1], words[2], double.Parse(words[3]), int.Parse(words[4]));
            if (words.Length >= 2 && words[0] == "sign") return Sign(words[1], words.Length > 2);
            if (words.Length == 1 && words[0] == "devices") { Console.WriteLine("out: " + string.Join(" | ", Device.Names(false)) + "\nin: " + string.Join(" | ", Device.Names(true))); return 0; }
            if (words.Length == 3 && words[0] == "read") return Read(words[1], words[2]);
            if (words.Length == 5 && words[0] == "atis") return Broadcast(words[1], words[2], words[3], int.Parse(words[4]));
            if (words.Length > 3 && words[0] == "write") return Written(words);
            if (words.Length == 3 && words[0] == "loop") return Loop(words[1], words[2]);
            Codec();
            Waiting();
            Mixing();
            Talking();
            Said();
            Writing();
            Announcing();
            Signing();
            Keeping();
            Console.WriteLine(passed + " passed, " + failed + " failed");
            return failed == 0 ? 0 : 1;
        }

        static void Writing()
        {
            var sent = new List<string>();
            var radio = new Radio(words => null) { };
            radio.Send = (data, text) => { if (text) sent.Add(Encoding.UTF8.GetString(data)); };
            var it = radio.Texts;
            Func<string> last = () => { var all = it.Notes; return all.Count == 0 ? "" : all[all.Count - 1].Look + " " + all[all.Count - 1].Words; };
            Check("what is written is kept is said first", last().Contains("our staff"));
            Check("nobody to write as", it.Enter("hello") && sent.Count == 0 && last().StartsWith("Bad You are neither"));
            radio.HearText("{\"you\":{\"kind\":\"pilot\",\"name\":\"BAW2\",\"rx\":[\"118.500\"],\"tx\":[\"118.500\"]},\"near\":[]}");
            it.Enter("  hello \"you\" ");
            Check("text for the radio: " + sent[0], sent[0] == "{\"do\":\"text\",\"words\":\"hello \\\"you\\\"\"}");
            radio.HearText("{\"text\":{\"id\":1,\"from\":\"BAW2\",\"words\":\"hello\",\"freq\":\"118.500\",\"mine\":true,\"alone\":true}}");
            Check("their own: " + last(), last() == "Own BAW2: hello   (nobody can read it here)" && it.Rings == 0);
            radio.HearText("{\"text\":{\"id\":2,\"from\":\"EGLL_TWR\",\"words\":\"BAW2 go ahead\",\"freq\":\"118.500\",\"tag\":\"t1\",\"direct\":true}}");
            Check("one for this player rings", last() == "Direct EGLL_TWR: BAW2 go ahead" && it.Rings == 1 && it.Rings == 0);
            var who = it.Wrote;
            Check("who has written", who.Count == 1 && who[0].Key == "EGLL_TWR" && who[0].Value == "t1" && it.Wrote.Count == 0);
            radio.HearText("{\"you\":{\"kind\":\"pilot\",\"name\":\"BAW2\",\"rx\":[\"118.500\",\"121.500\"],\"tx\":[\"118.500\"]},\"near\":[]}");
            radio.HearText("{\"text\":{\"id\":3,\"from\":\"EZY1\",\"words\":\"hi all\",\"freq\":\"121.500\",\"tag\":\"t2\"}}");
            Check("with two frequencies it says which: " + last(), last() == "Radio 121.500  EZY1: hi all" && it.Rings == 0);
            // Private.
            radio.HearText("{\"text\":{\"id\":4,\"from\":\"EZY1\",\"words\":\"psst\",\"to\":\"BAW2\",\"tag\":\"t2\",\"direct\":true}}");
            Check("a chat of its own", it.Now == "" && it.Chats.Count == 2 && it.Chats[1].Key == "EZY1" && it.Chats[1].Value && it.Rings == 1 && !last().Contains("psst"));
            it.Show("EZY1");
            Check("read", !it.Chats[1].Value && last() == "Direct EZY1: psst");
            sent.Clear();
            it.Enter("yes?");
            Check("answers go to them", sent[0] == "{\"do\":\"text\",\"words\":\"yes?\",\"to\":\"EZY1\"}");
            radio.HearText("{\"told\":\"EZY1 cannot be written to.\",\"bad\":true}");
            Check("why it did not go", last() == "Bad EZY1 cannot be written to.");
            it.Enter(".close");
            Check("closed", it.Now == "" && it.Chats.Count == 1);
            it.Enter(".chat ezy1");
            it.Enter(".chat dlh9");
            Check("opened by hand", it.Now == "DLH9" && it.Chats.Count == 3);
            it.Show("");
            // Commands.
            sent.Clear();
            foreach (var one in new[] { ".msg dlh9  hello there", ".atis egll_twr", ".metar egll", ".wx EGLL", ".com1 118,505", ".com2 121.5", ".com 2", ".wallop he shouts" }) Check(one, it.Enter(one));
            Check("commands: " + string.Join(" ", sent), string.Join("", sent) == "{\"do\":\"text\",\"words\":\"hello there\",\"to\":\"DLH9\"}{\"do\":\"find\",\"what\":\"atis\",\"id\":\"EGLL\"}{\"do\":\"find\",\"what\":\"metar\",\"id\":\"EGLL\"}{\"do\":\"find\",\"what\":\"metar\",\"id\":\"EGLL\"}"
                + "{\"do\":\"tune\",\"freq\":\"118.505\",\"radio\":1}{\"do\":\"tune\",\"freq\":\"121.500\",\"radio\":2}{\"do\":\"tune\",\"radio\":2}{\"do\":\"call\",\"words\":\"he shouts\"}");
            sent.Clear();
            foreach (var one in new[] { ".msg dlh9", ".chat", ".atis", ".com1 99", ".com 3", ".wallop", ".nothing", ".ignore NOBODY", new string('x', 201) }) Check("wrong: " + one, !it.Enter(one) && last().StartsWith("Bad"));
            Check("nothing wrong is sent", sent.Count == 0);
            // Muting counts for both: what is said and what is written.
            Check("ignored", it.Enter(".ignore ezy1") && radio.Mixer.IsMuted("t2"));
            int before = it.Version;
            radio.HearText("{\"text\":{\"id\":5,\"from\":\"EZY1\",\"words\":\"psst\",\"to\":\"BAW2\",\"tag\":\"t2\",\"direct\":true}}");
            Check("nothing comes from them", it.Version == before && it.Rings == 0);
            Check("and again", it.Enter(".unignore EZY1") && !radio.Mixer.IsMuted("t2"));
            string copied = "";
            it.Copy = words => copied = words;
            it.Enter(".copy");
            Check("copied", copied.Contains("EGLL_TWR: BAW2 go ahead"));
            it.Enter(".clear");
            Check("cleared", it.Notes.Count == 0);
            for (int i = 0; i < 30; i++) radio.HearText("{\"text\":{\"id\":" + i + ",\"from\":\"A" + i + "\",\"words\":\"x\",\"to\":\"BAW2\",\"tag\":\"t\"}}");
            for (int i = 0; i < 500; i++) radio.HearText("{\"text\":{\"id\":1,\"from\":\"A\",\"words\":\"x\",\"freq\":\"118.500\",\"tag\":\"t\"}}");
            Check("not endless: " + it.Chats.Count + " " + it.Notes.Count, it.Chats.Count <= 11 && it.Notes.Count == 400 && it.Now == "");
        }

        static void Codec()
        {
            var coder = new Coder();
            var speaker = new Speaker();
            int bytes = 0;
            for (int i = 0; i < 50; i++) { var data = coder.Encode(Tone(700, i, 0.5)); bytes += data.Length; if (i < 10) speaker.Put(data); }
            Check("a second of sound is about 3 kB: " + bytes, bytes > 800 && bytes < 4500);
            var heard = new List<float>();
            var frame = new float[Format.Frame];
            while (speaker.Next(frame, false)) heard.AddRange(frame);
            heard = heard.GetRange(Format.Frame * 3, Format.Frame * 5);
            Check("a tone comes through", Strength(heard, 700) > 0.3 && Strength(heard, 1900) < 0.05);
            // The radio takes away what is low and what is high.
            var radio = new RadioSound();
            double low = 0, middle = 0;
            for (int i = 0; i < 10; i++) { var a = Tone(100, i, 0.5); new RadioSound().Apply(a, 1, 1); low = Strength(a, 100); var b = Tone(1000, i, 0.5); radio.Apply(b, 1, 1); middle = Strength(b, 1000); }
            Check("a radio has no bass", low < middle / 6);
            var near = new float[Format.Frame];
            var far = new float[Format.Frame];
            new RadioSound().Apply(near, 1, 1);
            new RadioSound().Apply(far, 0.1, 1);
            Check("far away it gets noisy", Loud(far) > Loud(near) * 5 && Loud(far) <= 1);
        }

        static void Waiting()
        {
            var coder = new Coder();
            var frame = new float[Format.Frame];
            var it = new Speaker();
            it.Put(coder.Encode(Tone(700, 0, 0.5)));
            it.Put(coder.Encode(Tone(700, 1, 0.5)));
            Check("it waits for three", !it.Next(frame, false));
            it.Put(coder.Encode(Tone(700, 2, 0.5)));
            Check("and then begins", it.Next(frame, false) && it.Talking);
            it.Next(frame, false);
            it.Next(frame, false);
            int patched = 0;
            while (it.Next(frame, false)) patched++;
            Check("a short hole is filled, a long one is the end: " + patched, patched == 4 && !it.Talking);
            it = new Speaker();
            it.Put(coder.Encode(Tone(700, 0, 0.5)));
            it.Put(null);
            Check("a very short word is heard too", it.Next(frame, false) && !it.Next(frame, false));
            it = new Speaker();
            it.Put(null);
            Check("an end without a beginning is nothing", !it.Next(frame, true));
            for (int i = 0; i < 40; i++) it.Put(coder.Encode(Tone(700, i, 0.5)));
            int length = 0;
            while (it.Next(frame, false)) length++;
            Check("it does not fall ever further behind: " + length, length < 20);
            it = new Speaker();
            for (int i = 0; i < 4; i++) it.Put(new byte[] { 255, 1, 2, 3, 4, 5 });
            it.Next(frame, true);
            Check("nonsense does no harm", Loud(frame) <= 1);
        }

        static void Mixing()
        {
            var a = new Coder();
            var b = new Coder();
            var mixer = new Mixer { Effect = false };
            mixer.Meet(1, "BAW1", "ann");
            mixer.Meet(2, "BAW2", "ben");
            Func<List<float>> hear = () => { var all = new List<float>(); var frame = new float[Format.Frame]; for (int i = 0; i < 8; i++) { mixer.Fill(frame); if (i > 2) all.AddRange(frame); } return all; };
            Action<int, int, int> say = (who, khz, hertz) => { for (int i = 0; i < 10; i++) mixer.Put(who, khz, 255, (who == 1 ? a : b).Encode(Tone(hertz, i, 0.4))); mixer.Put(who, khz, 255, null); };
            Action quiet = () => { var frame = new float[Format.Frame]; for (int i = 0; i < 40; i++) mixer.Fill(frame); };
            say(1, 118500, 600);
            say(2, 121900, 1500);
            var frame0 = new float[Format.Frame];
            mixer.Fill(frame0);
            Check("both are heard on two frequencies", mixer.Heard.Count == 2 && mixer.Heard[0].Name == "BAW1");
            var sound = hear();
            Check("one voice beside the other", Strength(sound, 600) > 0.2 && Strength(sound, 1500) > 0.2 && Strength(sound, 1150) < 0.05);
            quiet();
            say(1, 118500, 600);
            say(2, 118500, 1500);
            sound = hear();
            Check("two at once on one frequency spoil each other", Strength(sound, 1150) > 0.1 && Strength(sound, 600) < 0.15);
            quiet();
            mixer.Mute("ben", true);
            say(1, 118500, 600);
            say(2, 118500, 1500);
            sound = hear();
            Check("somebody who is muted is not there", Strength(sound, 600) > 0.2 && Strength(sound, 1500) < 0.03 && Strength(sound, 1150) < 0.03);
            quiet();
            mixer.SetDeaf(new[] { 118500 });
            say(1, 118500, 600);
            Check("nobody hears the frequency they talk on", Loud(hear()) == 0 && mixer.Heard.Count == 0);
            mixer.SetDeaf(new int[0]);
            quiet();
            mixer.SetVolume(118500, 0.25);
            say(1, 118500, 600);
            double soft = Strength(hear(), 600);
            Check("each frequency has its volume", soft > 0.04 && soft < 0.15);
            quiet();
            mixer.SetVolume(118500, 1);
            mixer.SetTurned(new Dictionary<int, double> { { 118500, 0.25 } });
            say(1, 118500, 600);
            double knob = Strength(hear(), 600);
            Check("and the aircraft's knob turns it down too", Math.Abs(knob - soft) < 0.03);
        }

        static void Talking()
        {
            var radio = new Radio();
            var sent = new List<byte[]>();
            radio.Send = (data, text) => { if (!text) sent.Add(data); };
            radio.Microphone(Tone(700, 0, 0.5), true, 1);
            Check("nothing is sent without a frequency", sent.Count == 0 && !radio.Talking);
            radio.HearText("{\"you\":{\"kind\":\"pilot\",\"name\":\"BAW1\",\"rx\":[\"118.505\"],\"tx\":[\"118.505\"]},\"near\":[[\"118.505\",\"EGLL_TWR\"]]}");
            radio.Microphone(Tone(700, 0, 0.5), false, 1);
            Check("nothing is sent unless the key is held", sent.Count == 0 && radio.Level > 0.3);
            for (int i = 0; i < 3; i++) radio.Microphone(Tone(700, i, 0.5), true, 1);
            radio.Microphone(Tone(700, 3, 0.5), false, 1);
            Check("three sounds and an end", sent.Count == 4 && sent[0][0] == 1 && sent[2][2] == 3 && sent[3].Length == 3 && sent[3][0] == 2);
            string asked = "";
            radio.Send = (data, text) => { if (text) asked = Encoding.UTF8.GetString(data); };
            radio.Tune("119.730");
            Check("a pilot turns the radio: " + asked, asked == "{\"do\":\"tune\",\"freq\":\"119.730\"}");
            radio.HearText("{\"you\":{\"kind\":\"pilot\",\"name\":\"BAW1\",\"rx\":[\"118.505\",\"121.500\"],\"tx\":[\"121.500\"],\"loud\":{\"118.505\":1,\"121.500\":0.4,\"x\":\"y\"}},\"near\":[]}");
            Check("two radios, each as loud as it is turned up", radio.You.Loud[118505] == 1 && radio.You.Loud[121500] == 0.4 && radio.You.Rx.Length == 2);
            // As the server passes it on, to somebody else.
            var other = new Radio();
            other.Mixer.Effect = false;
            other.HearText("{\"who\":7,\"name\":\"BAW1\",\"tag\":\"abc\"}");
            foreach (var one in sent)
            {
                var data = new byte[one.Length + 6];
                int khz = Radio.Khz("118.505");
                var head = new byte[] { one[0], 0, 7, (byte)(khz >> 16), (byte)(khz >> 8), (byte)khz, 255, one[1], one[2] };
                head.CopyTo(data, 0);
                Buffer.BlockCopy(one, 3, data, 9, one.Length - 3);
                other.HearSound(data);
            }
            other.HearSound(new byte[] { 1, 2 });
            other.HearSound(new byte[0]);
            var frame = new float[Format.Frame];
            other.Mixer.Fill(frame);
            other.Mixer.Fill(frame);
            Check("it arrives", Loud(frame) > 0.2 && other.Mixer.Heard.Count == 1 && other.Mixer.Heard[0].Frequency == 118505 && other.Mixer.Heard[0].Tag == "abc");
        }

        // The ATIS with a tone instead of a voice.
        static void Announcing()
        {
            var read = new List<string>();
            var radio = new Radio(words => { lock (read) read.Add(words); var sound = new float[Format.Frame * 4]; for (int i = 0; i < 4; i++) Tone(700, i, 0.5).CopyTo(sound, i * Format.Frame); return words == "none" ? null : sound; });
            var sent = new List<byte[]>();
            var told = new List<string>();
            radio.Send = (data, text) => { if (text) told.Add(Encoding.UTF8.GetString(data)); else lock (sent) sent.Add(data); };
            Func<string, string, string> you = (name, more) => "{\"you\":{\"kind\":\"" + (name == "" ? "none" : "controller") + "\",\"name\":\"" + name + "\",\"rx\":[],\"tx\":[]},\"near\":[],\"atis\":[" + more + "]}";
            const string Off = "{\"id\":\"EGLL\",\"freqs\":[\"128.080\"],\"on\":false}", On = "{\"id\":\"EGLL\",\"freqs\":[\"128.080\"],\"on\":true,\"who\":258,\"letter\":\"S\",\"heard\":";
            Func<int, int> after = ms => { Thread.Sleep(ms); lock (sent) { int count = sent.Count; sent.Clear(); return count; } };
            radio.HearText(you("EGLL_TWR", Off));
            Check("it is off at first", radio.Atis.Count == 1 && !radio.Atis[0].On && told.Count == 0 && radio.Atis[0].Status.StartsWith("off"));
            radio.Broadcast("EGLL", true);
            Check("the server is asked: " + told[0], told[0] == "{\"do\":\"atis\",\"on\":[\"EGLL\"]}");
            radio.HearText(you("EGLL_TWR", On + "false}"));
            radio.HearText("{\"say\":258,\"id\":\"EGLL\",\"words\":\"information sierra\"}");
            Check("nothing is sent while nobody listens", after(200) == 0 && read.Count == 1 && radio.Atis[0].Status.Contains("nobody"));
            radio.HearText(you("EGLL_TWR", On + "true}"));
            Thread.Sleep(300);
            byte[] first;
            lock (sent) first = sent.Count > 0 ? sent[0] : new byte[5];
            int count_ = after(0);
            Check("four sounds and then a pause: " + count_, count_ == 4 && first[0] == 3 && first[2] == 1 && first[3] == 1 && first[4] == 2);
            radio.HearText("{\"say\":258,\"id\":\"EGLL\",\"words\":\"information tango\"}");
            Check("new words begin at once", after(300) == 4 && read.Count == 2);
            radio.HearText("{\"say\":258,\"id\":\"EGLL\",\"words\":\"information tango\"}");
            Check("the same words are not read again", after(150) == 0 && read.Count == 2);
            int before = told.Count;
            radio.Begin();
            radio.HearText(you("EGLL_TWR", Off));
            Check("after a lost connection it is asked for again", told.Count == before + 1 && told[before].Contains("EGLL"));
            radio.HearText(you("EGLL_TWR", "{\"id\":\"EGLL\",\"freqs\":[],\"on\":false,\"by\":\"EGLL_GND\"}"));
            radio.HearText(you("EGLL_TWR", Off));
            Check("somebody else has taken it over", told.Count == before + 1);
            radio.Broadcast("EGLL", true);
            before = told.Count;
            radio.HearText(you("", ""));
            radio.HearText(you("EGLL_TWR", Off));
            Check("a new shift begins without it", told.Count == before);
            radio.Announcer.Say(5, "none");
            Thread.Sleep(100);
            Check("no voice in Windows: " + radio.Announcer.Problem, radio.Announcer.Problem.Contains("English voice"));
            foreach (var bad in new[] { "{\"say\":\"x\"}", "{\"you\":{},\"atis\":5}", "{\"you\":{},\"atis\":[5,{}]}" }) radio.HearText(bad);
            radio.Announcer.Dispose();
        }

        // Reads words out with Windows' own voice, into a file.
        static int Read(string words, string file)
        {
            var clock = Stopwatch.StartNew();
            var sound = Voice.Read(words);
            if (sound == null) { Console.WriteLine("no English voice"); return 1; }
            Console.WriteLine("read in " + clock.ElapsedMilliseconds + " ms, " + (sound.Length / (double)Format.Rate).ToString("0.0") + " s long, loudest " + Loud(sound).ToString("0.00"));
            using (var out_ = new BinaryWriter(File.Create(file)))
            {
                out_.Write(Encoding.ASCII.GetBytes("RIFF")); out_.Write(36 + sound.Length * 2); out_.Write(Encoding.ASCII.GetBytes("WAVEfmt ")); out_.Write(16); out_.Write((short)1); out_.Write((short)1);
                out_.Write(Format.Rate); out_.Write(Format.Rate * 2); out_.Write((short)2); out_.Write((short)16); out_.Write(Encoding.ASCII.GetBytes("data")); out_.Write(sound.Length * 2);
                foreach (var x in sound) out_.Write((short)(Math.Max(-1, Math.Min(1, x)) * 32767));
            }
            return 0;
        }

        // A controller who broadcasts the ATIS of an airport for so many seconds.
        static int Broadcast(string site, string key, string airport, int seconds)
        {
            var radio = new Radio();
            using (var line = new Line(radio, site, key))
            {
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 8000 && radio.Atis.Count == 0) Thread.Sleep(20);
                radio.Broadcast(airport, true);
                Thread.Sleep(seconds * 1000);
                foreach (var one in radio.Atis) Console.WriteLine(one.Airport + " " + string.Join(" ", one.Frequencies) + ": " + one.Status + radio.Announcer.Problem);
                return 0;
            }
        }

        static void Said()
        {
            var radio = new Radio();
            foreach (var bad in new[] { "", "{", "[]", "5", "{\"you\":5}", "{\"you\":{\"rx\":\"x\"},\"near\":[5,[1]]}", "{\"who\":\"x\"}", "null" }) radio.HearText(bad);
            Check("nonsense changes nothing", radio.You.Kind == "" || radio.You.Kind == "none");
            radio.HearText("{\"end\":\"blocked\",\"reason\":\"music\",\"until\":1798300000000}");
            Check("why it ends", radio.End == "blocked" && radio.EndWords.Contains("until") && radio.EndWords.EndsWith("Why: music"));
            radio.Begin();
            Check("a new connection begins anew", radio.End == "" && radio.You.Kind == "none");
            Check("frequencies", Radio.Khz("118.505") == 118505 && Radio.Mhz(118505) == "118.505" && Radio.Mhz(121000) == "121.000" && Radio.Khz("x") == 0);
            Check("keys have names", TalkKey.Words("key 5").StartsWith("Mouse") && TalkKey.Words("stick 0 3") == "Stick 1, button 4" && TalkKey.Words("") == "none" && TalkKey.Words("key x") == "none" && TalkKey.Words("key 163").Length > 0);
            Check("no key is never held", !TalkKey.Held("") && !TalkKey.Held("key") && !TalkKey.Held("stick 0 99"));
        }

        static void Signing()
        {
            using (var sign = new SignIn("https://plan.example"))
            {
                var address = sign.Begin();
                Check("the address for the browser: " + address, System.Text.RegularExpressions.Regex.IsMatch(address, @"^https://plan\.example/voice/link\?port=\d{4,5}&state=[\w-]{20,64}&challenge=[\w-]{43}$"));
                var state = address.Split(new[] { "state=" }, StringSplitOptions.None)[1].Split('&')[0];
                Check("the code comes back", sign.Code("GET /?code=a.b-c&state=" + state + " HTTP/1.1") == "a.b-c");
                sign.Paste("http://127.0.0.1:1/somewhere else");
                Check("a wrong address is said", !sign.Wait(1) && sign.Problem != null);
                foreach (var bad in new[] { "", "GET", "GET /favicon.ico HTTP/1.1", "GET /?code=a&state=x HTTP/1.1", "GET /?state=" + state + " HTTP/1.1", "POST /?code=a&state=" + state + " HTTP/1.1" }) Check("not for us: " + bad, sign.Code(bad) == null);
            }
        }

        static void Keeping()
        {
            var folder = Path.Combine(Path.GetTempPath(), "radio-test-" + Guid.NewGuid().ToString("N"));
            var one = new Settings(folder);
            one["talk"] = "key 163";
            one.SetNumber("volume", 0.5);
            one.Secret = "a.secret";
            var two = new Settings(folder);
            Check("settings are kept", two["talk"] == "key 163" && two.Number("volume", 1) == 0.5 && two.Number("other", 3) == 3 && two.Secret == "a.secret");
            Check("the key is not readable in the file", !File.ReadAllText(Path.Combine(folder, "settings.txt")).Contains("a.secret"));
            two.Secret = "";
            Check("signing out takes it away", new Settings(folder).Secret == "" && !File.ReadAllText(Path.Combine(folder, "settings.txt")).Contains("key="));
            Directory.Delete(folder, true);
        }

        // Signs in as the window does, but only says the address, and then the key. paste: the address that comes back is typed in.
        static int Sign(string site, bool paste)
        {
            using (var sign = new SignIn(site))
            {
                Console.WriteLine(sign.Begin());
                if (paste) sign.Paste(Console.ReadLine());
                Console.WriteLine(sign.Wait(20) ? "signed in as " + sign.Name + " " + sign.Key : "failed " + sign.Problem);
                return sign.Key == null ? 1 : 0;
            }
        }

        // Plays a tone that nobody can hear on one device and records it on another, such as the two ends of a virtual cable.
        static int Loop(string output, string input)
        {
            const double Hertz = 700, Size = 0.003;
            var heard = new List<float>();
            int played = 0;
            double first = 0, began = 0;
            var clock = Stopwatch.StartNew();
            using (var a = new Device(true, input, frame => { lock (heard) { heard.AddRange(frame); if (first == 0 && Strength(frame, Hertz) > Size / 3) first = clock.ElapsedMilliseconds; } }))
            {
                Thread.Sleep(300);
                using (var b = new Device(false, output, frame => { if (played == 10) began = clock.ElapsedMilliseconds; Tone(Hertz, played, played >= 10 ? Size : 0).CopyTo(frame, 0); played++; }))
                {
                    Thread.Sleep(1500);
                    Console.WriteLine("open: " + a.Works + " " + b.Works + ", played " + played + " frames, there after " + (first - began) + " ms");
                }
            }
            lock (heard)
            {
                if (heard.Count < 48000) { Console.WriteLine("recorded only " + heard.Count); return 1; }
                Console.WriteLine("recorded " + heard.Count / Format.Frame + " frames, tone " + Strength(heard.GetRange(heard.Count - 38400, 9600), Hertz).ToString("0.0000") + " of " + Size);
            }
            return 0;
        }

        // Writes lines, one a second, and says what is in the window in the end: write SITE KEY LINE LINE ...
        static int Written(string[] words)
        {
            var radio = new Radio(text => null);
            using (var line = new Line(radio, words[1], words[2]))
            {
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 8000 && radio.You.Kind == "none" && radio.End == "") Thread.Sleep(20);
                Thread.Sleep(1000);
                for (int i = 3; i < words.Length; i++) { radio.Texts.Enter(words[i]); Thread.Sleep(1000); }
                Thread.Sleep(1000);
                foreach (var chat in radio.Texts.Chats)
                {
                    radio.Texts.Show(chat.Key);
                    foreach (var one in radio.Texts.Notes) Console.WriteLine((chat.Key == "" ? "Radio" : chat.Key) + " | " + one.Look + " | " + one.Words);
                }
            }
            return 0;
        }

        // Sends a tone for the first half and listens all the time.
        static int Talk(string site, string key, double hertz, int seconds)
        {
            var radio = new Radio();
            radio.Mixer.Effect = false;
            using (var line = new Line(radio, site, key))
            {
                var clock = Stopwatch.StartNew();
                while (clock.ElapsedMilliseconds < 8000 && radio.You.Tx.Length == 0 && radio.End == "" && !line.KeyIsOld) Thread.Sleep(20);
                Console.WriteLine("state " + line.State + " | " + radio.You.Kind + " " + radio.You.Name + " " + string.Join(",", radio.You.Tx) + " " + radio.EndWords);
                if (radio.You.Tx.Length == 0) return 1;
                Thread.Sleep(1000);
                var heard = new List<float>();
                var names = new HashSet<string>();
                var frame = new float[Format.Frame];
                clock.Restart();
                double first = 0, began = 0;
                for (int i = 0; i < seconds * 50; i++)
                {
                    if (i == 0) began = (DateTime.UtcNow - DateTime.UtcNow.Date).TotalMilliseconds;
                    radio.Microphone(Tone(hertz, i, 0.5), hertz > 0 && i < seconds * 25, 1);
                    radio.Mixer.Fill(frame);
                    foreach (var one in radio.Mixer.Heard) names.Add(one.Name + " " + Radio.Mhz(one.Frequency));
                    if (Loud(frame) > 0.1) { heard.AddRange(frame); if (first == 0) first = (DateTime.UtcNow - DateTime.UtcNow.Date).TotalMilliseconds; }
                    int left = (int)((i + 1) * 20 - clock.ElapsedMilliseconds);
                    if (left > 0) Thread.Sleep(left);
                }
                double best = 0, at = 0;
                foreach (double one in new[] { 500.0, 700, 900, 1300 }) { double now = Strength(heard, one); if (now > best) { best = now; at = one; } }
                Console.WriteLine("heard " + (heard.Count / Format.Frame * 20) + " ms of " + string.Join(" and ", names) + ", mostly " + at + " Hz (" + best.ToString("0.00") + "), began " + (began % 100000).ToString("0") + ", heard first at " + (first % 100000).ToString("0"));
                return 0;
            }
        }
    }
}
