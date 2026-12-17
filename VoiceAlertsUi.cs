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
    // v146: Game Settings > Voice Alerts - SC Betty's window (betty/ui.py) in StarMaster: an on/off switch, the master
    // volume, a live status line, and per callout a mute, a 0-200 % volume and a Test button. No scrolling (user rule):
    // the 38 callouts sit in four columns, and the Graphics side panel is hidden on this tab to make room.
    public partial class MainWindow {
        bool voiceOn; int voiceMaster = 100;
        readonly Dictionary<string, int> voiceVols = new Dictionary<string, int>();
        readonly HashSet<string> voiceMutes = new HashSet<string>();
        FrameworkElement voicePanel; Action<bool> voiceSet; Border voiceDot, voiceDot2; TextBlock voiceLine, voiceLine2, voiceMasterPct;
        MonSlider voiceMasterSlider;
        readonly Dictionary<string, Action> voiceRowSync = new Dictionary<string, Action>();

        // config.txt: voice_on=1, voice_master=100, voice_vol=pull_up:120,terrain:80, voice_mute=hit,systems
        void VoiceConfig(string k, string v) {
            if (k == "voice_on") voiceOn = v == "1";
            else if (k == "voice_master") { int m; if (int.TryParse(v, out m)) voiceMaster = Round10(m); }
            else if (k == "voice_vol") foreach (string p in v.Split(',')) { string[] kv = p.Split(':'); int x; if (kv.Length == 2 && int.TryParse(kv[1], out x)) voiceVols[kv[0].Trim()] = Round10(x); }
            else if (k == "voice_mute") foreach (string p in v.Split(',')) if (p.Trim().Length > 0) voiceMutes.Add(p.Trim());
        }
        void VoiceSaveConfig(StringBuilder sb) {
            sb.AppendLine("voice_on=" + (voiceOn ? "1" : "0"));
            sb.AppendLine("voice_master=" + voiceMaster);
            sb.AppendLine("voice_vol=" + string.Join(",", voiceVols.Where(kv => kv.Value != 100).Select(kv => kv.Key + ":" + kv.Value)));
            sb.AppendLine("voice_mute=" + string.Join(",", voiceMutes));
        }

        static int Round10(int v) { return Math.Max(0, Math.Min(200, (v + 5) / 10 * 10)); }   // the sliders move in 10 % steps

        void VoiceInit() {
            try { VoiceHost.Init(Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "voice")); } catch (Exception e) { VoiceHost.LastError = e.Message; return; }
            foreach (KeyValuePair<string, int> kv in voiceVols) VoiceHost.Audio.SetVolume(kv.Key, kv.Value / 100.0);
            foreach (string m in voiceMutes) VoiceHost.Audio.SetMute(m, true);
            VoiceHost.Audio.Master = voiceMaster / 100.0;
            VoiceApply(false);
        }
        void VoiceApply(bool user) {
            VoiceHost.SetOn(voiceOn);
            if (voiceOn) GrpcStream.Start();
            else if (user && !(screenOn && SecondScreen.Running) && !SpawnWanted) GrpcStream.Stop();   // the second screen may still need it
            if (voiceSet != null) voiceSet(voiceOn);
            VoiceRefresh();
        }

        FrameworkElement VoicePanel() {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(22, 18, 22, 16), Margin = new Thickness(0, 14, 0, 0), VerticalAlignment = VerticalAlignment.Stretch };
            Grid root = new Grid();
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            root.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            root.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            // ---- top: title + switch + master on the left, status on the right
            Grid top = new Grid();
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            top.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            StackPanel l = new StackPanel();
            l.Children.Add(new TextBlock { Text = "Voice alerts", Foreground = Ui.Text, FontSize = 15, FontWeight = FontWeights.SemiBold });
            TextBlock credit = new TextBlock { Foreground = Ui.Faint, FontSize = 10, Margin = new Thickness(0, 3, 0, 0), TextWrapping = TextWrapping.Wrap };
            credit.Inlines.Add(new Run("Spoken cockpit warnings from SC Betty by TurboSock  ·  "));
            Hyperlink link = new Hyperlink(new Run("github.com/TurboSock/sc-betty")) { Foreground = Ui.Accent, Cursor = Cursors.Hand };
            link.Click += delegate { Elevate.OpenUrl("https://github.com/TurboSock/sc-betty"); };
            credit.Inlines.Add(link); credit.Inlines.Add(new Run("  ·  code MIT, voice CC BY 4.0"));
            l.Children.Add(credit);
            Grid sw = new Grid { Margin = new Thickness(0, 14, 0, 0) };
            sw.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(130) }); sw.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sw.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(34) }); sw.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sw.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto }); sw.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            sw.Children.Add(new TextBlock { Text = "Voice alerts", Foreground = Ui.Dim, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
            Border t = Toggle(voiceOn, delegate (bool v) { voiceOn = v; VoiceApply(true); SaveConfig(); }, out voiceSet); Grid.SetColumn(t, 1); sw.Children.Add(t);
            TextBlock ml = new TextBlock { Text = "Master volume", Foreground = Ui.Dim, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) }; Grid.SetColumn(ml, 3); sw.Children.Add(ml);
            voiceMasterSlider = new MonSlider(voiceMaster / 2, 5, delegate (int pct) { voiceMaster = pct * 2; if (VoiceHost.Audio != null) VoiceHost.Audio.Master = voiceMaster / 100.0; voiceMasterPct.Text = voiceMaster + " %"; SaveConfig(); }, 160);
            voiceMasterSlider.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(voiceMasterSlider, 4); sw.Children.Add(voiceMasterSlider);
            voiceMasterPct = new TextBlock { Text = voiceMaster + " %", Foreground = Ui.Text, FontSize = 11, FontFamily = Ui.Mono, Width = 50, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(voiceMasterPct, 5); sw.Children.Add(voiceMasterPct);
            l.Children.Add(sw);
            top.Children.Add(l);
            StackPanel r = new StackPanel { Margin = new Thickness(24, 4, 0, 0) };
            r.Children.Add(StatusLine(out voiceDot, out voiceLine)); voiceLine.MaxWidth = 620;
            r.Children.Add(StatusLine(out voiceDot2, out voiceLine2)); voiceLine2.MaxWidth = 620;
            Border reset = Btn("Reset audio", Ui.Card2, Ui.Text, false, VoiceReset); reset.Padding = new Thickness(12, 5, 12, 5); reset.HorizontalAlignment = HorizontalAlignment.Left; reset.Margin = new Thickness(17, 4, 0, 0);
            reset.ToolTip = "Every callout back to 100 %, nothing muted, master volume 100 %";
            r.Children.Add(reset);
            Grid.SetColumn(r, 1); top.Children.Add(r);
            root.Children.Add(top);

            // ---- the callouts, four columns by group
            Grid cols = new Grid { Margin = new Thickness(0, 16, 0, 0) }; Grid.SetRow(cols, 1);
            string[][] layout = {
                new[] { "Ground", "pull_up", "terrain", "sink_rate", "too_low_gear", "surfaces_warning", "proximity", "|Ship voice", "quantum_on", "quantum_jump", "quantum_complete", "quantum_off", "systems" },
                new[] { "Combat", "missile", "lock", "chaff", "hit", "weapon_inop", "drives_damaged", "drives_critical", "flares_low", "flares_out", "chaff_low", "chaff_out" },
                new[] { "Flight", "decoupled", "coupled", "takeoff", "touchdown", "gear_up", "gear_down", "vtol_on", "vtol_off", "wings_out", "wings_in" },
                new[] { "Fuel & atmosphere", "bingo_fuel", "bingo_quantum", "boost_low", "boost_ready", "atmo_enter", "atmo_leave" } };
            Dictionary<string, VAlert> byName = VoiceHost.Catalog.ToDictionary(a => a.Name);
            for (int c = 0; c < layout.Length; c++) {
                cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
                StackPanel col = new StackPanel { Margin = new Thickness(c == 0 ? 0 : 12, 0, c == layout.Length - 1 ? 0 : 12, 0) };
                for (int i = 0; i < layout[c].Length; i++) {
                    string item = layout[c][i];
                    if (i == 0 || item.StartsWith("|")) { col.Children.Add(GroupHead(item.TrimStart('|'), i > 0)); continue; }
                    col.Children.Add(VoiceRow(byName[item]));
                }
                Grid.SetColumn(col, c); cols.Children.Add(col);
            }
            root.Children.Add(cols);
            TextBlock note = Note("Needs Game telemetry switched on (Telemetry tab, or the switch in the top bar). Turn off the in-game ship computer voice if you don't want to hear both. Ground warnings switch themselves off on foot, in a gunner seat, in ground vehicles and while landing.");
            note.Margin = new Thickness(0, 10, 0, 0); Grid.SetRow(note, 2); root.Children.Add(note);
            card.Child = root;
            return card;
        }
        UIElement GroupHead(string text, bool gap) {
            StackPanel s = new StackPanel { Margin = new Thickness(0, gap ? 14 : 0, 0, 6) };
            s.Children.Add(new TextBlock { Text = text.ToUpperInvariant(), Foreground = Ui.Accent, FontSize = 10, FontWeight = FontWeights.SemiBold, FontFamily = Ui.Mono });
            s.Children.Add(new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(0, 4, 0, 0) });
            return s;
        }
        static readonly FontFamily Glyphs = new FontFamily("Segoe MDL2 Assets");
        UIElement VoiceRow(VAlert a) {
            Grid g = new Grid { Height = 28 };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(26) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(42) });
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(28) });
            TextBlock mute = new TextBlock { FontFamily = Glyphs, FontSize = 13, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand };
            TextBlock label = new TextBlock { Text = a.Label + (a.Loop ? "  (loops)" : ""), FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 0, 8, 0), ToolTip = a.Label + (a.Loop ? " - plays until the warning clears" : "") };
            Grid.SetColumn(label, 1);
            int vol; if (!voiceVols.TryGetValue(a.Name, out vol)) vol = 100;
            TextBlock pct = new TextBlock { Text = vol + "%", Foreground = Ui.Dim, FontSize = 10.5, FontFamily = Ui.Mono, TextAlignment = TextAlignment.Right, VerticalAlignment = VerticalAlignment.Center }; Grid.SetColumn(pct, 3);
            MonSlider sl = new MonSlider(vol / 2, 5, delegate (int p) {
                int v = p * 2; voiceVols[a.Name] = v; pct.Text = v + "%";
                if (VoiceHost.Audio != null) VoiceHost.Audio.SetVolume(a.Name, v / 100.0);
                SaveConfig();
            }, 96);
            sl.VerticalAlignment = VerticalAlignment.Center; Grid.SetColumn(sl, 2);
            TextBlock test = new TextBlock { Text = "", FontFamily = Glyphs, FontSize = 12, Foreground = Ui.Accent, HorizontalAlignment = HorizontalAlignment.Right, VerticalAlignment = VerticalAlignment.Center, Cursor = Cursors.Hand, ToolTip = "Test - plays it now at this volume (even when muted)" };
            test.MouseLeftButtonUp += delegate { if (VoiceHost.Audio != null) VoiceHost.Audio.Test(a); };
            Grid.SetColumn(test, 4);
            Action sync = delegate {
                bool m = voiceMutes.Contains(a.Name);
                mute.Text = m ? "" : ""; mute.Foreground = m ? (Brush)Ui.Crit : Ui.Dim;
                mute.ToolTip = m ? "Muted - click to unmute" : "Click to mute";
                label.Foreground = m ? Ui.Faint : Ui.Text;
                int v2; if (!voiceVols.TryGetValue(a.Name, out v2)) v2 = 100;
                sl.SetVal(v2 / 2); pct.Text = v2 + "%";
            };
            mute.MouseLeftButtonUp += delegate {
                bool m = !voiceMutes.Contains(a.Name);
                if (m) voiceMutes.Add(a.Name); else voiceMutes.Remove(a.Name);
                if (VoiceHost.Audio != null) VoiceHost.Audio.SetMute(a.Name, m);
                sync(); SaveConfig();
            };
            sync(); voiceRowSync[a.Name] = sync;
            g.Children.Add(mute); g.Children.Add(label); g.Children.Add(sl); g.Children.Add(pct); g.Children.Add(test);
            return g;
        }
        void VoiceReset() {
            voiceVols.Clear(); voiceMutes.Clear(); voiceMaster = 100;
            if (VoiceHost.Audio != null) {
                foreach (VAlert a in VoiceHost.Catalog) { VoiceHost.Audio.SetVolume(a.Name, 1.0); VoiceHost.Audio.SetMute(a.Name, false); }
                VoiceHost.Audio.Master = 1.0;
            }
            voiceMasterSlider.SetVal(50); voiceMasterPct.Text = "100 %";
            foreach (Action s in voiceRowSync.Values) s();
            SaveConfig();
        }

        static readonly Dictionary<string, string> AlertLabels = VAlerts.Catalog().ToDictionary(a => a.Name, a => a.Label);
        void VoiceRefresh() {
            if (voiceLine == null) return;
            string ship, cls, groundOff; List<string> active;
            bool live = VoiceHost.Snapshot(out ship, out cls, out groundOff, out active);
            if (VoiceHost.Audio == null) { voiceDot.Background = Ui.Crit; voiceLine.Text = "Voice alerts couldn't start: " + (VoiceHost.LastError ?? "the voice folder is missing"); }
            else if (!voiceOn) { voiceDot.Background = Ui.Faint; voiceLine.Text = "Off"; }
            else if (!LiveState.Connected) { voiceDot.Background = Ui.Warn; voiceLine.Text = "Listening - waiting for game data (" + LiveState.Status + ")"; }
            else if (!live || ship == null) { voiceDot.Background = Ui.Good; voiceLine.Text = "Listening - game data live, not in a ship"; }
            else { voiceDot.Background = Ui.Good; voiceLine.Text = "Listening - " + ship + " (" + cls + " ship)"; }
            string err = VoiceHost.Audio != null ? VoiceHost.Audio.LastError : null;
            if (err == null) err = VoiceHost.LastError;
            if (err != null) { voiceDot2.Background = Ui.Crit; voiceLine2.Text = err; }
            else if (voiceOn && active.Count > 0) { voiceDot2.Background = Ui.Warn; voiceLine2.Text = "Now: " + string.Join(", ", active.Select(n => AlertLabels[n])); }
            else if (voiceOn && groundOff != null && live) { voiceDot2.Background = Ui.Faint; voiceLine2.Text = "Ground warnings off: " + groundOff; }
            else if (VoiceHost.Audio != null && VoiceHost.Audio.MissingFiles.Length > 0) { voiceDot2.Background = Ui.Warn; voiceLine2.Text = "Missing sound files (a beep plays instead): " + string.Join(", ", VoiceHost.Audio.MissingFiles); }
            else { voiceDot2.Background = Ui.Faint; voiceLine2.Text = voiceOn ? "No alerts right now" : "Switch on to hear the callouts in game"; }
        }
    }
}
