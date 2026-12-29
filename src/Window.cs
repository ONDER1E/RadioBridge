// The window: who you are on the radio, who is talking, the frequencies, and the settings.
using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.Drawing;
using System.IO;
using System.Reflection;
using System.Threading;
using System.Windows.Forms;

[assembly: AssemblyTitle("RadioBridge")]
[assembly: AssemblyVersion("1.2.0.0")]

namespace RadioBridge
{
    public sealed class Window : Form
    {
        static readonly Color Back = Color.FromArgb(24, 27, 32), Card = Color.FromArgb(36, 41, 48), Words = Color.FromArgb(232, 236, 240), Soft = Color.FromArgb(150, 160, 172);
        static readonly Color Air = Color.FromArgb(178, 46, 42), Hear = Color.FromArgb(33, 118, 74), Blue = Color.FromArgb(47, 125, 225);
        const int MostHeard = 30, Tall = 722;

        readonly bool look; // only shows itself, for pictures: no devices and no server
        readonly Settings settings;
        readonly Radio radio = new Radio();
        readonly ConcurrentQueue<float[]> echo = new ConcurrentQueue<float[]>();
        readonly RadioSound own = new RadioSound();
        Line line;
        SignIn signing;
        Device microphone, headphones;
        volatile string talkKey;
        volatile bool echoing;
        double gain; // of the microphone. Written whole, so any thread may read it
        List<string> before; // what was down as the player began to choose a key
        int triedAt;

        readonly Label who = new Label { Font = new Font("Segoe UI Semibold", 17), AutoSize = false, Height = 34, Dock = DockStyle.Top };
        readonly Label state = new Label { ForeColor = Soft, AutoSize = false, Height = 40, Dock = DockStyle.Top };
        readonly Label air = new Label { Font = new Font("Segoe UI Semibold", 13), TextAlign = ContentAlignment.MiddleCenter, Height = 46, Dock = DockStyle.Top, BackColor = Card };
        readonly DataGridView grid = new DataGridView { Height = 150, Dock = DockStyle.Top };
        readonly TextBox more = new TextBox { Width = 90 };
        readonly Button add = Press("Add frequency");
        readonly Label atisTitle = new Label { Text = "ATIS. Tick it to broadcast it from this computer", ForeColor = Soft, Height = 24, Dock = DockStyle.Top, TextAlign = ContentAlignment.BottomLeft };
        readonly CheckedListBox atis = new CheckedListBox { Height = 62, Dock = DockStyle.Top, BorderStyle = BorderStyle.None, IntegralHeight = false, CheckOnClick = true, BackColor = Back, ForeColor = Words };
        readonly ListBox heard = new ListBox { Height = 74, Dock = DockStyle.Top, BorderStyle = BorderStyle.None, IntegralHeight = false };
        readonly Button mute = Press("Mute");
        readonly Button key = Press("");
        readonly ComboBox microphones = Choice(), speakers = Choice();
        readonly ProgressBar level = new ProgressBar { Maximum = 100, Height = 8, Dock = DockStyle.Fill, Style = ProgressBarStyle.Continuous };
        readonly TrackBar gainBar = Bar(0, 40), volumeBar = Bar(0, 20);
        readonly CheckBox effect = Tick("Radio sound"), self = Tick("Hear yourself, to try your microphone");
        readonly Button sign = Press("Sign in");
        readonly Dictionary<string, string> chosen = new Dictionary<string, string>(); // frequency -> "h" hear, "ht" hear and talk
        string shown = "", station = "";
        bool filling;

        static Button Press(string words) { return new Button { Text = words, AutoSize = true, FlatStyle = FlatStyle.Flat, BackColor = Card, Margin = new Padding(0, 0, 8, 0), Padding = new Padding(4, 1, 4, 1) }; }
        static ComboBox Choice() { return new ComboBox { DropDownStyle = ComboBoxStyle.DropDownList, Dock = DockStyle.Fill, FlatStyle = FlatStyle.Flat, BackColor = Card, ForeColor = Words }; }
        static TrackBar Bar(int least, int most) { return new TrackBar { Minimum = least, Maximum = most, TickStyle = TickStyle.None, AutoSize = false, Height = 26, Dock = DockStyle.Fill }; }
        static CheckBox Tick(string words) { return new CheckBox { Text = words, AutoSize = true, Margin = new Padding(0, 4, 18, 0) }; }

