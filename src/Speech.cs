// The ATIS: the server's words, read out by a voice of Windows and sent round and round while anybody listens. A controller switches it on.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Speech.AudioFormat;
using System.Speech.Synthesis;
using System.Threading;

namespace RadioBridge
{
    // An airport whose ATIS this controller may broadcast, as the server says it.
    public sealed class Atis
    {
        public string Airport = "", Letter = "", By = "", Duty = ""; // By: who does it now. Duty: who should, because they come before you
        public string[] Frequencies = new string[0];
        public bool On, Heard;
        public int Number;

        public string Status
        {
            get
            {
                return On ? (Letter == "" ? "getting ready" : "on the air, information " + Letter + (Heard ? "" : ", nobody listens"))
                    : By != "" ? By + " broadcasts it"
                    : Duty != "" ? Duty + " should do it"
                    : "off. It is yours to broadcast";
            }
        }
    }

    public static class Voice
    {
        // Reads words out. Returns the sound at 48,000 a second, or null if Windows has no voice for English.
        public static float[] Read(string words)
        {
            using (var speaker = new SpeechSynthesizer())
            {
                string best = null;
                int least = int.MaxValue;
                foreach (var one in speaker.GetInstalledVoices())
                {
                    if (!one.Enabled || one.VoiceInfo.Culture.TwoLetterISOLanguageName != "en") continue;
                    int rank = one.VoiceInfo.Culture.Name == "en-GB" ? 0 : one.VoiceInfo.Culture.Name == "en-US" ? 1 : 2;
                    if (rank < least) { least = rank; best = one.VoiceInfo.Name; }
                }
                if (best == null) return null;
                speaker.SelectVoice(best);
                speaker.Rate = -1; // a little slower, because somebody writes it down
                using (var stream = new MemoryStream())
                {
                    speaker.SetOutputToAudioStream(stream, new SpeechAudioFormatInfo(Format.Rate, AudioBitsPerSample.Sixteen, AudioChannel.Mono));
                    speaker.Speak(words);
                    speaker.SetOutputToNull();
                    var data = stream.ToArray();
                    var sound = new float[data.Length / 2];
                    for (int i = 0; i < sound.Length; i++) sound[i] = BitConverter.ToInt16(data, i * 2) / 32768f;
                    return sound;
                }
            }
        }
    }

    // Sends every ATIS that is on, 20 ms after 20 ms. Any thread may call it.
    public sealed class Announcer : IDisposable
    {
        const int Pause = 125; // 2.5 seconds without a sound before it begins again
        sealed class Round
        {
            public string Words = "";
            public List<byte[]> Frames; // null: not read out yet
            public int At;
            public ushort Count;
            public bool Heard;
        }

        readonly object gate = new object();
        readonly Dictionary<int, Round> rounds = new Dictionary<int, Round>();
        readonly Action<byte[]> send;
        readonly Func<string, float[]> read;
        readonly ManualResetEvent stop = new ManualResetEvent(false);
        Thread thread;
        public volatile string Problem = "";

        public Announcer(Action<byte[]> send, Func<string, float[]> read) { this.send = send; this.read = read; }

        // What the server says that is on now, and whether anybody hears it.
        public void Set(IEnumerable<Atis> all)
        {
            lock (gate)
            {
                var on = new HashSet<int>();
                foreach (var one in all)
                {
                    if (!one.On) continue;
                    on.Add(one.Number);
                    var it = Of(one.Number);
                    if (one.Heard && !it.Heard) it.At = 0; // whoever tunes in first hears it from the beginning
                    it.Heard = one.Heard;
                }
                foreach (var old in new List<int>(rounds.Keys)) if (!on.Contains(old)) rounds.Remove(old);
                if (rounds.Count > 0 && thread == null) (thread = new Thread(Run) { IsBackground = true, Name = "atis", Priority = ThreadPriority.AboveNormal }).Start();
            }
        }

        Round Of(int number)
        {
            Round it;
            if (!rounds.TryGetValue(number, out it)) rounds[number] = it = new Round();
            return it;
        }

        // New words for one of them. The old ones go on until the new ones have been read out.
        public void Say(int number, string words)
        {
            lock (gate)
            {
                var it = Of(number);
                if (it.Words == words) return;
                it.Words = words;
            }
            new Thread(() =>
            {
                List<byte[]> frames = null;
                try { frames = Cut(read(words)); }
                catch (Exception error) { Problem = "Windows cannot read the ATIS out: " + error.Message; }
                if (frames == null) { if (Problem == "") Problem = "Windows has no English voice. Add one in its settings: Time and language, Speech."; return; }
                Problem = "";
                lock (gate)
                {
                    Round now;
                    if (!rounds.TryGetValue(number, out now) || now.Words != words) return; // off again, or newer words have come
                    now.Frames = frames;
                    now.At = 0;
                }
            }) { IsBackground = true, Name = "reading" }.Start();
        }

        static List<byte[]> Cut(float[] sound)
        {
            if (sound == null) return null;
            var coder = new Coder();
            var frames = new List<byte[]>();
            for (int at = 0; at < sound.Length; at += Format.Frame)
            {
                var frame = new float[Format.Frame];
                Array.Copy(sound, at, frame, 0, Math.Min(Format.Frame, sound.Length - at));
                frames.Add(coder.Encode(frame));
            }
            return frames;
        }

        // The next 20 ms of all of them.
        public void Step()
        {
            var out_ = new List<byte[]>();
            lock (gate)
            {
                foreach (var pair in rounds)
                {
                    var it = pair.Value;
                    if (it.Frames == null || it.Frames.Count == 0 || !it.Heard) continue;
                    if (it.At < it.Frames.Count)
                    {
                        var sound = it.Frames[it.At];
                        it.Count++;
                        var data = new byte[sound.Length + 5];
                        data[0] = 3;
                        data[1] = (byte)(it.Count >> 8);
                        data[2] = (byte)it.Count;
                        data[3] = (byte)(pair.Key >> 8);
                        data[4] = (byte)pair.Key;
                        Buffer.BlockCopy(sound, 0, data, 5, sound.Length);
                        out_.Add(data);
                    }
                    if (++it.At >= it.Frames.Count + Pause) it.At = 0;
                }
            }
            foreach (var data in out_) send(data);
        }

        void Run()
        {
            var clock = Stopwatch.StartNew();
            long done = 0;
            while (!stop.WaitOne(10))
            {
                long due = clock.ElapsedMilliseconds / 20;
                if (due - done > 25) done = due - 1; // the computer was asleep
                for (; done < due; done++) Step();
            }
        }

        public void Dispose() { stop.Set(); }
    }
}
