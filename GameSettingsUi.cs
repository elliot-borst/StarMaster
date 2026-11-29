using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace StarMaster {
    // v97: the Game Settings screen - edits Star Citizen's attributes.xml before launch (the in-game menu is bad).
    // No scrolling anywhere: header switch (Dashboard / Game Settings) -> category tabs -> sub-tabs -> one card of
    // settings in two columns, plus a fixed "Will be written" panel. Locked while the game runs (it rewrites the
    // file on exit); a backup is taken before every save and only the changed values are rewritten.
    public partial class MainWindow {
        FrameworkElement dashView; Grid gsView;
        Border scrDash, scrGs;
        Dropdown gsChannel;
        string gsPath; DateTime gsStamp;
        Dictionary<string, string> gsOrig = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> gsCur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly List<Action> gsRefresh = new List<Action>();
        readonly Dictionary<string, TextBlock> gsLabels = new Dictionary<string, TextBlock>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Border> gsSubBtn = new Dictionary<string, Border>();
        readonly Dictionary<string, TextBlock> gsSubBadge = new Dictionary<string, TextBlock>();
        readonly Dictionary<string, FrameworkElement> gsPanels = new Dictionary<string, FrameworkElement>();
        string gsTab = "Display";
        StackPanel gsDiff; TextBlock gsCount, gsToast, gsFileLine, gsGameLine, gsStampLine; Border gsGameDot, gsFileDot;
        Border gsSave, gsRevert; bool gsRunning; DispatcherTimer gsTimer;

        static readonly string[] ShortLevels = { "Low", "Med", "High", "V.High", "Ultra" };

        // ---------- header switch ----------
        UIElement ScreenSwitch() {
            Border pill = HeaderPill(); pill.Padding = new Thickness(3); pill.Margin = new Thickness(22, 0, 0, 0);
            StackPanel s = new StackPanel { Orientation = Orientation.Horizontal };
            scrDash = ScreenTab("Dashboard", delegate { ShowScreen(false); });
            scrGs = ScreenTab("Game Settings", delegate { ShowScreen(true); });
            s.Children.Add(scrDash); s.Children.Add(scrGs);
            pill.Child = s; StyleScreenTabs(false); return pill;
        }
        Border ScreenTab(string text, Action onClick) {
            Border b = new Border { Padding = new Thickness(14, 0, 14, 0), CornerRadius = new CornerRadius(9), Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 2, 0),
                Child = new TextBlock { Text = text, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center } };
            b.MouseLeftButtonUp += delegate { onClick(); };
            return b;
        }
        void StyleScreenTabs(bool gs) {
            Border[] bs = { scrDash, scrGs };
            for (int i = 0; i < 2; i++) {
                bool on = (i == 1) == gs; TextBlock t = (TextBlock)bs[i].Child;
                bs[i].Background = on ? (Brush)Ui.AccentGrad() : Brushes.Transparent;
                t.Foreground = on ? Ui.Ink : Ui.Dim; t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        void ShowScreen(bool gs) {
            if (dashView == null || gsView == null) return;
            dashView.Visibility = gs ? Visibility.Collapsed : Visibility.Visible;
            gsView.Visibility = gs ? Visibility.Visible : Visibility.Collapsed;
            StyleScreenTabs(gs);
            if (gs) { if (GsChangeCount() == 0) GsLoad(); GsStatus(); gsTimer.Start(); } else gsTimer.Stop();
        }

        // ---------- the screen ----------
        Grid GameSettingsScreen() {
            gsView = new Grid { Visibility = Visibility.Collapsed };
            gsView.ColumnDefinitions.Add(new ColumnDefinition());
            gsView.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(340) });

            Grid main = new Grid { Margin = new Thickness(0, 0, 18, 0) };
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            main.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            main.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            UIElement cats = CategoryTabs(); main.Children.Add(cats);
            StackPanel subs = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 14) };
            foreach (string t in GameSettings.Tabs) subs.Children.Add(SubTab(t));
            Grid.SetRow(subs, 1); main.Children.Add(subs);
            Grid panels = new Grid(); Grid.SetRow(panels, 2); main.Children.Add(panels);
            foreach (string t in GameSettings.Tabs) { FrameworkElement p = TabPanel(t); gsPanels[t] = p; panels.Children.Add(p); }
            gsView.Children.Add(main);

            Grid side = new Grid(); Grid.SetColumn(side, 1);
            side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            side.Children.Add(ProfileCard());
            FrameworkElement w = WriteCard(); Grid.SetRow(w, 1); side.Children.Add(w);
            gsView.Children.Add(side);

            gsTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2) };
            gsTimer.Tick += delegate { GsStatus(); };
            SelectTab("Display");
            return gsView;
        }

        UIElement CategoryTabs() {
            Grid g = new Grid();
            g.Children.Add(new Border { BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1), VerticalAlignment = VerticalAlignment.Bottom });
            StackPanel s = new StackPanel { Orientation = Orientation.Horizontal };
            string[][] cats = { new[] { "▣", "Graphics" }, new[] { "◐", "Display & HDR" }, new[] { "♪", "Audio" }, new[] { "✥", "Camera" }, new[] { "⌖", "Flight & HUD" }, new[] { "◎", "Head tracking" } };
            for (int i = 0; i < cats.Length; i++) {
                bool on = i == 0;
                StackPanel r = new StackPanel { Orientation = Orientation.Horizontal };
                r.Children.Add(new TextBlock { Text = cats[i][0], Foreground = on ? Ui.Accent : Ui.Faint, FontSize = 12, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 8, 0) });
                r.Children.Add(new TextBlock { Text = cats[i][1], Foreground = on ? Ui.Text : Ui.Faint, FontSize = 12.5, FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal, VerticalAlignment = VerticalAlignment.Center });
                if (!on) r.Children.Add(new Border { BorderBrush = Ui.Line2, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(5), Padding = new Thickness(5, 0, 5, 1), Margin = new Thickness(8, 0, 0, 0), VerticalAlignment = VerticalAlignment.Center,
                    Child = new TextBlock { Text = "LATER", Foreground = Ui.Faint, FontSize = 8.5 } });
                Border tab = new Border { Padding = new Thickness(16, 10, 16, 10), BorderBrush = on ? (Brush)Ui.Accent : Brushes.Transparent, BorderThickness = new Thickness(0, 0, 0, 2), Child = r };
                if (!on) tab.ToolTip = "Coming later - Graphics first";
                s.Children.Add(tab);
            }
            g.Children.Add(s);
            return g;
        }

        Border SubTab(string name) {
            StackPanel r = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            r.Children.Add(new TextBlock { Text = name, FontSize = 11.5, VerticalAlignment = VerticalAlignment.Center });
            TextBlock badge = new TextBlock { Foreground = Ui.Ink, FontSize = 10, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Border bw = new Border { MinWidth = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Ui.Accent, Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(8, 0, 0, 0), Child = badge, Visibility = Visibility.Collapsed };
            r.Children.Add(bw);
            Border b = new Border { Height = 36, Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 8, 0), CornerRadius = new CornerRadius(9), BorderThickness = new Thickness(1), Cursor = Cursors.Hand, Child = r };
            b.MouseLeftButtonUp += delegate { SelectTab(name); };
            gsSubBtn[name] = b; gsSubBadge[name] = badge;
            return b;
        }
        void SelectTab(string name) {
            gsTab = name;
            foreach (KeyValuePair<string, Border> kv in gsSubBtn) {
                bool on = kv.Key == name; Border b = kv.Value; TextBlock t = (TextBlock)((StackPanel)b.Child).Children[0];
                b.Background = on ? Ui.Card : Ui.Inset; b.BorderBrush = on ? Ui.Accent : Ui.Line;
                t.Foreground = on ? Ui.Text : Ui.Dim; t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
            foreach (KeyValuePair<string, FrameworkElement> kv in gsPanels) kv.Value.Visibility = kv.Key == name ? Visibility.Visible : Visibility.Collapsed;
        }

        FrameworkElement TabPanel(string tab) {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(22, 18, 22, 18) };
            StackPanel outer = new StackPanel();
            if (tab == "Quality") outer.Children.Add(PresetRow());
            Grid cols = new Grid();
            cols.ColumnDefinitions.Add(new ColumnDefinition()); cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) }); cols.ColumnDefinitions.Add(new ColumnDefinition());
            // groups in catalog order: first group -> left column, the rest -> right column
            List<string> groups = new List<string>();
            foreach (GsSetting s in GameSettings.Catalog()) if (s.Tab == tab && !groups.Contains(s.Group)) groups.Add(s.Group);
            StackPanel left = new StackPanel(), right = new StackPanel(); Grid.SetColumn(right, 2);
            for (int gi = 0; gi < groups.Count; gi++) {
                StackPanel col = gi == 0 ? left : right;
                col.Children.Add(new TextBlock { Text = groups[gi].ToUpper(), Foreground = Ui.Faint, FontSize = 9.5, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, col.Children.Count > 0 ? 16 : 0, 0, 8) });
                foreach (GsSetting s in GameSettings.Catalog()) if (s.Tab == tab && s.Group == groups[gi]) col.Children.Add(SettingRow(s));
            }
            cols.Children.Add(left); cols.Children.Add(right);
            outer.Children.Add(cols);
            if (tab == "Display") outer.Children.Add(Note("Resolution writes Width and Height. Value names on every tab are being checked against the in-game menu - test before relying on them."));
            card.Child = outer; card.VerticalAlignment = VerticalAlignment.Stretch;
            return card;
        }
        TextBlock Note(string t) { return new TextBlock { Text = t, Foreground = Ui.Faint, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 18, 0, 0) }; }

        UIElement PresetRow() {
            Grid g = new Grid { Margin = new Thickness(0, 0, 0, 18) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = "Preset", Foreground = Ui.Text, FontSize = 12, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            StackPanel r = new StackPanel { Orientation = Orientation.Horizontal }; Grid.SetColumn(r, 1);
            List<Border> opts = new List<Border>();
            string[] names = { "Low", "Medium", "High", "Very High", "Ultra", "Custom" };
            Border seg = SegShell(); StackPanel sp = (StackPanel)seg.Child;
            for (int i = 0; i < names.Length; i++) {
                string v = i < 5 ? (i + 1).ToString() : null;
                Border o = SegOpt(names[i]);
                if (v != null) o.MouseLeftButtonUp += delegate { foreach (GsSetting s in GameSettings.Catalog()) if (s.Quality) gsCur[s.Key] = v; gsCur["SysSpec"] = v; GsRender(); };
                else o.Cursor = Cursors.Arrow;
                opts.Add(o); sp.Children.Add(o);
            }
            gsRefresh.Add(delegate {
                string first = null; bool same = true;
                foreach (GsSetting s in GameSettings.Catalog()) if (s.Quality) { string c = Cur(s.Key); if (first == null) first = c; else if (c != first) same = false; }
                int idx = same && first != null ? GameSettings.IndexOf(new GsSetting { Values = new[] { "1", "2", "3", "4", "5" } }, first) : -1;
                for (int i = 0; i < opts.Count; i++) SetSeg(opts[i], idx >= 0 ? i == idx : i == 5);
            });
            r.Children.Add(seg);
            r.Children.Add(new TextBlock { Text = "Sets every quality row (both tabs). Changing one row makes it Custom.", Foreground = Ui.Faint, FontSize = 10.5, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) });
            g.Children.Add(r);
            return g;
        }

        // ---------- one setting row ----------
        UIElement SettingRow(GsSetting s) {
            Grid g = new Grid { MinHeight = 40, Margin = new Thickness(0, 0, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            StackPanel lbl = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            TextBlock name = new TextBlock { Text = s.Label, Foreground = Ui.Dim, FontSize = 11.5 };
            lbl.Children.Add(name);
            lbl.Children.Add(new TextBlock { Text = s.Kind == GsKind.Resolution ? "Width × Height" : s.Key, Foreground = Ui.Faint, FontSize = 9, FontFamily = Ui.Mono });
            gsLabels[s.Key] = name;
            g.Children.Add(lbl);
            FrameworkElement ctl = Control(s); ctl.VerticalAlignment = VerticalAlignment.Center; ctl.HorizontalAlignment = HorizontalAlignment.Left;
            Grid.SetColumn(ctl, 1); g.Children.Add(ctl);
            return g;
        }
        FrameworkElement Control(GsSetting s) {
            if (s.Kind == GsKind.Seg) {
                Border seg = SegShell(); StackPanel sp = (StackPanel)seg.Child; List<Border> opts = new List<Border>();
                bool levels = s.Labels == GameSettings.LevelLabels;
                for (int i = 0; i < s.Values.Length; i++) {
                    string v = s.Values[i];
                    Border o = SegOpt(levels ? ShortLevels[i] : s.Labels[i]);
                    if (levels) o.ToolTip = s.Labels[i] + " (value " + v + ")"; else o.ToolTip = "value " + v;
                    o.MouseLeftButtonUp += delegate { gsCur[s.Key] = v; GsRender(); };
                    opts.Add(o); sp.Children.Add(o);
                }
                gsRefresh.Add(delegate { string c = Cur(s.Key); for (int i = 0; i < opts.Count; i++) SetSeg(opts[i], s.Values[i] == c); });
                return seg;
            }
            if (s.Kind == GsKind.Toggle) {
                Action<bool> set;
                Border t = Toggle(Cur(s.Key) == "1", delegate (bool v) { gsCur[s.Key] = v ? "1" : "0"; GsRender(); }, out set);
                gsRefresh.Add(delegate { set(Cur(s.Key) == "1"); });
                return t;
            }
            if (s.Kind == GsKind.Choice) {
                Dropdown d = new Dropdown(s.Labels, s.Labels[0], 190);
                d.OnChange = delegate (string lbl) { int i = Array.IndexOf(s.Labels, lbl); if (i >= 0) { gsCur[s.Key] = s.Values[i]; GsRender(); } };
                gsRefresh.Add(delegate {
                    int i = GameSettings.IndexOf(s, Cur(s.Key));
                    if (i >= 0) d.SetItems(s.Labels, s.Labels[i]);
                    else { string[] it = new string[s.Labels.Length + 1]; Array.Copy(s.Labels, it, s.Labels.Length); it[it.Length - 1] = "Unknown (" + Cur(s.Key) + ")"; d.SetItems(it, it[it.Length - 1]); }
                });
                return d;
            }
            if (s.Kind == GsKind.Resolution) {
                Dropdown d = new Dropdown(new string[] { "" }, "", 190);
                d.OnChange = delegate (string lbl) {
                    string[] p = lbl.Replace(" (current)", "").Split('×');
                    if (p.Length == 2) { gsCur["Width"] = p[0].Trim(); gsCur["Height"] = p[1].Trim(); GsRender(); }
                };
                gsRefresh.Add(delegate {
                    string cur = Cur("Width") + " × " + Cur("Height");
                    List<string> it = new List<string>();
                    foreach (string r in new[] { "3840 × 2160", "3440 × 1440", "2560 × 1440", "2560 × 1080", "1920 × 1080", "1600 × 900", "1280 × 720" }) it.Add(r);
                    if (!it.Contains(cur) && Cur("Width").Length > 0) it.Insert(0, cur);
                    d.SetItems(it.ToArray(), cur);
                });
                return d;
            }
            // slider: MonSlider is 0-100; map it onto Min..Max in Step increments
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
            TextBlock val = new TextBlock { Foreground = Ui.Text, FontSize = 11.5, FontFamily = Ui.Mono, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), MinWidth = 56 };
            MonSlider sl = null;
            sl = new MonSlider(0, 1, delegate (int pct) {
                double v = s.Min + (s.Max - s.Min) * pct / 100.0; v = Math.Round(v / s.Step) * s.Step;
                gsCur[s.Key] = GameSettings.Num(v); GsRender();
            });
            sl.VerticalAlignment = VerticalAlignment.Center;
            gsRefresh.Add(delegate {
                double v = GameSettings.ParseNum(Cur(s.Key), s.Min);
                sl.SetVal((int)Math.Round((v - s.Min) / (s.Max - s.Min) * 100));
                val.Text = (s.Step >= 1 ? v.ToString("0.#", System.Globalization.CultureInfo.InvariantCulture) : v.ToString("0.00", System.Globalization.CultureInfo.InvariantCulture)) + s.Unit;
            });
            row.Children.Add(sl); row.Children.Add(val);
            return row;
        }
        Border SegShell() { return new Border { Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(2), Child = new StackPanel { Orientation = Orientation.Horizontal } }; }
        Border SegOpt(string text) {
            Border b = new Border { Padding = new Thickness(10, 5, 10, 5), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 1, 0),
                Child = new TextBlock { Text = text, FontSize = 11, Foreground = Ui.Dim } };
            return b;
        }
        void SetSeg(Border b, bool on) { b.Background = on ? Ui.Line2 : Brushes.Transparent; TextBlock t = (TextBlock)b.Child; t.Foreground = on ? Ui.Text : Ui.Dim; t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal; }
        string Cur(string k) { string v; return gsCur.TryGetValue(k, out v) ? v : ""; }
        string Orig(string k) { string v; return gsOrig.TryGetValue(k, out v) ? v : ""; }

        // ---------- side panel ----------
        UIElement ProfileCard() {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(18, 16, 18, 16), Margin = new Thickness(0, 0, 0, 14) };
            StackPanel s = new StackPanel();
            DockPanel top = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 12) };
            top.Children.Add(new TextBlock { Text = "Profile", Foreground = Ui.Text, FontSize = 13.5, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            string[] chans = BackupOps.DetectChannels(scRoot != null ? scRoot.Text.Trim() : ""); if (chans.Length == 0) chans = new string[] { "LIVE", "HOTFIX" };
            gsChannel = new Dropdown(chans, Pick(chans, "LIVE"), 100);
            gsChannel.OnChange = delegate (string v) {
                bool had = GsChangeCount() > 0; GsLoad();   // switching channel loads that channel's file
                if (had) { gsToast.Foreground = Ui.Warn; gsToast.Text = "Unsaved changes were discarded when switching to " + v + "."; }
            };
            DockPanel.SetDock(gsChannel, Dock.Right); top.Children.Add(gsChannel);
            s.Children.Add(top);
            s.Children.Add(StatusLine(out gsGameDot, out gsGameLine));
            s.Children.Add(StatusLine(out gsFileDot, out gsFileLine));
            Border d3; s.Children.Add(StatusLine(out d3, out gsStampLine)); d3.Background = Ui.Faint;
            card.Child = s; return card;
        }
        UIElement StatusLine(out Border dot, out TextBlock txt) {
            StackPanel r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) };
            dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Ui.Good, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
            txt = new TextBlock { Foreground = Ui.Dim, FontSize = 11, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 270 };
            r.Children.Add(dot); r.Children.Add(txt); return r;
        }
        FrameworkElement WriteCard() {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(18, 16, 18, 16) };
            Grid g = new Grid();
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            g.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            TextBlock h = new TextBlock { Margin = new Thickness(0, 0, 0, 12) };
            h.Inlines.Add(new Run("Will be written") { Foreground = Ui.Text, FontSize = 13.5, FontWeight = FontWeights.SemiBold });
            gsCount = new TextBlock(); h.Inlines.Add(new Run("   ")); h.Inlines.Add(new InlineUIContainer(gsCount));
            gsCount.Foreground = Ui.Faint; gsCount.FontSize = 10.5;
            g.Children.Add(h);
            gsDiff = new StackPanel();
            Border box = new Border { Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), ClipToBounds = true, Child = gsDiff };
            Grid.SetRow(box, 1); g.Children.Add(box);
            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            gsRevert = Btn("Revert", Ui.Card2, Ui.Text, false, delegate { if (GsChangeCount() > 0) { gsCur = new Dictionary<string, string>(gsOrig, StringComparer.OrdinalIgnoreCase); gsToast.Text = ""; GsRender(); } });
            gsRevert.Padding = new Thickness(18, 9, 18, 9); btns.Children.Add(gsRevert); btns.Children.Add(Sp(10));
            gsSave = Btn("Save", Ui.AccentGrad(), Ui.Ink, true, delegate { GsSaveClick(); });
            gsSave.Padding = new Thickness(22, 9, 22, 9); btns.Children.Add(gsSave);
            Grid.SetRow(btns, 2); g.Children.Add(btns);
            gsToast = new TextBlock { Foreground = Ui.Good, FontSize = 10.5, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
            Grid.SetRow(gsToast, 3); g.Children.Add(gsToast);
            card.Child = g; return card;
        }

        // ---------- state ----------
        List<string> GsChangedKeys() {
            List<string> keys = new List<string>();
            foreach (KeyValuePair<string, string> kv in gsCur) if (Orig(kv.Key) != kv.Value) keys.Add(kv.Key);
            return keys;
        }
        int GsChangeCount() { return GsChangedKeys().Count; }

        void GsLoad() {
            gsToast.Text = "";
            string root = scRoot != null ? scRoot.Text.Trim() : "";
            string chan = gsChannel != null ? gsChannel.Value : "LIVE";
            gsOrig = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            gsPath = null;
            try { gsPath = Path.Combine(root, chan, GameSettings.Rel); } catch { }
            if (gsPath != null && File.Exists(gsPath)) {
                try {
                    gsOrig = GameSettings.ReadAll(File.ReadAllText(gsPath));
                    gsStamp = File.GetLastWriteTime(gsPath);
                    gsFileLine.Text = chan + " · attributes.xml · " + gsOrig.Count + " settings"; gsFileDot.Background = Ui.Good;
                    gsStampLine.Text = "Last changed " + gsStamp.ToString("d MMM, HH:mm");
                } catch (Exception ex) { gsFileLine.Text = "Can't read attributes.xml: " + ex.Message; gsFileDot.Background = Ui.Crit; gsStampLine.Text = ""; }
            } else {
                gsFileLine.Text = "No attributes.xml for " + chan + " yet - start the game once"; gsFileDot.Background = Ui.Warn;
                gsFileLine.ToolTip = gsPath; gsStampLine.Text = "";
            }
            gsCur = new Dictionary<string, string>(gsOrig, StringComparer.OrdinalIgnoreCase);
            GsRender();
        }
        void GsStatus() {
            if (gsGameLine == null) return;
            gsRunning = ScRunning();
            gsGameLine.Text = gsRunning ? "Star Citizen is running - close it to save" : "Star Citizen is closed - safe to edit";
            gsGameDot.Background = gsRunning ? Ui.Warn : Ui.Good;
            // the game rewrote the file (it saves on exit), or the SC folder changed, and nothing is pending -> reload
            try {
                string want = Path.Combine(scRoot.Text.Trim(), gsChannel.Value, GameSettings.Rel);
                bool moved = !string.Equals(want, gsPath, StringComparison.OrdinalIgnoreCase);
                bool rewritten = !gsRunning && File.Exists(want) && File.GetLastWriteTime(want) != gsStamp;
                if ((moved || rewritten) && GsChangeCount() == 0) GsLoad();
            } catch { }
            GsButtons();
        }
        void GsButtons() {
            int n = GsChangeCount(); bool canSave = n > 0 && !gsRunning && gsPath != null && File.Exists(gsPath);
            gsSave.Opacity = canSave ? 1 : 0.4; gsSave.Cursor = canSave ? Cursors.Hand : Cursors.Arrow;
            gsRevert.Opacity = n > 0 ? 1 : 0.4; gsRevert.Cursor = n > 0 ? Cursors.Hand : Cursors.Arrow;
            ((TextBlock)gsSave.Child).Text = "Save to " + (gsChannel != null ? gsChannel.Value : "LIVE");
        }

        void GsRender() {
            foreach (Action a in gsRefresh) a();
            // changed rows are highlighted; per-tab change counts on the sub-tabs
            Dictionary<string, int> perTab = new Dictionary<string, int>();
            foreach (GsSetting s in GameSettings.Catalog()) {
                bool ch = s.Kind == GsKind.Resolution ? (Cur("Width") != Orig("Width") || Cur("Height") != Orig("Height")) : Cur(s.Key) != Orig(s.Key);
                TextBlock l; if (gsLabels.TryGetValue(s.Key, out l)) { l.Foreground = ch ? Ui.Accent : Ui.Dim; l.Text = s.Label + (ch ? "  •" : ""); }
                if (ch) { int c; perTab.TryGetValue(s.Tab, out c); perTab[s.Tab] = c + 1; }
            }
            foreach (KeyValuePair<string, TextBlock> kv in gsSubBadge) {
                int c; perTab.TryGetValue(kv.Key, out c);
                kv.Value.Text = c.ToString(); ((Border)kv.Value.Parent).Visibility = c > 0 ? Visibility.Visible : Visibility.Collapsed;
            }
            // the exact lines that will change, capped so the panel never scrolls
            gsDiff.Children.Clear();
            List<string> keys = GsChangedKeys();
            gsCount.Text = keys.Count == 0 ? "no changes" : keys.Count + (keys.Count == 1 ? " setting" : " settings");
            if (keys.Count == 0)
                gsDiff.Children.Add(new TextBlock { Text = "Change a setting to see exactly what StarMaster will write. Everything else in the file stays as it is.", Foreground = Ui.Faint, FontSize = 11, TextWrapping = TextWrapping.Wrap });
            const int Max = 16;
            for (int i = 0; i < keys.Count && i < Max; i++) {
                string k = keys[i];
                TextBlock t = new TextBlock { FontFamily = Ui.Mono, FontSize = 10.5, Margin = new Thickness(0, 0, 0, 5), TextTrimming = TextTrimming.CharacterEllipsis };
                t.Inlines.Add(new Run(k + "  ") { Foreground = Ui.Dim });
                t.Inlines.Add(new Run(Orig(k).Length > 0 ? Orig(k) : "(new)") { Foreground = Ui.Crit, TextDecorations = TextDecorations.Strikethrough });
                t.Inlines.Add(new Run("  →  ") { Foreground = Ui.Faint });
                t.Inlines.Add(new Run(Cur(k)) { Foreground = Ui.Good });
                gsDiff.Children.Add(t);
            }
            if (keys.Count > Max) gsDiff.Children.Add(new TextBlock { Text = "+ " + (keys.Count - Max) + " more, all saved together", Foreground = Ui.Faint, FontSize = 10.5 });
            GsButtons();
        }

        void GsSaveClick() {
            List<string> keys = GsChangedKeys();
            if (keys.Count == 0) return;
            if (ScRunning()) { gsRunning = true; GsButtons(); ShowAlert("Close Star Citizen first", "The game rewrites attributes.xml when it exits, so anything saved now would be lost. Close it, then save."); return; }
            if (gsPath == null || !File.Exists(gsPath)) return;
            try {
                byte[] raw = File.ReadAllBytes(gsPath);
                bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                string text = new UTF8Encoding(false).GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0));
                Dictionary<string, string> ch = new Dictionary<string, string>();
                foreach (string k in keys) ch[k] = Cur(k);
                string bak = GameSettings.Backup(gsPath, 5);
                File.WriteAllText(gsPath, GameSettings.Apply(text, ch), new UTF8Encoding(bom));
                string chan = gsChannel.Value;
                GsLoad();
                gsToast.Foreground = Ui.Good;
                gsToast.Text = "✓ Saved " + keys.Count + (keys.Count == 1 ? " setting" : " settings") + " to " + chan + ". Backup: " + Path.GetFileName(bak);
            } catch (Exception ex) {
                gsToast.Foreground = Ui.DangerFg; gsToast.Text = "Couldn't save: " + ex.Message;
            }
        }
    }
}