        public Window(bool look)
        {
            this.look = look;
            settings = new Settings(look ? Path.Combine(Path.GetTempPath(), "RadioBridge-look") : Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), "RadioBridge"));
            Text = "RadioBridge";
            Font = new Font("Segoe UI", 9.5f);
            BackColor = Back;
            ForeColor = Words;
            ClientSize = new Size(470, Tall);
            Padding = new Padding(16, 12, 16, 12);
            FormBorderStyle = FormBorderStyle.FixedSingle;
            MaximizeBox = false;
            StartPosition = FormStartPosition.CenterScreen;
            Build();
            talkKey = settings["talk"] == "" ? "key 163" : settings["talk"]; // the right Ctrl key
            key.Text = TalkKey.Words(talkKey);
            effect.Checked = settings["effect"] != "off";
            volumeBar.Value = Math.Max(0, Math.Min(20, (int)settings.Number("volume", 12)));
            gainBar.Value = Math.Max(0, Math.Min(40, (int)settings.Number("gain", 10)));
            foreach (var one in settings["muted"].Split(',')) if (one != "") radio.Mixer.Mute(one, true);
            Heard_();
            Listen();
            var timer = new System.Windows.Forms.Timer { Interval = 80, Enabled = true };
            timer.Tick += delegate { Step(); };
            FormClosing += delegate { timer.Stop(); radio.Announcer.Dispose(); Quiet(); if (line != null) line.Dispose(); if (signing != null) signing.Dispose(); };
            Fill_(microphones, true, settings["microphone"]);
            Fill_(speakers, false, settings["speakers"]);
            if (!look && settings.Secret != "") Connect();
        }

        void Build()
        {
            grid.BackgroundColor = grid.GridColor = Back;
            grid.BorderStyle = BorderStyle.None;
            grid.RowHeadersVisible = grid.AllowUserToAddRows = grid.AllowUserToDeleteRows = grid.AllowUserToResizeRows = grid.AllowUserToResizeColumns = false;
            grid.EnableHeadersVisualStyles = false;
            grid.ColumnHeadersBorderStyle = DataGridViewHeaderBorderStyle.None;
            grid.CellBorderStyle = DataGridViewCellBorderStyle.None;
            grid.SelectionMode = DataGridViewSelectionMode.FullRowSelect;
            grid.MultiSelect = false;
            var look_ = new DataGridViewCellStyle { BackColor = Back, ForeColor = Words, SelectionBackColor = Back, SelectionForeColor = Words };
            grid.DefaultCellStyle = look_;
            grid.ColumnHeadersDefaultCellStyle = new DataGridViewCellStyle { BackColor = Back, ForeColor = Soft, SelectionBackColor = Back };
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Frequency", Width = 90, ReadOnly = true });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Who", Width = 150, ReadOnly = true });
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Hear", Width = 55 });
            grid.Columns.Add(new DataGridViewCheckBoxColumn { HeaderText = "Talk", Width = 55 });
            grid.Columns.Add(new DataGridViewTextBoxColumn { HeaderText = "Volume %", Width = 78 });

            foreach (var box in new Control[] { heard, more }) { box.BackColor = Card; box.ForeColor = Words; }
            more.BorderStyle = BorderStyle.FixedSingle;
            var adding = new FlowLayoutPanel { Height = 34, Dock = DockStyle.Top, Padding = new Padding(0, 3, 0, 0) };
            adding.Controls.Add(more);
            adding.Controls.Add(add);
            var muting = new FlowLayoutPanel { Height = 36, Dock = DockStyle.Top, Padding = new Padding(0, 4, 0, 0) };
            muting.Controls.Add(mute);

            var table = new TableLayoutPanel { Dock = DockStyle.Top, Height = 176, ColumnCount = 2, RowCount = 6, Padding = new Padding(0, 6, 0, 0) };
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Absolute, 120));
            table.ColumnStyles.Add(new ColumnStyle(SizeType.Percent, 100));
            var rows = new[] { "Talk key", "Microphone", "", "Microphone level", "Headphones", "Volume" };
            var parts = new Control[] { key, microphones, level, gainBar, speakers, volumeBar };
            var heights = new[] { 34, 30, 14, 30, 30, 30 };
            for (int i = 0; i < rows.Length; i++)
            {
                table.RowStyles.Add(new RowStyle(SizeType.Absolute, heights[i]));
                table.Controls.Add(new Label { Text = rows[i], ForeColor = Soft, AutoSize = false, Dock = DockStyle.Fill, TextAlign = ContentAlignment.MiddleLeft }, 0, i);
                table.Controls.Add(parts[i], 1, i);
            }
            var ticks = new FlowLayoutPanel { Height = 30, Dock = DockStyle.Top };
            ticks.Controls.Add(effect);
            ticks.Controls.Add(self);
            sign.Dock = DockStyle.Bottom;
            sign.Height = 36;
            sign.BackColor = Blue;
            var title = new Label { Text = "Heard lately. Choose somebody to mute them", ForeColor = Soft, Height = 24, Dock = DockStyle.Top, TextAlign = ContentAlignment.BottomLeft };
            // What is docked last is on top.
            foreach (var one in new Control[] { sign, ticks, table, muting, heard, title, atis, atisTitle, adding, grid, air, state, who }) Controls.Add(one);
        }

        void Listen()
        {
            sign.Click += delegate { Sign(); };
            key.Click += delegate { before = TalkKey.Down(); key.Text = "Press a key, or a mouse or stick button. Esc: as it was"; };
            effect.CheckedChanged += delegate { radio.Mixer.Effect = effect.Checked; settings["effect"] = effect.Checked ? "" : "off"; };
            radio.Mixer.Effect = effect.Checked;
            self.CheckedChanged += delegate { echoing = self.Checked; Sounds(); };
            EventHandler loud = delegate { gain = Math.Pow(gainBar.Value / 10.0, 2); radio.Mixer.Volume = Math.Pow(volumeBar.Value / 12.0, 2); settings.SetNumber("gain", gainBar.Value); settings.SetNumber("volume", volumeBar.Value); };
            gainBar.ValueChanged += loud;
            volumeBar.ValueChanged += loud;
            loud(null, null);
            microphones.SelectedIndexChanged += delegate { if (filling) return; settings["microphone"] = microphones.SelectedIndex > 0 ? microphones.Text : ""; Sounds(); };
            speakers.SelectedIndexChanged += delegate { if (filling) return; settings["speakers"] = speakers.SelectedIndex > 0 ? speakers.Text : ""; Sounds(); };
            mute.Click += delegate
            {
                var one = heard.SelectedItem as Met;
                if (one == null) return;
                radio.Mixer.Mute(one.Tag, !radio.Mixer.IsMuted(one.Tag));
                settings["muted"] = string.Join(",", radio.Mixer.Muted);
                Heard_();
            };
            heard.SelectedIndexChanged += delegate { Heard_(); };
            add.Click += delegate
            {
                int khz = Radio.Khz(more.Text.Trim().Replace(',', '.'));
                if (signing != null) { signing.Paste(more.Text); more.Text = ""; return; }
                more.Text = "";
                if (khz < 118000 || khz >= 137000) return;
                if (!radio.You.IsController) { radio.Tune(Radio.Mhz(khz)); return; }
                chosen[Radio.Mhz(khz)] = "h";
                Choose();
            };
            atis.ItemCheck += (sender, e) =>
            {
                if (filling || e.Index >= airports.Count) return;
                radio.Broadcast(airports[e.Index], e.NewValue == CheckState.Checked);
                if (radio.Announcer.Problem != "") MessageBox.Show(this, radio.Announcer.Problem, "RadioBridge");
            };
            grid.CellContentClick += (sender, e) => { if (e.RowIndex >= 0 && (e.ColumnIndex == 2 || e.ColumnIndex == 3)) grid.CommitEdit(DataGridViewDataErrorContexts.Commit); };
            grid.CellValueChanged += (sender, e) =>
            {
                if (filling || e.RowIndex < 0) return;
                var row = grid.Rows[e.RowIndex];
                var frequency = (string)row.Cells[0].Value;
                int percent;
                if (e.ColumnIndex == 4)
                {
                    int.TryParse(Convert.ToString(row.Cells[4].Value), out percent);
                    radio.Mixer.SetVolume(Radio.Khz(frequency), Math.Max(0, Math.Min(200, percent)) / 100.0);
                    return;
                }
                bool hear = (bool)row.Cells[2].Value, talk = (bool)row.Cells[3].Value;
                if (!radio.You.IsController)
                {
                    // The radio that the pilot talks on changes to what is ticked. If the other one has that already, they talk on that one from now.
                    if (hear || talk) radio.Tune(frequency);
                    shown = "";
                    return;
                }
                chosen[frequency] = talk ? "ht" : hear ? "h" : "";
                Choose();
            };
        }

        // Tells the server which frequencies a controller wants besides the own one.
        void Choose()
        {
            var rx = new List<string>();
            var tx = new List<string>();
            foreach (var one in chosen) { if (one.Value != "") rx.Add(one.Key); if (one.Value == "ht") tx.Add(one.Key); }
            radio.Choose(rx, tx);
            shown = "";
        }

        void Fill_(ComboBox box, bool input, string name)
        {
            filling = true;
            box.Items.Clear();
            box.Items.Add("The one that Windows uses");
            if (!look) foreach (var one in Device.Names(input)) box.Items.Add(one);
            int at = name == "" ? 0 : box.Items.IndexOf(name);
            box.SelectedIndex = Math.Max(0, at);
            filling = false;
        }

        // ---- Signing in and the connection

        string Website { get { return Start.Site != "" ? Start.Site : settings["site"]; } }

        void Sign()
        {
            if (signing != null) { Process.Start(signing.Address); return; } // the browser page was closed, or never came
            if (line != null && radio.End != "") { Connect(); return; }
            if (settings.Secret != "" && (line == null || !line.KeyIsOld))
            {
                settings.Secret = "";
                if (line != null) line.Dispose();
                line = null;
                radio.Begin();
                Sounds();
                return;
            }
            if (Website == "" && !AskSite()) return;
            var now = signing = new SignIn(Website);
            Process.Start(now.Begin());
            new Thread(() =>
            {
                bool fine = now.Wait(1800); // signing in to Roblox and Discord takes a while the first time
                if (IsHandleCreated && !IsDisposed) BeginInvoke((Action)delegate
                {
                    if (signing != now) return;
                    signing = null;
                    now.Dispose();
                    if (fine) { settings.Secret = now.Key; settings["name"] = now.Name; Connect(); Activate(); }
                    else if (!string.IsNullOrEmpty(now.Problem)) MessageBox.Show(this, now.Problem, "RadioBridge");
                });
            }) { IsBackground = true }.Start();
        }

        // Only for a copy that was built without a website.
        bool AskSite()
        {
            using (var form = new Form { Text = "RadioBridge", ClientSize = new Size(380, 100), FormBorderStyle = FormBorderStyle.FixedDialog, StartPosition = FormStartPosition.CenterParent, MaximizeBox = false, MinimizeBox = false })
            {
                var box = new TextBox { Left = 12, Top = 34, Width = 356, Text = "https://" };
                var fine = new Button { Text = "OK", Left = 293, Top = 66, DialogResult = DialogResult.OK };
                form.Controls.Add(new Label { Text = "The address of the website to sign in at:", Left = 12, Top = 10, AutoSize = true });
                form.Controls.Add(box);
                form.Controls.Add(fine);
                form.AcceptButton = fine;
                if (form.ShowDialog(this) != DialogResult.OK) return false;
                Uri address;
                if (!Uri.TryCreate(box.Text.Trim(), UriKind.Absolute, out address) || (address.Scheme != "https" && !address.IsLoopback)) return false; // the key must not go out in the open
                settings["site"] = address.GetLeftPart(UriPartial.Authority);
                return true;
            }
        }

        void Connect()
        {
            if (line != null) line.Dispose();
            chosen.Clear();
            line = new Line(radio, Website, settings.Secret);
            Sounds();
        }

        // ---- Sound

        void Quiet()
        {
            if (microphone != null) microphone.Dispose();
            if (headphones != null) headphones.Dispose();
            microphone = headphones = null;
        }

        // The devices are only open while somebody can talk, or tries the microphone.
        void Sounds()
        {
            Quiet();
            if (look || (line == null && !echoing)) return;
            Hear_();
            Speak_();
        }

        // Without a microphone one still hears everybody.
        void Speak_()
        {
            triedAt = Environment.TickCount;
            if (microphone != null) microphone.Dispose();
            microphone = Device.Count(true) == 0 ? null : new Device(true, microphones.SelectedIndex > 0 ? microphones.Text : "", frame =>
            {
                radio.Microphone(frame, TalkKey.Held(talkKey) && before == null, gain);
                if (!echoing || echo.Count > 8) return;
                var copy = (float[])frame.Clone();
                if (radio.Mixer.Effect) own.Apply(copy, 1, 1);
                echo.Enqueue(copy);
            });
        }

        void Hear_()
        {
            triedAt = Environment.TickCount;
            if (headphones != null) headphones.Dispose();
            headphones = Device.Count(false) == 0 ? null : new Device(false, speakers.SelectedIndex > 0 ? speakers.Text : "", frame =>
            {
                radio.Mixer.Fill(frame);
                float[] back;
                if (echoing && echo.TryDequeue(out back)) for (int i = 0; i < frame.Length; i++) frame[i] = Math.Max(-1, Math.Min(1, frame[i] + (float)(back[i] * radio.Mixer.Volume)));
            });
        }

        // ---- Showing it

        sealed class Met
        {
            public string Name, Tag, At;
            public bool Muted;
            public override string ToString() { return At + "   " + Name + (Muted ? "   (muted)" : ""); }
        }
        readonly List<Met> met = new List<Met>(); // the newest first

        void Heard_()
        {
            filling = true;
            foreach (var one in met) one.Muted = radio.Mixer.IsMuted(one.Tag);
            var now = heard.SelectedItem;
            bool same = heard.Items.Count == met.Count;
            for (int i = 0; same && i < met.Count; i++) same = heard.Items[i] == met[i];
            if (!same)
            {
                heard.BeginUpdate();
                heard.Items.Clear();
                foreach (var one in met) heard.Items.Add(one);
                heard.SelectedItem = now;
                heard.EndUpdate();
            }
            heard.Invalidate();
            var chosen_ = heard.SelectedItem as Met;
            mute.Visible = chosen_ != null;
            mute.Text = chosen_ == null ? "" : (chosen_.Muted ? "Hear " : "Mute ") + chosen_.Name + (chosen_.Muted ? " again" : "");
            filling = false;
        }

        void Step()
        {
            if (before != null)
            {
                var down = TalkKey.Down();
                before.RemoveAll(one => !down.Contains(one));
                down.RemoveAll(before.Contains);
                if (down.Count > 0)
                {
                    if (down[0] != "key 27") { talkKey = down[0]; settings["talk"] = talkKey; } // Esc
                    before = null;
                    key.Text = TalkKey.Words(talkKey);
                }
            }
            // One that was plugged in or out is tried again, without stopping the other.
            bool wanted = !look && (line != null || echoing), mute_ = wanted && !Good(microphone), deaf = wanted && !Good(headphones);
            if ((mute_ || deaf) && unchecked(Environment.TickCount - triedAt) > 3000)
            {
                if (deaf && (headphones != null || Device.Count(false) > 0)) Hear_();
                if (mute_ && (microphone != null || Device.Count(true) > 0)) Speak_();
                triedAt = Environment.TickCount;
            }

            var you = radio.You;
            bool ended = line != null && (line.KeyIsOld || radio.End != "");
            Set(who, you.Kind == "none" ? (line == null && !look ? "RadioBridge" : ended ? "Not on the radio" : settings["name"]) : you.Name);
            Set(state, line == null && !look ? (signing != null ? signing.Problem ?? "Go on in your browser. If it says that it cannot connect, copy its address\ninto the box below." : "Talk to controllers and pilots as on a real radio.\nSign in first.")
                : ended ? line.State
                : line != null && !line.Connected ? line.State
                : you.Kind == "none" ? "You are neither flying nor controlling. In the game, go to the mode sim and play."
                : you.IsController ? you.Says + ", " + string.Join("  ", you.Tx) : Aircraft(you));
            Set(sign, signing != null ? "Open the page again" : line == null && !look ? "Sign in" : line != null && line.KeyIsOld ? "Sign in again" : radio.End != "" ? "Connect again" : "Sign out " + settings["name"]);

            var now = radio.Mixer.Heard;
            foreach (var one in now)
            {
                if (one.Name == "" || (met.Count > 0 && met[0].Tag == one.Tag && met[0].Name == one.Name)) continue;
                met.RemoveAll(old => old.Tag == one.Tag);
                met.Insert(0, new Met { Name = one.Name, Tag = one.Tag, At = DateTime.Now.ToString("HH:mm") });
                if (met.Count > MostHeard) met.RemoveAt(met.Count - 1);
                Heard_();
            }
            var names = new List<string>();
            foreach (var one in now) names.Add(one.Name + "  " + Radio.Mhz(one.Frequency));
            bool can = you.Tx.Length > 0 && !ended;
            air.BackColor = radio.Talking ? Air : now.Count > 0 ? Hear : Card;
            Set(air, radio.Stuck ? "Your talk key is stuck. Nobody hears you" : radio.Talking ? "ON AIR  " + string.Join("  ", you.Tx) : now.Count > 0 ? string.Join("     ", names)
                : deaf ? "There are no headphones, or they cannot be opened" : mute_ && can ? "Only listening: no microphone" : can ? "Hold " + TalkKey.Words(talkKey) + " to talk" : "");
            more.Visible = add.Visible = signing != null || you.Kind != "none";
            more.Width = signing != null ? 260 : 90;
            Set(add, signing != null ? "Use this address" : you.IsController ? "Add frequency" : "Set radio");
            level.Value = Math.Max(0, Math.Min(100, (int)(radio.Level * 100)));
            Frequencies(you);
            Reports(you);
        }

        static bool Good(Device one) { return one != null && one.Works && !one.Gone; }
        static void Set(Control one, string words) { if (one.Text != words) one.Text = words; }

        readonly List<string> airports = new List<string>(); // as they are in the list
        void Reports(You you)
        {
            var all = you.IsController ? radio.Atis : new List<Atis>();
            bool show = all.Count > 0;
            int rows = Math.Min(all.Count, 4);
            if (atisRows != rows)
            {
                // It takes most of its room from its neighbours, so that the window still fits a small screen.
                atisRows = rows;
                atis.Visible = atisTitle.Visible = show;
                atis.Height = rows * 20 + 4;
                grid.Height = show ? 132 : 150;
                heard.Height = show ? 56 : 74;
                ClientSize = new Size(ClientSize.Width, Tall + (show ? atis.Height + atisTitle.Height - 36 : 0));
            }
            Set(atisTitle, radio.Announcer.Problem != "" ? radio.Announcer.Problem : "ATIS. Tick it to broadcast it from this computer");
            filling = true;
            bool same = airports.Count == all.Count;
            for (int i = 0; same && i < all.Count; i++) same = airports[i] == all[i].Airport;
            if (!same)
            {
                airports.Clear();
                atis.Items.Clear();
                foreach (var one in all) { airports.Add(one.Airport); atis.Items.Add(""); }
            }
            for (int i = 0; i < all.Count; i++)
            {
                var words = all[i].Airport + "   " + string.Join("  ", all[i].Frequencies) + "   " + all[i].Status;
                if ((string)atis.Items[i] != words) atis.Items[i] = words;
                if (atis.GetItemChecked(i) != all[i].On) atis.SetItemChecked(i, all[i].On);
            }
            filling = false;
        }
        // What the radios of an aircraft have: one that is talked on, and maybe others that are only heard.
        static string Aircraft(You you)
        {
            var others = new List<string>(you.Rx);
            if (you.Tx.Length > 0) others.Remove(you.Tx[0]);
            string talk = you.Tx.Length > 0 ? (Array.IndexOf(you.Rx, you.Tx[0]) >= 0 ? "You talk on " + you.Tx[0] : "You talk on " + you.Tx[0] + ", but it is turned down") : "No radio is chosen to talk on";
            return talk + (others.Count > 0 ? ", and also hear " + string.Join("  ", others) : "") + ".\nTick another frequency to change it, or type in the game: freq 118.505";
        }

        int atisRows = -1;

        void Frequencies(You you)
        {
            if (you.Name != station) { station = you.Name; chosen.Clear(); }
            var near = radio.Near;
            var lines = new List<string[]>();
            foreach (var one in near) if (!lines.Exists(l => l[0] == one.Frequency)) lines.Add(new[] { one.Frequency, one.Name });
            foreach (var one in you.Rx) if (!lines.Exists(l => l[0] == one)) lines.Add(new[] { one, "" });
            if (you.Kind == "pilot" && !lines.Exists(l => l[0] == "122.800")) lines.Add(new[] { "122.800", "" });
            foreach (var one in lines) if (one[0] == "122.800" && one[1] == "") one[1] = "Everybody";
            var now = you.Kind + "|" + string.Join(",", you.Rx) + "|" + string.Join(",", you.Tx) + "|" + string.Join(",", lines.ConvertAll(l => l[0] + l[1]));
            if (now == shown) return;
            shown = now;
            filling = true;
            var volumes = new Dictionary<string, object>();
            foreach (DataGridViewRow row in grid.Rows) volumes[(string)row.Cells[0].Value] = row.Cells[4].Value;
            grid.Rows.Clear();
            for (int i = 0; i < lines.Count; i++)
            {
                object volume;
                var l = lines[i];
                grid.Rows.Add(l[0], l[1], Array.IndexOf(you.Rx, l[0]) >= 0, Array.IndexOf(you.Tx, l[0]) >= 0, volumes.TryGetValue(l[0], out volume) ? volume : "100");
                if (Array.IndexOf(you.Rx, l[0]) < 0) grid.Rows[i].DefaultCellStyle.ForeColor = grid.Rows[i].DefaultCellStyle.SelectionForeColor = Soft;
            }
            grid.ClearSelection();
            filling = false;
        }

        // Draws the window with a pretend controller or pilot into a picture, away from the screen.
        public static void Picture(string file, bool pilot)
        {
            using (var window = new Window(true) { StartPosition = FormStartPosition.Manual, Location = new Point(-4000, -4000), ShowInTaskbar = false })
            {
                window.Pretend(pilot);
                window.Show();
                for (int i = 0; i < 20; i++) { Application.DoEvents(); Thread.Sleep(20); }
                using (var picture = new Bitmap(window.Width, window.Height))
                {
                    window.DrawToBitmap(picture, new Rectangle(Point.Empty, window.Size));
                    picture.Save(file);
                }
            }
        }

        // What that picture shows.
        void Pretend(bool pilot)
        {
            settings["name"] = "Player";
            if (pilot) radio.HearText("{\"you\":{\"kind\":\"pilot\",\"name\":\"BAW9N\",\"rx\":[\"118.505\",\"121.500\"],\"tx\":[\"118.505\"],\"loud\":{\"118.505\":1,\"121.500\":0.4}},\"near\":[[\"121.905\",\"EGLL_GND\"],[\"118.505\",\"EGLL_TWR\"]]}");
            else radio.HearText("{\"you\":{\"kind\":\"controller\",\"name\":\"EGLL_TWR\",\"says\":\"Heathrow Tower\",\"rx\":[\"118.505\",\"121.905\"],\"tx\":[\"118.505\"]},\"near\":[[\"121.980\",\"EGLL_DEL\"],[\"121.905\",\"EGLL_GND\"],[\"118.505\",\"EGLL_TWR\"],[\"119.730\",\"EGLL_APP\"]],\"atis\":[{\"id\":\"EGLL\",\"freqs\":[\"128.080\",\"121.935\"],\"on\":true,\"who\":9,\"letter\":\"S\",\"heard\":true}]}");
            var coder = new Coder();
            foreach (var name in new[] { "EZY41TK", "DLH9CK", "BAW123" })
            {
                int number = name.Length * 7 + name[0];
                radio.Mixer.Meet(number, name, name);
                met.Insert(0, new Met { Name = name, Tag = name, At = DateTime.Now.ToString("HH:mm") });
            }
            Heard_();
            int last = "BAW123".Length * 7 + 'B';
            for (int i = 0; i < 8; i++) radio.Mixer.Put(last, 118505, 240, coder.Encode(new float[Format.Frame]));
            radio.Mixer.Fill(new float[Format.Frame]);
        }
    }
}
