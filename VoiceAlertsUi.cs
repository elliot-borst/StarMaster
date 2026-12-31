using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using Path = System.IO.Path;

namespace StarMaster {
    // The Voice Alerts tab: on / off, the voice, the radio effect, the master volume, a live status, and for every callout an on / off switch,
    // a 0-200 % volume and a Test button. No scrolling (user rule): four columns, and the Graphics side panel is hidden here.
    // The columns of callouts: equal widths while every name fits beside a full slider. In a small window each column gets the width
    // its names need, and all sliders give up the same amount.
    public class VoiceColumns : Panel {
        public const double Slider = 96;
        double[] widths = new double[0];
        protected override Size MeasureOverride(Size avail) {
            int n = InternalChildren.Count; double[] need = new double[n]; double total = 0, widest = 0, h = 0;
            for (int i = 0; i < n; i++) { InternalChildren[i].Measure(new Size(double.PositiveInfinity, avail.Height)); need[i] = InternalChildren[i].DesiredSize.Width + Slider; total += need[i]; widest = Math.Max(widest, need[i]); }
            double all = double.IsInfinity(avail.Width) ? widest * n : avail.Width; widths = new double[n];
            for (int i = 0; i < n; i++) { widths[i] = Math.Max(0, widest * n <= all ? all / n : need[i] + (all - total) / n); InternalChildren[i].Measure(new Size(widths[i], avail.Height)); h = Math.Max(h, InternalChildren[i].DesiredSize.Height); }
            return new Size(all, h);
        }
        protected override Size ArrangeOverride(Size s) {
            double x = 0; for (int i = 0; i < widths.Length; i++) { InternalChildren[i].Arrange(new Rect(x, 0, widths[i], s.Height)); x += widths[i]; }
            return s;
        }
    }

    public partial class MainWindow {
        bool voiceOn, telOn;   // telOn: the game sends telemetry in at least one version (TelRefresh)
        bool VoiceRuns { get { return voiceOn && telOn; } }   // the player's choice is kept while telemetry is off
        Border voiceTelDot, voiceTelBtn, voiceSwitch; TextBlock voiceTelLine; int voiceMaster = 100;
        readonly Dictionary<string, int> voiceVols = new Dictionary<string, int>();
        readonly HashSet<string> voiceMutes = new HashSet<string>();
        FrameworkElement voicePanel; Action<bool> voiceSet; Border voiceDot, voiceDot2; TextBlock voiceLine, voiceLine2, voiceMasterPct;
        MonSlider voiceMasterSlider; string voiceName = "gb_f"; bool voiceRadio = true; Dropdown voicePick; Action<bool> voiceRadioSet;
        readonly Dictionary<string, Action> voiceRowSync = new Dictionary<string, Action>();

        // config.txt: voice_on=1, voice_master=100, voice_vol=pull_up:120,terrain:80, voice_mute=hit,systems
        // the callouts that had another name before v232, so a player's volumes and mutes stay
        static readonly Dictionary<string, string> VoiceOldIds = new Dictionary<string, string> { { "chaff", "launch_noise" }, { "drives_damaged", "engine_damage" }, { "drives_critical", "engines_critical" }, { "flares_low", "decoys_low" }, { "flares_out", "decoys_out" },
            { "chaff_low", "noise_low" }, { "chaff_out", "noise_out" }, { "surfaces_warning", "surfaces" }, { "weapon_inop", "weapon_down" }, { "bingo_fuel", "hydrogen_low" }, { "bingo_quantum", "quantum_low" }, { "quantum_on", "quantum_ready" }, { "quantum_complete", "quantum_arrived" } };
        static string VoiceId(string id) { string now; id = id.Trim(); return VoiceOldIds.TryGetValue(id, out now) ? now : id; }
        void VoiceConfig(string k, string v) {
            if (k == "voice_on") voiceOn = v == "1";
            else if (k == "voice_name") { if (VoiceAudio.Voices.Any(x => x.Id == v)) voiceName = v; }
            else if (k == "voice_radio") voiceRadio = v == "1";
            else if (k == "voice_master") { int m; if (int.TryParse(v, out m)) voiceMaster = Round10(m); }
            else if (k == "voice_vol") foreach (string p in v.Split(',')) { string[] kv = p.Split(':'); int x; if (kv.Length == 2 && int.TryParse(kv[1], out x)) voiceVols[VoiceId(kv[0])] = Round10(x); }
            else if (k == "voice_mute") foreach (string p in v.Split(',')) if (p.Trim().Length > 0) voiceMutes.Add(VoiceId(p));
        }
        void VoiceSaveConfig(StringBuilder sb) {
            sb.AppendLine("voice_on=" + (voiceOn ? "1" : "0"));
            sb.AppendLine("voice_name=" + voiceName);
            sb.AppendLine("voice_radio=" + (voiceRadio ? "1" : "0"));
            sb.AppendLine("voice_master=" + voiceMaster);
            sb.AppendLine("voice_vol=" + string.Join(",", voiceVols.Where(kv => kv.Value != 100).Select(kv => kv.Key + ":" + kv.Value)));
            sb.AppendLine("voice_mute=" + string.Join(",", voiceMutes));
        }

