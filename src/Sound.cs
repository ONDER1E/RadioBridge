// Sound as numbers: the codec, what a radio does to a voice, and mixing everybody who talks. No devices here, so the tests can run it.
using System;
using System.Collections.Generic;
using Concentus.Enums;
using Concentus.Structs;

namespace RadioBridge
{
    public static class Format
    {
        public const int Rate = 48000, Frame = 960; // 20 ms, one channel
    }

    // A voice made small: about 60 bytes for 20 ms.
    public sealed class Coder
    {
        readonly OpusEncoder encoder = new OpusEncoder(Format.Rate, 1, OpusApplication.OPUS_APPLICATION_VOIP) { Bitrate = 24000, Complexity = 5, SignalType = OpusSignal.OPUS_SIGNAL_VOICE };
        readonly byte[] room = new byte[400];

        public byte[] Encode(float[] frame)
        {
            int length = encoder.Encode(frame, 0, Format.Frame, room, 0, room.Length);
            var data = new byte[length];
            Buffer.BlockCopy(room, 0, data, 0, length);
            return data;
        }
    }

    // A filter of two poles, after the well-known formulas of Robert Bristow-Johnson.
    public sealed class Filter
    {
        readonly double b0, b1, b2, a1, a2;
        double x1, x2, y1, y2;

        public Filter(bool high, double hertz)
        {
            double w = 2 * Math.PI * hertz / Format.Rate, cos = Math.Cos(w), alpha = Math.Sin(w) / (2 * 0.7071);
            double a0 = 1 + alpha, middle = high ? 1 + cos : 1 - cos;
            b0 = middle / 2 / a0;
            b1 = (high ? -middle : middle) / a0;
            b2 = b0;
            a1 = -2 * cos / a0;
            a2 = (1 - alpha) / a0;
        }

        public double Step(double x)
        {
            double y = b0 * x + b1 * x1 + b2 * x2 - a1 * y1 - a2 * y2;
            x2 = x1; x1 = x;
            y2 = y1; y1 = y;
            return y;
        }
    }

    // What an aircraft radio does to a voice: only the middle tones, a little too loud, and noise that grows with the distance.
    public sealed class RadioSound
    {
        readonly Filter[] filters = { new Filter(true, 320), new Filter(true, 320), new Filter(false, 2900), new Filter(false, 2900) };
        readonly Random random = new Random(7);

        // good: from 1 (next to each other) to 0 (out of reach). voice: how much of it is left, for the hiss after a talk.
        public void Apply(float[] frame, double good, double voice)
        {
            double noise = 0.006 + 0.16 * Math.Pow(1 - good, 2);
            for (int i = 0; i < frame.Length; i++)
            {
                double x = frame[i] * voice + (random.NextDouble() * 2 - 1) * noise;
                foreach (var one in filters) x = one.Step(x);
                frame[i] = (float)(Math.Tanh(x * 2.6) * 0.62);
            }
        }
    }

    // One person who is heard. What comes in waits a moment, so that a short delay on the way is not heard.
    public sealed class Speaker
    {
        const int Wait = 3, Most = 14, Keep = 4, Patch = 4, Hiss = 4; // frames of 20 ms
        readonly OpusDecoder decoder = new OpusDecoder(Format.Rate, 1);
        readonly RadioSound radio = new RadioSound();
        readonly Queue<byte[]> waiting = new Queue<byte[]>(); // null: the talk is over
        bool playing;
        int missing, hiss;
        public int Number, Frequency;
        public string Name = "", Tag = "";
        public double Good = 1;
        public bool Talking { get { return playing; } }

        public void Put(byte[] data)
        {
            if (data == null && !playing && waiting.Count == 0) return;
            waiting.Enqueue(data);
            if (waiting.Count > Most) while (waiting.Count > Keep) waiting.Dequeue(); // too far behind: old sound is no use
        }

        // The next 20 ms. False if there is nothing to hear.
        public bool Next(float[] frame, bool effect)
        {
            if (!playing)
            {
                if (hiss > 0 && effect)
                {
                    Array.Clear(frame, 0, frame.Length);
                    radio.Apply(frame, 0.2 + 0.6 * (Hiss - hiss) / Hiss, 0);
                    hiss--;
                    return true;
                }
                if (waiting.Count < Wait && !waiting.Contains(null)) return false;
                playing = true;
                missing = 0;
            }
            byte[] data = null;
            bool here = waiting.Count > 0;
            if (here)
            {
                data = waiting.Dequeue();
                if (data == null) { Stop(); return Next(frame, effect); }
                missing = 0;
            }
            else if (++missing > Patch) { Stop(); return false; } // nothing came for a while
            try { decoder.Decode(here ? data : null, 0, here ? data.Length : 0, frame, 0, Format.Frame, false); }
            catch (Exception) { Array.Clear(frame, 0, frame.Length); } // not a sound: somebody else's program
            if (effect) radio.Apply(frame, Good, 1);
            return true;
        }

        void Stop()
        {
            playing = false;
            hiss = Hiss;
        }
    }

    // Everybody together, as one pair of headphones hears it. Any thread may call it.
    public sealed class Mixer
    {
        readonly object gate = new object();
        readonly Dictionary<int, Speaker> speakers = new Dictionary<int, Speaker>();
        readonly Dictionary<int, double> volumes = new Dictionary<int, double>(); // of a frequency in kHz
        Dictionary<int, double> turned = new Dictionary<int, double>(); // the same, by the knobs in the aircraft
        readonly HashSet<string> muted = new HashSet<string>(); // tags
        readonly float[] one = new float[Format.Frame];
        HashSet<int> deaf = new HashSet<int>(); // frequencies that are being talked on: a radio cannot do both
        double squeal;
        public volatile bool Effect = true;
        public double Volume = 1;

        Speaker Of(int number)
        {
            Speaker found;
            if (!speakers.TryGetValue(number, out found)) speakers[number] = found = new Speaker { Number = number };
            return found;
        }

        public void Meet(int number, string name, string tag) { lock (gate) { var it = Of(number); it.Name = name; it.Tag = tag; } }

        // data: null if the talk is over. good: from 1 to 255.
        public void Put(int number, int frequency, int good, byte[] data)
        {
            lock (gate)
            {
                var it = Of(number);
                it.Frequency = frequency;
                if (data != null) it.Good = good / 255.0;
                it.Put(data);
            }
        }

        public void SetVolume(int frequency, double volume) { lock (gate) volumes[frequency] = volume; }
        public void SetTurned(Dictionary<int, double> now) { lock (gate) turned = now; }
        // How loud a frequency is: by the player's own choice here and by the aircraft's knob.
        double LoudOf(int frequency)
        {
            double own, knob;
            return (volumes.TryGetValue(frequency, out own) ? own : 1) * (turned.TryGetValue(frequency, out knob) ? knob : 1);
        }
        public void SetDeaf(IEnumerable<int> frequencies) { var now = new HashSet<int>(frequencies); lock (gate) deaf = now; }
        public bool IsMuted(string tag) { lock (gate) return muted.Contains(tag); }
        // The tag of somebody who has talked, or null.
        public string TagOf(string name) { lock (gate) { foreach (var it in speakers.Values) if (string.Equals(it.Name, name, StringComparison.OrdinalIgnoreCase)) return it.Tag; } return null; }
        public void Mute(string tag, bool on) { lock (gate) { if (on) muted.Add(tag); else muted.Remove(tag); } }
        public string[] Muted { get { lock (gate) { var all = new string[muted.Count]; muted.CopyTo(all); return all; } } }

        // Who is heard now.
        public List<Speaker> Heard { get { lock (gate) { var found = new List<Speaker>(); foreach (var it in speakers.Values) if (it.Talking && !muted.Contains(it.Tag) && !deaf.Contains(it.Frequency)) found.Add(it); return found; } } }

        public void Forget() { lock (gate) speakers.Clear(); }

        public void Fill(float[] frame)
        {
            Array.Clear(frame, 0, frame.Length);
            lock (gate)
            {
                var talking = new Dictionary<int, int>();
                foreach (var it in speakers.Values)
                {
                    bool sound = it.Next(one, Effect); // also if nobody hears it, so that it goes on in time
                    if (!sound || muted.Contains(it.Tag) || deaf.Contains(it.Frequency)) continue;
                    double volume = LoudOf(it.Frequency);
                    for (int i = 0; i < frame.Length; i++) frame[i] += (float)(one[i] * volume);
                    if (!it.Talking) continue;
                    int count;
                    talking.TryGetValue(it.Frequency, out count);
                    talking[it.Frequency] = count + 1;
                }
                foreach (var it in talking)
                {
                    if (it.Value < 2) continue;
                    // Two at once: neither can be understood, as in a real one.
                    double volume = LoudOf(it.Key);
                    for (int i = 0; i < frame.Length; i++)
                    {
                        squeal += 2 * Math.PI * 1150 / Format.Rate;
                        frame[i] = (float)(frame[i] * 0.25 + 0.16 * volume * Math.Sin(squeal));
                    }
                }
                for (int i = 0; i < frame.Length; i++) frame[i] = (float)Math.Max(-1, Math.Min(1, frame[i] * Volume));
            }
        }
    }
}