        static int Round10(int v) { return (Math.Max(0, Math.Min(200, v)) + 5) / 10 * 10; }   // the sliders move in 10 % steps

        void VoiceInit() {
            try { VoiceHost.Init(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "voice")); } catch (Exception e) { VoiceHost.LastError = e.Message; return; }
            foreach (KeyValuePair<string, int> kv in voiceVols) VoiceHost.Audio.SetVolume(kv.Key, kv.Value / 100.0);
            foreach (string m in voiceMutes) VoiceHost.Audio.SetMute(m, true);
            VoiceHost.Audio.Voice = voiceName; VoiceHost.Audio.Radio = voiceRadio; VoiceHost.GunName = GunName;
            VoiceHost.Audio.Master = voiceMaster / 100.0;
            VoiceApply(false);
        }
        // a gun's name in the game: from our own list, or for a newer gun from the game's text file. Called on the telemetry thread.
        static Dictionary<string, string> gunList;
        string GunName(string cls) {
            if (gunList == null) {
                Dictionary<string, string> d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
                try { foreach (string l in File.ReadAllLines(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, @"voice\guns.txt"))) { int eq = l.IndexOf('='); if (eq > 0 && l[0] != '#') d[l.Substring(0, eq)] = l.Substring(eq + 1); } } catch { }
                gunList = d;
            }
            string n = ItemNames.Find(gunList, cls); if (n != null) return n;
            Dictionary<string, string> game = NamesMap(); return game == null ? null : ItemNames.Find(game, cls);
        }
        void VoiceApply(bool user) {
            VoiceHost.SetOn(VoiceRuns);
            if (VoiceRuns) Stream(true);
            else if (user && !(screenOn && SecondScreen.Running) && !SpawnWanted) Stream(false);   // the second screen may still need it
            if (voiceSet != null) voiceSet(VoiceRuns);
            VoiceRefresh();
        }

        FrameworkElement VoicePanel() {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(22, 18, 22, 16), Margin = new Thickness(0, 14, 0, 0), VerticalAlignment = VerticalAlignment.Stretch };
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });

            // ---- top: title + switch + master on the left, status on the right
            Grid top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            StackPanel l = new StackPanel();
            l.Children.Add(new TextBlock { Text = "Voice alerts", Foreground = Ui.Text, FontSize = Ui.FsTitle, FontWeight = FontWeights.SemiBold });
            Grid sw = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            sw.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) }); sw.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sw.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) }); sw.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sw.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); sw.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sw.Children.Add(new TextBlock { Text = "Voice alerts", Foreground = Ui.Dim, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center });
            voiceSwitch = Toggle(false, delegate (bool v) { if (telOn) { voiceOn = v; SaveConfig(); } VoiceApply(true); }, out voiceSet); Grid.SetColumn(voiceSwitch, 1); sw.Children.Add(voiceSwitch);
            voiceSwitch.ToolTip = "Turn off the ship computer voice in the game if you don't want to hear both";
            TextBlock ml = new TextBlock { Text = "Master volume", Foreground = Ui.Dim, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) }; Grid.SetColumn(ml, 3); sw.Children.Add(ml);
            voiceMasterSlider = new MonSlider(voiceMaster / 2, 5, delegate (int pct) { voiceMaster = pct * 2; if (VoiceHost.Audio != null) VoiceHost.Audio.Master = voiceMaster / 100.0; voiceMasterPct.Text = voiceMaster + " %"; SaveConfig(); }, 160);
            voiceMasterSlider.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(voiceMasterSlider, 4); sw.Children.Add(voiceMasterSlider);
            voiceMasterPct = new TextBlock { Text = voiceMaster + " %", Foreground = Ui.Text, FontSize = Ui.FsDetail, FontFamily = Ui.Mono, Width = 50, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(voiceMasterPct, 5); sw.Children.Add(voiceMasterPct);
            l.Children.Add(sw);
            StackPanel who = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 12, 0, 0) };
            who.Children.Add(new TextBlock { Text = "Voice", Foreground = Ui.Dim, FontSize = Ui.FsDetail, Width = 130, VerticalAlignment = VerticalAlignment.Center });
            voicePick = new Dropdown(VoiceAudio.Voices.Select(x => x.Name).ToArray(), VoiceAudio.Voices.First(x => x.Id == voiceName).Name, 170);
            voicePick.OnChange = delegate (string n) { voiceName = VoiceAudio.Voices.First(x => x.Name == n).Id; if (VoiceHost.Audio != null) { VoiceHost.Audio.Voice = voiceName; VoiceSample(); } SaveConfig(); };
            who.Children.Add(voicePick);
            who.Children.Add(new TextBlock { Text = "Radio effect", Foreground = Ui.Dim, FontSize = Ui.FsDetail, Margin = new Thickness(28, 0, 12, 0), VerticalAlignment = VerticalAlignment.Center });
            Border radio = Toggle(voiceRadio, delegate (bool v) { voiceRadio = v; if (VoiceHost.Audio != null) { VoiceHost.Audio.Radio = v; VoiceSample(); } SaveConfig(); }, out voiceRadioSet); radio.ToolTip = "The voice sounds as if it comes over the ship's radio"; who.Children.Add(radio);
            l.Children.Add(who);
            top.Children.Add(l);
            StackPanel r = new StackPanel { Margin = new Thickness(24, 4, 0, 0) };
            StackPanel tel = (StackPanel)StatusLine(out voiceTelDot, out voiceTelLine); voiceTelLine.MaxWidth = 460; r.Children.Add(tel);
            voiceTelBtn = Btn("Switch it on", Ui.AccentGrad(), Ui.Ink, true, delegate { TelWrite(true, true); }); voiceTelBtn.Padding = new Thickness(12, 0, 12, 0); voiceTelBtn.Height = 28; voiceTelBtn.Margin = new Thickness(12, 0, 0, 0); tel.Children.Add(voiceTelBtn);
            r.Children.Add(StatusLine(out voiceDot, out voiceLine)); voiceLine.MaxWidth = 620;
            r.Children.Add(StatusLine(out voiceDot2, out voiceLine2)); voiceLine2.MaxWidth = 620;
            Border reset = Btn("Reset audio", Ui.Card2, Ui.Text, false, VoiceReset); reset.Padding = new Thickness(12, 0, 12, 0); reset.Height = 28; reset.HorizontalAlignment = HorizontalAlignment.Left; reset.Margin = new Thickness(17, 4, 0, 0);
            reset.ToolTip = "Every callout back to 100 %, nothing muted, master volume 100 %";
            r.Children.Add(reset);
            Grid.SetColumn(r, 1); top.Children.Add(r);
            root.Children.Add(top);

            // ---- the callouts, four columns by group
            VoiceColumns cols = new VoiceColumns { Margin = new Thickness(0, 16, 0, 0) }; Grid.SetRow(cols, 1);
            string[][] layout = {
                new[] { "Ground", "pull_up", "terrain", "sink_rate", "too_low_gear", "surfaces", "proximity", "|Ship voice", "quantum_ready", "quantum_jump", "quantum_arrived", "quantum_off", "systems" },
                new[] { "Combat", "missile", "launch_noise", "lock", "hit", "engine_damage", "engines_critical", "weapon_down", "decoys_low", "decoys_out", "noise_low", "noise_out" },
                new[] { "Flight", "takeoff", "touchdown", "gear_up", "gear_down", "vtol_on", "vtol_off", "wings_out", "wings_in", "decoupled", "coupled" },
                new[] { "Fuel & atmosphere", "hydrogen_low", "quantum_low", "boost_low", "boost_ready", "atmo_enter", "atmo_leave" } };
            Dictionary<string, VoiceAlert> byName = VoiceRules.All.ToDictionary(a => a.Id);
            for (int c = 0; c < layout.Length; c++) {
                Grid col = new Grid { Margin = new Thickness(c == 0 ? 0 : 12, 0, c == layout.Length - 1 ? 0 : 12, 0) };
                // on / off | name | spare room | volume, up to its full width | % | test
                foreach (GridLength g in new[] { new GridLength(51), GridLength.Auto, new GridLength(1, GridUnitType.Star), new GridLength(10000, GridUnitType.Star), new GridLength(37), new GridLength(26) }) col.ColumnDefinitions.Add(new ColumnDefinition { Width = g });
                col.ColumnDefinitions[3].MaxWidth = VoiceColumns.Slider;
                for (int i = 0; i < layout[c].Length; i++) {
                    string item = layout[c][i];
                    bool head = i == 0 || item.StartsWith("|"); col.RowDefinitions.Add(new RowDefinition { Height = head ? GridLength.Auto : new GridLength(28) });
                    if (head) { UIElement h = GroupHead(item.TrimStart('|'), i > 0); Grid.SetRow(h, i); Grid.SetColumnSpan(h, 6); col.Children.Add(h); }
                    else VoiceRow(col, i, byName[item]);
                }
                cols.Children.Add(col);
            }
            root.Children.Add(cols);
            card.Child = root;
            return card;
        }
        UIElement GroupHead(string text, bool gap) {
            StackPanel s = new StackPanel { Margin = new Thickness(0, gap ? 14 : 0, 0, 6) };
            s.Children.Add(new TextBlock { Text = text.ToUpperInvariant(), Foreground = Ui.Accent, FontSize = Ui.FsNote, FontWeight = FontWeights.SemiBold, FontFamily = Ui.Mono });
            s.Children.Add(new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(0, 4, 0, 0) });
            return s;
        }
        static readonly FontFamily Glyphs = new FontFamily("Segoe MDL2 Assets");
        static string LineTip(VoiceAlert a) { return a.Id == "weapon_down" ? "Says the size and name of the gun that stopped working, such as \"Size five Deadbolt offline\"" : a.Id == "systems" ? "Says which systems came on or went off, such as \"Shields offline\"" : a.Label; }
        void VoiceSample() { VoiceHost.Audio.Test(VoiceRules.All.First(a => a.Id == "missile")); }   // so the player hears what they picked
        void VoiceRow(Grid col, int row, VoiceAlert a) {
            Action<bool> show; Border sw = Toggle(true, delegate (bool on) {
                if (on) voiceMutes.Remove(a.Id); else voiceMutes.Add(a.Id);
                if (VoiceHost.Audio != null) VoiceHost.Audio.SetMute(a.Id, !on);
                voiceRowSync[a.Id](); SaveConfig();
            }, out show);
            sw.LayoutTransform = new ScaleTransform(0.8, 0.8); sw.HorizontalAlignment = HorizontalAlignment.Left;
            TextBlock label = new TextBlock { Text = a.Label, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0), ToolTip = LineTip(a) };
            Grid.SetColumn(label, 1);
            int vol; if (!voiceVols.TryGetValue(a.Id, out vol)) vol = 100;
            TextBlock pct = new TextBlock { Text = vol + "%", Foreground = Ui.Dim, FontSize = Ui.FsNote, FontFamily = Ui.Mono, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(pct, 4);
            MonSlider sl = new MonSlider(vol / 2, 5, delegate (int p) {
                int v = p * 2; voiceVols[a.Id] = v; pct.Text = v + "%";
                if (VoiceHost.Audio != null) VoiceHost.Audio.SetVolume(a.Id, v / 100.0);
                SaveConfig();
            }, VoiceColumns.Slider);
            sl.Width = double.NaN; sl.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(sl, 3);
            TextBlock test = new TextBlock { Text = "", FontFamily = Glyphs, FontSize = Ui.FsNote, Foreground = Ui.Accent, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, ToolTip = "Test - plays it now at this volume (even when it is off)" };
            Ui.Keyboard(test);
            test.MouseLeftButtonUp += delegate { if (VoiceHost.Audio != null) VoiceHost.Audio.Test(a); };
            Grid.SetColumn(test, 5);
            Action sync = delegate {
                bool m = voiceMutes.Contains(a.Id);
                show(!m); sw.ToolTip = m ? "Off - StarMaster doesn't say this one" : "On";
                label.Foreground = m ? Ui.Faint : Ui.Text;
                int v2; if (!voiceVols.TryGetValue(a.Id, out v2)) v2 = 100;
                sl.SetVal(v2 / 2); pct.Text = v2 + "%";
            };
            sync(); voiceRowSync[a.Id] = sync;
            foreach (UIElement e in new UIElement[] { sw, label, sl, pct, test }) { Grid.SetRow(e, row); col.Children.Add(e); }
        }
        void VoiceReset() {
            voiceVols.Clear(); voiceMutes.Clear(); voiceMaster = 100;
            if (VoiceHost.Audio != null) {
                foreach (VoiceAlert a in VoiceRules.All) { VoiceHost.Audio.SetVolume(a.Id, 1.0); VoiceHost.Audio.SetMute(a.Id, false); }
                VoiceHost.Audio.Master = 1.0;
            }
            voiceMasterSlider.SetVal(50); voiceMasterPct.Text = "100 %";
            foreach (Action s in voiceRowSync.Values) s();
            SaveConfig();
        }

        static readonly Dictionary<string, string> AlertLabels = VoiceRules.All.ToDictionary(a => a.Id, a => a.Label);
        void VoiceRefresh() {
            if (voiceLine == null) return;
            string ship, groundOff; List<string> active;
            bool live = VoiceHost.Snapshot(out ship, out groundOff, out active);
            if (VoiceHost.Audio == null) { voiceDot.Background = Ui.Crit; voiceLine.Text = "Voice alerts couldn't start: " + (VoiceHost.LastError ?? "the voice folder is missing"); }
            else if (!VoiceRuns) { voiceDot.Background = Ui.Faint; voiceLine.Text = "Off"; }
            else if (!LiveState.Connected) { voiceDot.Background = Ui.Warn; voiceLine.Text = "Listening - waiting for game data (" + LiveState.Status + ")"; }
            else if (!live || ship == null) { voiceDot.Background = Ui.Good; voiceLine.Text = "Listening - game data live, not in a ship"; }
            else { voiceDot.Background = Ui.Good; voiceLine.Text = "Listening - " + ship; }
            string err = VoiceHost.Audio != null ? VoiceHost.Audio.LastError : null;
            if (err == null) err = VoiceHost.LastError;
            if (err != null) { voiceDot2.Background = Ui.Crit; voiceLine2.Text = err; }
            else if (VoiceRuns && active.Count > 0) { voiceDot2.Background = Ui.Warn; voiceLine2.Text = "Now: " + string.Join(", ", active.Select(n => AlertLabels[n])); }
            else if (VoiceRuns && groundOff != null && live) { voiceDot2.Background = Ui.Faint; voiceLine2.Text = "Ground warnings off: " + groundOff; }
            else if (VoiceHost.Audio != null && VoiceHost.Audio.MissingFiles.Length > 0) { voiceDot2.Background = Ui.Warn; voiceLine2.Text = "Missing sound files (a beep plays instead): " + string.Join(", ", VoiceHost.Audio.MissingFiles); }
            else { voiceDot2.Background = Ui.Faint; voiceLine2.Text = VoiceRuns ? "No alerts right now" : !telOn ? "Needs game telemetry" : "Switch on to hear the callouts in game"; }
        }
    }
}
