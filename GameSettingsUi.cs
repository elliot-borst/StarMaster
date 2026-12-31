using System;
using System.Collections.Generic;
using System.IO;
using System.Text;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using Path = System.IO.Path;

namespace StarMaster {
    // v97: the Graphics screen - edits Star Citizen's attributes.xml before launch (the in-game menu is bad).
    // No scrolling anywhere: header tabs (v214: one per screen, no menu inside a menu) -> sub-tabs -> one card of
    // settings in two columns, plus a fixed "Will be written" panel. Locked while the game runs (it rewrites the
    // file on exit); a backup is taken before every save and only the changed values are rewritten.
    public partial class MainWindow {
        FrameworkElement dashView, setView, ovView; Grid gsView;
        readonly Dictionary<string, Border> scrTabs = new Dictionary<string, Border>();
        Dropdown gsChannel;
        string gsPath, gsRendPath; DateTime gsStamp, gsRendStamp;   // attributes.xml, and the renderer's own file
        Dictionary<string, string> gsOrig = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        Dictionary<string, string> gsCur = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        readonly List<Action> gsRefresh = new List<Action>();
        readonly Dictionary<string, TextBlock> gsLabels = new Dictionary<string, TextBlock>(StringComparer.OrdinalIgnoreCase);
        readonly Dictionary<string, Border> gsSubBtn = new Dictionary<string, Border>();
        readonly Dictionary<string, TextBlock> gsSubBadge = new Dictionary<string, TextBlock>();
        readonly Dictionary<string, FrameworkElement> gsPanels = new Dictionary<string, FrameworkElement>();
        string gsTab = "Display";
        StackPanel gsDiff; TextBlock gsCount, gsToast, gsFileLine, gsGameLine, gsStampLine; Border gsGameDot, gsFileDot;
        Border gsSave, gsRevert; bool gsRunning, gsWarned; DispatcherTimer gsTimer;


        // ---------- header switch ----------
        // one tab per screen (v214; was Dashboard / Game Settings with a second row of tabs inside)
        UIElement ScreenSwitch() {
            Border pill = HeaderPill(); pill.Padding = new Thickness(2); pill.Margin = new Thickness(22, 0, 0, 0);
            StackPanel s = new StackPanel { Orientation = Orientation.Horizontal };
            int i = 0;
            foreach (string n in TabOrder) {
                string name = n; Border b = ScreenTab(name, delegate { ShowScreen(name); }); b.ToolTip = name + "  (Ctrl+" + (++i) + ")";
                scrTabs[name] = b; s.Children.Add(b);
            }
            pill.Child = s; return pill;
        }
        static readonly string[] TabOrder = { "Dashboard", "Graphics", "Bindings", "Overlay", "Telemetry", "Voice Alerts" };
        // #252, design guide: Ctrl+number for every tab and Ctrl+comma for Settings. WPF only sends keys to the window that has the focus, so the game never sees them.
        bool Shortcut(Key key, ModifierKeys mods) {
            if (mods != ModifierKeys.Control || overlayHost == null || overlayHost.Visibility == Visibility.Visible) return false;   // not while a dialog is open
            if (key == Key.OemComma) { ShowScreen("Settings"); return true; }
            int n = key >= Key.D1 && key <= Key.D9 ? key - Key.D1 : key >= Key.NumPad1 && key <= Key.NumPad9 ? key - Key.NumPad1 : -1;
            if (n < 0 || n >= TabOrder.Length) return false;
            ShowScreen(TabOrder[n]); return true;
        }
        Border ScreenTab(string text, Action onClick) {
            Border b = new Border { Height = 32, Padding = new Thickness(16, 0, 16, 0), CornerRadius = new CornerRadius(9),   // #254: a tab is 32 high, radius 9
                Cursor = Cursors.Hand, Margin = new Thickness(0, 0, 2, 0),
                Child = new TextBlock { Text = text, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center } };
            Ui.Keyboard(b);
            b.MouseLeftButtonUp += delegate { onClick(); };
            return b;
        }
        void StyleScreenTabs(string name) {
            foreach (KeyValuePair<string, Border> kv in scrTabs) {
                bool on = kv.Key == name; TextBlock t = (TextBlock)kv.Value.Child;
                kv.Value.Background = on ? (Brush)Ui.AccentGrad() : Brushes.Transparent;
                t.Foreground = on ? Ui.Ink : Ui.Dim; t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
        }
        void ShowScreen(string name) {
            if (dashView == null || gsView == null) return;
            bool dash = name == "Dashboard", set = name == "Settings", ov = name == "Overlay", gs = !dash && !set && !ov;
            dashView.Visibility = dash ? Visibility.Visible : Visibility.Collapsed;
            ovView.Visibility = ov ? Visibility.Visible : Visibility.Collapsed;
            setView.Visibility = set ? Visibility.Visible : Visibility.Collapsed;
            gsView.Visibility = gs ? Visibility.Visible : Visibility.Collapsed;
            StyleScreenTabs(name);
            if (set) TelRefresh();
            if (!gs) { gsTimer.Stop(); return; }
            SelectCategory(name);
            if (GsChangeCount() == 0) GsLoad(); GsStatus(); gsTimer.Start();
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
            StackPanel subs = new StackPanel { Orientation = Orientation.Horizontal };
            foreach (string t in GameSettings.Tabs) subs.Children.Add(SubTab(t));
            // #219: the sub-tabs are one rounded bar, like the menu (design guide: pick one of a few)
            Border subBar = new Border { Height = 38, Padding = new Thickness(3), CornerRadius = new CornerRadius(12), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), HorizontalAlignment = HorizontalAlignment.Left, Margin = new Thickness(0, 0, 0, 14), Child = subs };
            Grid.SetRow(subBar, 1); main.Children.Add(subBar); gsSubsRow = subBar;
            Grid panels = new Grid(); Grid.SetRow(panels, 2); main.Children.Add(panels); gsPanelsGrid = panels;
            foreach (string t in GameSettings.Tabs) { FrameworkElement p = TabPanel(t); gsPanels[t] = p; panels.Children.Add(p); }
            kbPanel = KeybindsPanel(); Grid.SetRow(kbPanel, 1); Grid.SetRowSpan(kbPanel, 2); kbPanel.Visibility = Visibility.Collapsed; main.Children.Add(kbPanel);
            telPanel = TelemetryPanel(); Grid.SetRow(telPanel, 1); Grid.SetRowSpan(telPanel, 2); telPanel.Visibility = Visibility.Collapsed; main.Children.Add(telPanel);
            voicePanel = VoicePanel(); Grid.SetRow(voicePanel, 1); Grid.SetRowSpan(voicePanel, 2); voicePanel.Visibility = Visibility.Collapsed; main.Children.Add(voicePanel);
            kbPanel.Margin = telPanel.Margin = voicePanel.Margin = new Thickness(0);
            gsView.Children.Add(main); gsMain = main;

            Grid side = new Grid(); Grid.SetColumn(side, 1);
            side.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            side.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            side.Children.Add(ProfileCard());
            gsWrite = WriteCard(); Grid.SetRow(gsWrite, 1); side.Children.Add(gsWrite);
            gsView.Children.Add(side); gsSide = side;

            gsTimer = new DispatcherTimer(DispatcherPriority.Normal) { Interval = TimeSpan.FromSeconds(2) };
            gsTimer.Tick += delegate { GsStatus(); };
            StartVisorAutoBind();
            Loaded += delegate { TelRefresh(); };   // sets the telemetry switches from the real files
            GrpcStream.PassSource = TelPassForGame;   // v181: 5.0 passphrase
            Loaded += delegate { ScreenInit(); };   // v106: the second-screen web page (starts if it was on)
            Loaded += delegate { VoiceInit(); };    // v146: voice alerts (start if they were on)
            gsTimer.Tick += delegate { if (voicePanel != null && voicePanel.Visibility == Visibility.Visible) VoiceRefresh(); };
            gsTimer.Tick += delegate { if (telPanel != null && telPanel.Visibility == Visibility.Visible) ScreenRefresh(); };
            SelectTab("Display");
            return gsView;
        }

        FrameworkElement gsSubsRow, gsPanelsGrid, kbPanel, telPanel, gsMain, gsSide, gsWrite;
        void SelectCategory(string name) {
            bool g = name == "Graphics";
            gsSubsRow.Visibility = gsPanelsGrid.Visibility = g ? Visibility.Visible : Visibility.Collapsed;
            kbPanel.Visibility = name == "Bindings" ? Visibility.Visible : Visibility.Collapsed;
            telPanel.Visibility = name == "Telemetry" ? Visibility.Visible : Visibility.Collapsed;
            bool voice = name == "Voice Alerts";   // v146: wide - takes the side panel's column too
            voicePanel.Visibility = voice ? Visibility.Visible : Visibility.Collapsed;
            // the side panel belongs to Graphics; Bindings only needs its version picker
            bool wide = voice || name == "Telemetry";
            gsWrite.Visibility = g ? Visibility.Visible : Visibility.Collapsed;
            gsSide.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
            Grid.SetColumnSpan(gsMain, wide ? 2 : 1); ((Grid)gsMain).Margin = new Thickness(0, 0, wide ? 0 : 18, 0);
            if (voice) { TelRefresh(); VoiceRefresh(); }
            if (name == "Bindings") { KbRefresh(); MfdRefresh(); KbEditorStatus(); }
            if (name == "Telemetry") TelRefresh();
        }

        // ---------- Keybinds (v101): the game's hidden Visor HUD toggle, which has no key by default ----------
        Dropdown kbKey; Action<bool> kbSet; TextBlock kbCurrent, kbStatus, kbClash; string kbFound, kbPick = Keybinds.VisorDefault;
        FrameworkElement KeybindsPanel() {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(22, 20, 22, 20), Margin = new Thickness(0, 14, 0, 0), VerticalAlignment = VerticalAlignment.Stretch };
            StackPanel s = new StackPanel();
            // v217: one list, every row built the same way (BindRow): name + description, switch, key
            s.Children.Add(new TextBlock { Text = "Bindings", Foreground = Ui.Text, FontSize = Ui.FsTitle, FontWeight = FontWeights.SemiBold });
            s.Children.Add(new TextBlock { Text = "The keys StarMaster looks after for you", Foreground = Ui.Faint, FontSize = Ui.FsNote, Margin = new Thickness(0, 3, 0, 4) });

            kbKey = new Dropdown(Keybinds.Labels, Keybinds.Label(kbPick), 130);
            kbKey.OnChange = delegate (string l) { int i = Array.IndexOf(Keybinds.Labels, l); if (i >= 0) kbPick = Keybinds.Keys[i]; KbWrite(kbPick); };
            Border kbOn = Toggle(false, delegate (bool v) { KbWrite(v ? kbPick : null); }, out kbSet);
            StackPanel msgs = new StackPanel();
            kbCurrent = new TextBlock { Foreground = Ui.Warn }; kbClash = new TextBlock { Foreground = Ui.Warn }; kbStatus = new TextBlock { Foreground = Ui.Good };
            foreach (TextBlock m in new[] { kbCurrent, kbClash, kbStatus }) { m.FontSize = Ui.FsDetail; m.TextWrapping = TextWrapping.Wrap; m.Margin = new Thickness(0, 6, 0, 0); m.Visibility = Visibility.Collapsed; msgs.Children.Add(m); }
            FrameworkElement visor = BindRow("Visor HUD", "Shows or hides your visor HUD in the game. The game has this but gives it no key. Change it while the game is closed; your old binds are backed up first.", kbOn, kbKey, msgs);
            visor.ToolTip = "In the game: Keybindings \u203a \u201c[Experimental] VR - Visor Toggle On / Off\u201d (" + Keybinds.VisorAction + "). Saved for the version picked on the right.";

            // v102: the same setting as on the Overlay tab
            hkKbDrop = new Dropdown(HotkeyChoices, HkLabel(monHotkey), 130) { IsEnabled = monHotkeyOn, Opacity = monHotkeyOn ? 1.0 : 0.4 };
            hkKbDrop.OnChange = delegate (string k) { monHotkey = HkKey(k); HotkeyChanged(); };
            Border hkOn = Toggle(monHotkeyOn, delegate (bool v) { monHotkeyOn = v; HotkeyChanged(); }, out hkKbSet);
            s.Children.Add(BindRow("Stats overlay", "Shows or hides StarMaster's stats overlay. While StarMaster runs, no other app receives this key.", hkOn, hkKbDrop, null));

            // v160: once each time you spawn in (chat and the HUD both start switched on at every launch)
            s.Children.Add(BindRow("Hide chat when you spawn in", "The game always starts with chat on. StarMaster presses your chat key (F12 by default) once, a few seconds after you load in. Needs game telemetry.",
                Toggle(spawnChatOff, delegate (bool v) { spawnChatOff = v; SpawnChanged(); }), null, null));
            spawnStatus = new TextBlock { Foreground = Ui.Faint, FontSize = Ui.FsDetail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Text = spawnLast, Visibility = spawnLast.Length > 0 ? Visibility.Visible : Visibility.Collapsed };
            s.Children.Add(BindRow("Hide visor HUD when you spawn in", "The same for the visor HUD, with the Visor HUD key below. Needs game telemetry.",
                Toggle(spawnHudOff, delegate (bool v) { spawnHudOff = v; SpawnChanged(); }), null, spawnStatus));
            s.Children.Add(MfdRow());
            s.Children.Add(visor);   // last (owner)

            // v201: the editor and the Claude connection go in a second column, so the tab gets shorter, not taller
            StackPanel edCol = new StackPanel(); Grid two = new Grid { MaxWidth = 1500, HorizontalAlignment = HorizontalAlignment.Left };
            two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1.15, GridUnitType.Star) }); two.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(36) }); two.ColumnDefinitions.Add(new ColumnDefinition());
            Grid.SetColumn(edCol, 2); two.Children.Add(s); two.Children.Add(edCol); s = edCol;
            s.Children.Add(new TextBlock { Text = "Binding editor", Foreground = Ui.Text, FontSize = Ui.FsTitle, FontWeight = FontWeights.SemiBold });
            s.Children.Add(new TextBlock { Text = "Every bind in the game  ·  served by StarMaster", Foreground = Ui.Faint, FontSize = Ui.FsNote, Margin = new Thickness(0, 3, 0, 12) });
            s.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Ui.Dim, FontSize = Ui.FsDetail, LineHeight = 19,
                Text = "The whole control profile, not just the keys on the left: browse every action, see conflicts, rebind, and push it to the game. Save to game puts your binds straight into the game while it is closed, ready for the next start. A backup is kept every time." });
            StackPanel edRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 14, 0, 0) };
            Border edOpen = Btn("Open the editor", Ui.AccentGrad(), Ui.Ink, true, delegate { OpenEditor(); });
            edOpen.Padding = new Thickness(18, 0, 18, 0); edRow.Children.Add(edOpen); edRow.Children.Add(Sp(10));
            Border edDir = Btn("Open the folder", Ui.Card2, Ui.Text, false, delegate {
                string home = BindsServer.Home();
                if (string.IsNullOrEmpty(home)) return;
                try { Directory.CreateDirectory(home); OpenLink(home); }   // first use: make it, so there is somewhere to put the files
                catch (Exception ex) { kbEditorStatus.Text = "Could not open the bindings folder: " + ex.Message; kbEditorStatus.Foreground = Ui.Warn; }
            });
            edDir.Padding = new Thickness(14, 0, 14, 0); edRow.Children.Add(edDir);
            s.Children.Add(edRow);
            kbEditorStatus = new TextBlock { Foreground = Ui.Faint, FontSize = Ui.FsDetail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
            s.Children.Add(kbEditorStatus);
            KbEditorStatus();
            s.Children.Add(BackupRow());
            s.Children.Add(new Border { Height = 1, Background = Ui.Line, Margin = new Thickness(0, 24, 0, 20) });
            s.Children.Add(ClaudeSection());

            card.Child = two; return card;
        }

        // ---------- v205: where the backups of binds and game settings go, right under the editor ----------
        TextBlock bbPath, bbStatus;
        StackPanel BackupRow() {
            StackPanel s = new StackPanel { Margin = new Thickness(0, 18, 0, 0) };
            s.Children.Add(new TextBlock { Text = "Backup folder", Foreground = Ui.Text, FontSize = Ui.FsBody, FontWeight = FontWeights.SemiBold });
            bbPath = new TextBlock { Foreground = Ui.Dim, FontSize = Ui.FsDetail, FontFamily = Ui.Mono, TextTrimming = TextTrimming.CharacterEllipsis, Margin = new Thickness(0, 5, 0, 0) }; s.Children.Add(bbPath);
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            Border pick = Btn("Change...", Ui.Card2, Ui.Text, false, delegate { BbPick(); }); pick.Padding = new Thickness(14, 0, 14, 0); row.Children.Add(pick); row.Children.Add(Sp(10));
            Border open = Btn("Open", Ui.Card2, Ui.Text, false, delegate {
                try { Directory.CreateDirectory(BindBackups.Dir()); OpenLink(BindBackups.Dir()); } catch (Exception ex) { BbSay("Could not open the folder: " + ex.Message, false); }
            }); open.Padding = new Thickness(14, 0, 14, 0); row.Children.Add(open); row.Children.Add(Sp(10));
            Border back = Btn("Restore...", Ui.Card2, Ui.Text, false, delegate { BbRestoreList(); }); back.Padding = new Thickness(14, 0, 14, 0); row.Children.Add(back); row.Children.Add(Sp(10));
            Border log = Btn("Change log", Ui.Card2, Ui.Text, false, delegate {
                if (!File.Exists(BindLog.PathOf())) { BbSay("Nothing is logged yet. The log starts with the next bind that changes.", true); return; }
                try { OpenLink(BindLog.PathOf()); } catch (Exception ex) { BbSay("Could not open the log: " + ex.Message, false); }
            }); log.ToolTip = "Every bind that changed: when, from what, to what"; log.Padding = new Thickness(14, 0, 14, 0); row.Children.Add(log);
            s.Children.Add(row);
            bbStatus = new TextBlock { FontSize = Ui.FsDetail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 8, 0, 0) }; s.Children.Add(bbStatus);
            BbShow(); return s;
        }
        void BbSay(string t, bool ok) { bbStatus.Text = t; bbStatus.Foreground = ok ? Ui.Good : Ui.Warn; }
        void BbShow() { string d = BindBackups.Dir(); bbPath.Text = d; bbPath.ToolTip = d; BbHint(); }
        void BbHint() { bbStatus.Text = "Your binds and game settings, copied before every change. The newest " + BindBackups.Keep + " of each are kept."; bbStatus.Foreground = Ui.Faint; }
        void BbPick() {
            string from = BindBackups.Dir(), p = Seam.Headless ? Seam.Folder : FolderPicker.Pick(new WindowInteropHelper(this).Handle, "Choose where StarMaster keeps its backups of your binds and game settings", from); if (p == null) return;
            if (string.Equals(p.TrimEnd('\\'), from.TrimEnd('\\'), StringComparison.OrdinalIgnoreCase)) return;
            string why = BindBackups.Refuse(p, scRootNow); if (why != null) { ShowAlert("Can't use that folder", why); return; }
            ShowConfirm("Change the backup folder", "New backups go to:\n\n" + p + "\n\nThe ones you have now move there too.", "Use this folder", delegate {
                BbSay("Moving...", true);
                System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                    int moved = 0, failed = 0; string err = null;
                    try { lock (BindsServer.SaveLock) { bindBackupDir = p; failed = BindBackups.MoveTo(from, p, out moved); } } catch (Exception ex) { err = ex.Message; }
                    Dispatcher.BeginInvoke(new Action(delegate {
                        SaveConfig(); BbShow();
                        if (err != null || failed > 0) BbSay("New backups go here now, but " + (err != null ? "the old ones could not all be moved: " + err : failed + " old ones could not be moved") + ". They are still in " + from, false);
                        else BbSay("Done. " + (moved == 1 ? "1 backup" : moved + " backups") + " moved here.", true);
                    }));
                });
            });
        }
        static string BbName(BindBackups.Item i) {
            if (i.Kind == BindBackups.Settings) return "Game settings  \u00b7  " + i.Where;
            if (i.Kind == BindBackups.Binds) return "Binds in the game  \u00b7  " + i.Where;
            return i.Where.Length > 0 ? "Your profile  \u00b7  the copy in " + i.Where : "Your profile";
        }
        void BbRestoreList() {
            List<BindBackups.Item> all; try { all = BindBackups.List(); } catch (Exception ex) { ShowAlert("Can't read the backup folder", ex.Message); return; }
            if (all.Count == 0) { ShowAlert("No backups yet", "StarMaster makes one each time it changes your binds or game settings."); return; }
            StackPanel s = DialogShell("Restore a backup", 560), list = new StackPanel();
            foreach (BindBackups.Item i in all) {
                BindBackups.Item it = i;
                Border r = new Border { Padding = new Thickness(11, 7, 11, 7), CornerRadius = new CornerRadius(8), Cursor = Cursors.Hand, Background = Brushes.Transparent };
                DockPanel d = new DockPanel();
                TextBlock when = new TextBlock { Text = i.When.ToString("ddd d MMM yyyy  HH:mm"), Foreground = Ui.Dim, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center }; DockPanel.SetDock(when, Dock.Right); d.Children.Add(when);
                d.Children.Add(new TextBlock { Text = BbName(i), Foreground = Ui.Text, FontSize = Ui.FsDetail }); r.Child = d;
                Ui.RowHoverPress(r);
                r.MouseLeftButtonUp += delegate {
                    ShowConfirm("Restore this backup?", BbName(it) + "\n" + it.When.ToString("dddd d MMMM yyyy, HH:mm:ss") + "\n\nWhat you have now is backed up first." + (it.Kind == BindBackups.Profile ? " Then press Save to game in the editor to use it." : " The game must be closed."), "Restore", delegate {
                        string why = BindsEdit.Restore(it, scRootNow);
                        if (why != null) BbSay(why, false); else { BbSay("Restored: " + BbName(it).Replace("  ", " ") + ", " + it.When.ToString("d MMM HH:mm") + "." + (it.Kind == BindBackups.Profile ? " Press Save to game in the editor to use it." : ""), true); if (it.Kind == BindBackups.Binds) KbRefresh(); }
                    });
                };
                list.Children.Add(r);
            }
            Pager pg = new Pager { Uid = "restore-list" }; List<UIElement> rows = new List<UIElement>(); foreach (UIElement e in list.Children) rows.Add(e); list.Children.Clear(); pg.Set(rows);
            pg.RowsHeight = Math.Min(Math.Max(240, Math.Min(460, ActualHeight - 330)) - 40, all.Count * 36); s.Children.Add(pg);   // #219: Newer / Older, not a scrolling list
            Border cancel = Btn("Cancel", Ui.Card2, Ui.Text, false, delegate { HideOverlay(); }); cancel.Padding = new Thickness(16, 0, 16, 0); cancel.HorizontalAlignment = HorizontalAlignment.Right; cancel.Margin = new Thickness(0, 14, 0, 0); s.Children.Add(cancel);
            ShowWide(s, 620);
        }
        // Once per start: backups StarMaster used to leave in the game's folders and in .backups\ join the others
        void BbCollect() {
            string root = scRootNow;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                int moved = 0, failed = 0;
                try { List<string> dirs = new List<string>(); foreach (string c in BackupOps.DetectChannels(root)) dirs.Add(Path.Combine(root, c)); lock (BindsServer.SaveLock) failed = BindBackups.Collect(dirs, out moved); } catch { return; }   // nothing is lost: tried again at the next start
                if (moved > 0 || failed > 0) Dispatcher.BeginInvoke(new Action(delegate { if (bbStatus != null) BbSay("Moved " + moved + " older backups here." + (failed > 0 ? " " + failed + " could not be moved yet." : ""), failed == 0); }));
            });
        }

        // v201: connects the player's own Claude to StarMasterMcp.exe, which answers questions about their binds and changes them
        StackPanel ClaudeSection() {
            string dir = AppDomain.CurrentDomain.BaseDirectory, ext = Path.Combine(dir, "StarMaster.mcpb"), exe = Path.Combine(dir, "StarMasterMcp.exe");
            StackPanel s = new StackPanel();
            s.Children.Add(new TextBlock { Text = "StarMaster MCP", Foreground = Ui.Text, FontSize = Ui.FsTitle, FontWeight = FontWeights.SemiBold });
            s.Children.Add(new TextBlock { Text = "An MCP server  \u00b7  lets Claude read and change your Star Citizen binds", Foreground = Ui.Faint, FontSize = Ui.FsNote, Margin = new Thickness(0, 3, 0, 12) });
            s.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Ui.Dim, FontSize = Ui.FsDetail, LineHeight = 19,
                Text = "MCP is how Claude connects to other apps. Add this server once, then just ask: \u201cWhat does button 3 do?\u201d, \u201cDo any of my binds clash?\u201d, \u201cPut landing gear on the pinky button.\u201d Claude shows you every change before it saves, and backs up your old binds first. You only need one of these: the one for the Claude you use." });
            string cmd = "claude mcp add --scope user starmaster -- \"" + exe + "\"";
            TextBlock st = new TextBlock { Foreground = Ui.Faint, FontSize = Ui.FsDetail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
            Action<string, bool> say = delegate (string t, bool ok) { st.Text = t; st.Foreground = ok ? Ui.Good : Ui.Warn; };
            Func<string, string, Border, TextBlock, UIElement> way = delegate (string app, string how, Border btn, TextBlock state) {   // the step on the left, its button on the right
                TextBlock t = new TextBlock { TextWrapping = TextWrapping.Wrap, FontSize = Ui.FsDetail, Foreground = Ui.Dim, VerticalAlignment = VerticalAlignment.Center };
                t.Inlines.Add(new Run(app) { Foreground = Ui.Text, FontWeight = FontWeights.SemiBold }); t.Inlines.Add(new Run("  \u00b7  " + how));
                state.FontSize = Ui.FsDetail; state.Margin = new Thickness(0, 4, 0, 0); StackPanel left = new StackPanel { VerticalAlignment = VerticalAlignment.Center }; left.Children.Add(t); left.Children.Add(state);
                btn.Padding = new Thickness(14, 0, 14, 0); btn.MinWidth = 140; btn.Margin = new Thickness(14, 0, 0, 0); btn.VerticalAlignment = VerticalAlignment.Center; DockPanel.SetDock(btn, Dock.Right);
                DockPanel d = new DockPanel { Margin = new Thickness(0, 14, 0, 0) }; d.Children.Add(btn); d.Children.Add(left); return d;
            };
            Border file = Btn("Add to Claude", Ui.Card2, Ui.Text, false, delegate {   // #219: one gradient button per card (Open the editor)
                if (!File.Exists(ext)) { say("StarMaster.mcpb is missing from " + dir + ". Install StarMaster again.", false); return; }
                try {
                    string app = ClaudeLink.DesktopExe();
                    if (app != null) { Elevate.RunAsUser(app, "\"" + ext + "\"", "Add StarMaster to Claude.lnk"); say("Claude is opening. Press Install when it asks.", true); return; }
                    System.Diagnostics.Process.Start(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select,\"" + ext + "\""); say("Couldn't find the Claude desktop app. If you have it, open its Settings \u203a Desktop app \u203a Extensions and drag StarMaster.mcpb in.", false);
                } catch (Exception ex) { say("Could not open Claude: " + ex.Message, false); }
            });
            Border copy = Btn("Copy the command", Ui.Card2, Ui.Text, false, delegate {
                if (!File.Exists(exe)) { say("StarMasterMcp.exe is missing from " + dir + ". Install StarMaster again.", false); return; }
                try { Clipboard.SetText(cmd); say("Copied. Run it in a terminal, then restart Claude Code.", true); } catch (Exception ex) { say("Could not copy: " + ex.Message, false); }
            });
            // the command itself, selectable; wraps instead of scrolling
            Border box = new Border { Margin = new Thickness(0, 10, 0, 0), Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(10, 8, 10, 8),
                Child = new TextBox { Text = cmd, IsReadOnly = true, TextWrapping = TextWrapping.Wrap, Background = Brushes.Transparent, BorderThickness = new Thickness(0), Padding = new Thickness(0), Foreground = Ui.Text, FontFamily = Ui.Mono, FontSize = Ui.FsDetail } };
            s.Children.Add(way("Claude desktop app", "press Add, then Install in Claude.", file, claudeDesktop = new TextBlock()));
            s.Children.Add(way("Claude Code", "run this command once in a terminal, then restart Claude Code.", copy, claudeCode = new TextBlock())); s.Children.Add(box);
            s.Children.Add(st);
            // looks again while the tab is open, so the light changes by itself once Claude has it
            DispatcherTimer look = new DispatcherTimer { Interval = TimeSpan.FromSeconds(3) }; look.Tick += delegate { ClaudeRefresh(); };
            s.IsVisibleChanged += delegate { if (s.IsVisible) { ClaudeRefresh(); look.Start(); } else look.Stop(); };
            return s;
        }
        TextBlock claudeDesktop, claudeCode; bool claudeBusy;
        void ClaudeRefresh() {
            if (claudeBusy) return; claudeBusy = true;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                ClaudeLink.State d = ClaudeLink.Desktop(), c = ClaudeLink.Code();
                Dispatcher.BeginInvoke(new Action(delegate { claudeBusy = false; ClaudeShow(claudeDesktop, d); ClaudeShow(claudeCode, c); }));
            });
        }
        static void ClaudeShow(TextBlock t, ClaudeLink.State s) {
            t.Text = "\u25cf  " + (s == ClaudeLink.State.Yes ? "Added" : s == ClaudeLink.State.Off ? "Added, but switched off in Claude" : s == ClaudeLink.State.Unknown ? "Couldn't check" : "Not added");
            t.Foreground = s == ClaudeLink.State.Yes ? (Brush)Ui.Good : s == ClaudeLink.State.Off ? Ui.Warn : Ui.Faint;
        }
        TextBlock kbEditorStatus;
        void OpenEditor() {
            if (SecondScreen.Running) { string url = "http://localhost:" + SecondScreen.Port + "/editor/"; if (Seam.Headless) Seam.Open(url); else Elevate.OpenApp(url); }
            else ShowAlert("The editor isn't running", !screenOn ? "The editor is a web page from StarMaster. Switch on Web page on the Telemetry tab, then open it again." : "StarMaster's web page isn't running: " + (SecondScreen.Error ?? "unknown error") + ".");
        }
        // Says which binds the editor will work on
        void KbEditorStatus() {
            if (kbEditorStatus == null) return;
            try {
                string home = BindsServer.Home();
                string profile = string.IsNullOrEmpty(home) ? null : Path.Combine(home, BindsServer.ProfileName);
                kbEditorStatus.Text = profile != null && File.Exists(profile) ? "Works on your profile, " + profile : "Works on the binds in the game itself";
                kbEditorStatus.Foreground = Ui.Faint;
            } catch (Exception ex) {
                kbEditorStatus.Text = "Could not check the bindings folder: " + ex.Message;
                kbEditorStatus.Foreground = Ui.Warn;
            }
        }
        // ---------- v160: hide chat / visor HUD on spawn ----------
        bool spawnChatOff, spawnHudOff; TextBlock spawnStatus; string spawnLast = "";
        int spawnSeen;   // when the player data first arrived
        string spawnDone = null;   // null = not in config yet (first launch of v172): adopt a game that is already running instead of pressing mid-game
          // v172: the game process we already did it for (pid:start ticks), in config so a StarMaster restart (an update) mid-game doesn't press the keys again and turn chat back on
        bool SpawnWanted { get { return spawnChatOff || spawnHudOff; } }
        // One row of the Bindings list. The switch and key columns are fixed, so every row lines up
        FrameworkElement BindRow(string name, string what, UIElement onOff, Dropdown key, UIElement msgs) {
            Grid g = new Grid();
            g.ColumnDefinitions.Add(new ColumnDefinition()); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(80) }); g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(142) });
            StackPanel l = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            l.Children.Add(new TextBlock { Text = name, Foreground = Ui.Text, FontSize = Ui.FsBody, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap });
            l.Children.Add(new TextBlock { Text = what, Foreground = Ui.Dim, FontSize = Ui.FsDetail, LineHeight = 17, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 4, 0, 0) });
            if (msgs != null) l.Children.Add(msgs);
            g.Children.Add(l);
            ((FrameworkElement)onOff).HorizontalAlignment = HorizontalAlignment.Right; Grid.SetColumn(onOff, 1); g.Children.Add(onOff);
            if (key != null) { key.Width = 130; key.HorizontalAlignment = HorizontalAlignment.Right; Grid.SetColumn(key, 2); g.Children.Add(key); }
            return new Border { Child = g, BorderBrush = Ui.Line, BorderThickness = new Thickness(0, 0, 0, 1), Padding = new Thickness(0, 16, 0, 16) };
        }
        static void KbSay(TextBlock t, string text, Brush c) { t.Text = text; t.Foreground = c; t.Visibility = text.Length > 0 ? Visibility.Visible : Visibility.Collapsed; }
        void SpawnChanged() {
            if (SpawnWanted) Stream(true);
            else if (!VoiceRuns && !(screenOn && SecondScreen.Running)) Stream(false);
            SaveConfig();
        }
        // every second (MonTick): once per game process, after the player's data has been arriving for 8 s
        // (chat and HUD are up by then) and Star Citizen is in front, press the chosen keys
        void SpawnTick() {
            if (!SpawnWanted) return;
            if (!GrpcStream.Running) Stream(true);
            int pid = 0; string key = "";
            if (Seam.Headless) { pid = Seam.GameRunning ? 1 : 0; key = "1:1"; }
            else try { System.Diagnostics.Process[] ps = System.Diagnostics.Process.GetProcessesByName("StarCitizen"); if (ps.Length > 0) { pid = ps[0].Id; key = pid.ToString(); try { key += ":" + ps[0].StartTime.ToUniversalTime().Ticks; } catch { } } } catch { }
            if (pid == 0) { spawnSeen = 0; if (spawnDone == null) spawnDone = ""; return; }
            if (spawnDone == null) { spawnDone = key; SaveConfig(); return; }
            if (key == spawnDone) return;
            if (!LiveState.ActorFresh(3000)) { spawnSeen = 0; return; }
            int now = Environment.TickCount;
            if (spawnSeen == 0) { spawnSeen = now; return; }
            if (unchecked(now - spawnSeen) < 8000 || Native.ActiveProcessName() != "StarCitizen") return;
            spawnDone = key; SaveConfig();
            bool chat = spawnChatOff, hud = spawnHudOff;
            System.Threading.ThreadPool.QueueUserWorkItem(delegate {
                List<string> done = new List<string>(), fail = new List<string>();
                if (chat) { string r = ScreenPress("chat"); if (r == null) done.Add("chat"); else fail.Add(r); }
                if (chat && hud) System.Threading.Thread.Sleep(400);
                if (hud) { string r = ScreenPress("visor"); if (r == null) done.Add("visor HUD"); else fail.Add(r); }
                string msg = (done.Count > 0 ? "Hid " + string.Join(" and ", done) + " at " + DateTime.Now.ToString("HH:mm") : "") + (fail.Count > 0 ? (done.Count > 0 ? ". " : "") + string.Join(". ", fail) : "");
                Dispatcher.BeginInvoke(new Action(delegate { spawnLast = msg; if (spawnStatus != null) { KbSay(spawnStatus, msg, fail.Count > 0 ? Ui.Warn : Ui.Good); } }));
            });
        }
        // ---------- Telemetry (v103): the game's local telemetry service, used by live HUD / second-screen tools ----------
        Action<bool> telSet, telHeaderSet; TextBlock telCfgLine, telEnvLine, telPassLine, telStatus; Border telCfgDot, telEnvDot, telPassDot;
        // v181 (Star Citizen 5.0): StarMaster's telemetry passphrase (config tel_pass), written into user.cfg with the switch
        string telPass = "";
        string TelPass() { if (!Telemetry.ValidPass(telPass)) { telPass = Telemetry.NewPass(); SaveConfig(); } return telPass; }
        // the passphrase the running game uses: its channel's user.cfg, else ours (called by GrpcStream on each connect, off the UI thread)
        string TelPassForGame() {
            try { string dir = ScreenDir(); string p = dir == null ? null : Path.Combine(dir, "user.cfg"); if (p != null && File.Exists(p)) { string pp = Telemetry.ReadPass(File.ReadAllText(p)); if (pp != null) return pp; } } catch { }
            return Telemetry.ValidPass(telPass) ? telPass : null;
        }
        // players who switched telemetry on before v181 get a passphrase too (only while the game is closed)
        void TelPassMigrate() {
            if (scRoot == null || ScRunning()) return;
            string root = scRoot.Text.Trim();
            foreach (string ch in TelChannels()) {
                try {
                    string p = Path.Combine(root, ch, "user.cfg"); if (!File.Exists(p)) continue;
                    string text = File.ReadAllText(p);
                    if (!Telemetry.CfgOn(text)) continue;
                    string nt = Telemetry.SetTrig(Telemetry.SetPass(text, TelPass()));   // v185: + game actions
                    if (nt != text) File.WriteAllText(p, nt);
                } catch { }
            }
        }
        FrameworkElement TelemetryPanel() {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(22, 20, 22, 20), Margin = new Thickness(0, 14, 0, 0), VerticalAlignment = VerticalAlignment.Stretch };
            StackPanel s = new StackPanel();
            s.Children.Add(new TextBlock { Text = "Game telemetry", Foreground = Ui.Text, FontSize = Ui.FsTitle, FontWeight = FontWeights.SemiBold });
            s.Children.Add(new TextBlock { Text = "Star Citizen's local telemetry service  ·  the game has it off unless this is on", Foreground = Ui.Faint, FontSize = Ui.FsNote, Margin = new Thickness(0, 3, 0, 12) });
            s.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Ui.Dim, FontSize = Ui.FsDetail, LineHeight = 19,
                Text = "Lets the game share live flight information (speed, fuel, gear, lights, health and more) with apps on this PC, such as live HUDs and second screens. It doesn't touch the game itself. Turning it on sets two lines in user.cfg for every channel, plus a Windows setting for your account." });
            Grid row = new Grid { Margin = new Thickness(0, 20, 0, 0) };
            row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) }); row.ColumnDefinitions.Add(new ColumnDefinition());
            row.Children.Add(new TextBlock { Text = "Telemetry", Foreground = Ui.Dim, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center });
            Border t = Toggle(false, delegate (bool v) { TelWrite(v, false); }, out telSet); t.HorizontalAlignment = HorizontalAlignment.Right;   // #219: at the card's right edge
            Grid.SetColumn(t, 1);
            row.Children.Add(t); s.Children.Add(row);
            StackPanel lines = new StackPanel { Margin = new Thickness(150, 14, 0, 0) };
            lines.Children.Add(StatusLine(out telCfgDot, out telCfgLine)); Wrap420((TextBlock)telCfgLine);
            lines.Children.Add(StatusLine(out telEnvDot, out telEnvLine)); Wrap420((TextBlock)telEnvLine);
            lines.Children.Add(StatusLine(out telPassDot, out telPassLine)); Wrap420((TextBlock)telPassLine);
            telPassLine.ToolTip = "Star Citizen 5.0 only lets apps read telemetry with this passphrase. StarMaster puts it in user.cfg for you; other apps (such as RSI's Telemetry Viewer) need it too.";
            s.Children.Add(lines);
            telStatus = new TextBlock { Foreground = Ui.Good, FontSize = Ui.FsDetail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(150, 8, 0, 0) }; s.Children.Add(telStatus);
            s.Children.Add(Note("After switching it on or off, fully quit the RSI Launcher (from the tray too) and start it again - the game only picks up the Windows setting from a freshly started launcher. Can't be changed while the game is running."));

            // v106: the second screen / iPad page
            StackPanel s1 = s; s = new StackPanel();   // #219: the second screen gets a card of its own beside it
            s.Children.Add(new TextBlock { Text = "Second screen", Foreground = Ui.Text, FontSize = Ui.FsTitle, FontWeight = FontWeights.SemiBold });
            s.Children.Add(new TextBlock { TextWrapping = TextWrapping.Wrap, Foreground = Ui.Dim, FontSize = Ui.FsDetail, LineHeight = 19, Margin = new Thickness(0, 6, 0, 0),
                Text = "Shows the game's live flight data and StarMaster's performance stats in a web page on an iPad, phone or another screen. Open one of the addresses below in its browser (over Tailscale or a network you allow). The page fits the screen without scrolling." });
            Grid sr = new Grid { Margin = new Thickness(0, 16, 0, 0) };
            sr.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) }); sr.ColumnDefinitions.Add(new ColumnDefinition());
            sr.Children.Add(new TextBlock { Text = "Web page", Foreground = Ui.Dim, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center });
            Border st = Toggle(screenOn, delegate (bool v) { screenOn = v; if (v) ScreenNets.AllowCurrent(); ScreenApply(); SaveConfig(); }, out screenSet); st.HorizontalAlignment = HorizontalAlignment.Right;
            Grid.SetColumn(st, 1);
            sr.Children.Add(st); s.Children.Add(sr);
            StackPanel info = new StackPanel { Margin = new Thickness(150, 12, 0, 0) };
            info.Children.Add(StatusLine(out scrDot, out scrLine)); Wrap420(scrLine);
            info.Children.Add(StatusLine(out scrGameDot, out scrGameLine)); Wrap420(scrGameLine);
            Border allow = Btn("Allow this network", Ui.Card2, Ui.Text, false, delegate { ScreenNets.Net n = scrNet; if (n != null) ScreenNets.Allow(n); }); allow.Padding = new Thickness(12, 0, 12, 0); allow.Height = 28; allow.Margin = new Thickness(0, 6, 0, 0); allow.HorizontalAlignment = HorizontalAlignment.Left;
            scrNetRow = new StackPanel { Margin = new Thickness(0, 4, 0, 0), Visibility = Visibility.Collapsed };   // #219: the button under the line, so both fit a half-width card
            scrNetLine = new TextBlock { Foreground = Ui.Warn, FontSize = Ui.FsDetail, MaxWidth = 420, TextWrapping = TextWrapping.Wrap, VerticalAlignment = VerticalAlignment.Center };
            scrNetRow.Children.Add(scrNetLine); scrNetRow.Children.Add(allow); info.Children.Add(scrNetRow);
            scrAddr = new StackPanel { Margin = new Thickness(0, 6, 0, 0) }; info.Children.Add(scrAddr);
            StackPanel codeRow = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 10, 0, 0) };
            Border open = Btn("Open here", Ui.Card2, Ui.Text, false, delegate { OpenLink("http://localhost:" + SecondScreen.Port + "/"); });
            open.Padding = new Thickness(12, 0, 12, 0); open.Height = 28; codeRow.Children.Add(open);
            scrForget = Btn("Forget other networks", Ui.Card2, Ui.Text, false, delegate { ScreenNets.ForgetOthers(); }); scrForget.Padding = new Thickness(12, 0, 12, 0); scrForget.Height = 28; scrForget.Margin = new Thickness(8, 0, 0, 0); scrForget.Visibility = Visibility.Collapsed;
            scrForget.ToolTip = "Networks you allowed before and aren't on now can't open the page any more, until you allow them again."; codeRow.Children.Add(scrForget);
            if (RunningFromInstallDir()) {   // the way back when a part of the setup failed, e.g. the firewall rule
                Border again = Btn("Run setup again", Ui.Card2, Ui.Text, false, delegate { SetupSensors(); }); again.Padding = new Thickness(12, 0, 12, 0); again.Height = 28; again.Margin = new Thickness(8, 0, 0, 0);
                again.ToolTip = "One Windows prompt: the sensor service, port 8420 and the firewall rule are put in place again."; codeRow.Children.Add(again);
            }
            info.Children.Add(codeRow);
            s.Children.Add(info);
            card.Child = s1; card.Margin = new Thickness(0, 0, 9, 0); card.VerticalAlignment = VerticalAlignment.Stretch;
            Border card2 = new Border { CornerRadius = card.CornerRadius, Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = card.Padding, Margin = new Thickness(9, 0, 0, 0), Child = s };
            Grid two = new Grid { Margin = new Thickness(0, 14, 0, 0) };   // #219: two cards share the width and reach the bottom
            two.ColumnDefinitions.Add(new ColumnDefinition()); two.ColumnDefinitions.Add(new ColumnDefinition());
            two.Children.Add(card); Grid.SetColumn(card2, 1); two.Children.Add(card2);
            return two;
        }

        // ---------- second screen (v106) ----------
        bool screenOn; Action<bool> screenSet; TextBlock scrLine, scrGameLine; Border scrDot, scrGameDot; StackPanel scrAddr, scrNetRow; TextBlock scrNetLine; Border scrForget; ScreenNets.Net scrNet; int screenTries;
        internal static Action ScreenStart = SecondScreen.Start;   // tests replace it: they never open the real port
        // v119: a Controls button on the second screen (runs on the web server's worker thread). Presses the action's key
        // only while Star Citizen is the active window; the key is the player's own bind from that game's actionmaps.xml.
        // Returns null when pressed, else a short reason the page shows.
        static readonly object pressLock = new object();
        string ScreenPress(string id) {
            RemoteAction a = RemoteKeys.Find(id);
            if (a == null) return "Unknown button";
            // v185 (5.0): trigger the action through the game when it allows it - no key bind, no window focus needed
            string tr = Seam.Headless ? null : GameActions.Trigger(a.TriggerName, GrpcStream.PassSource);
            if (tr == "") return null;
            if (tr != null) return a.Label + ": " + tr;
            if (Native.ActiveProcessName() != "StarCitizen") return "Star Citizen isn't the active window";
            string dir = null;
            try { dir = Path.GetDirectoryName(Path.GetDirectoryName(ProcPath.Of(Native.ActivePid()))); } catch { }   // <channel>\Bin64\StarCitizen.exe
            if (dir == null) { string root = null; try { root = (string)Dispatcher.Invoke(new Func<string>(delegate { return scRoot.Text.Trim(); })); dir = Path.Combine(root, "LIVE"); } catch { } }
            string xml = null; try { if (dir != null) xml = File.ReadAllText(Path.Combine(dir, Keybinds.Rel)); } catch { }
            string key = RemoteKeys.KeyFor(a, xml); byte[] k = RemoteKeys.Parse(key);
            if (k == null) return string.IsNullOrEmpty(key) ? a.Label + " has no key in the game - bind one in Star Citizen's keybindings" : a.Label + " is bound to " + key + ", which StarMaster can't press";
            byte[] mods = new byte[k.Length - 1]; Array.Copy(k, mods, mods.Length);
            lock (pressLock) {
                if (Native.ActiveProcessName() != "StarCitizen") return "Star Citizen isn't the active window";
                Native.Press(mods, k[k.Length - 1], a.HoldMs);
            }
            return null;
        }
        // v130: the key each Controls button presses, for the page to show (running game's channel, else <SC folder>\LIVE)
        // the running game's channel folder (LIVE / HOTFIX), else <SC folder>\LIVE
        string ScreenDir() {
            string dir = null;
            try { string gx = Seam.Headless ? null : ProcPath.Game(); if (gx != null) dir = Path.GetDirectoryName(Path.GetDirectoryName(gx)); } catch { }
            if (dir == null) { try { dir = Path.Combine(scRootNow, "LIVE"); } catch { } }
            return dir;
        }
        static readonly object namesLock = new object(); static string namesPath; static DateTime namesStamp; static Dictionary<string, string> namesMap;
        // the names in the running game's own text file (there is one when StarStrings is installed), else null
        Dictionary<string, string> NamesMap() {
            try {
                string dir = ScreenDir();
                string f = dir == null ? null : Path.Combine(dir, @"data\Localization\english\global.ini");
                if (f != null && File.Exists(f)) {
                    DateTime t = File.GetLastWriteTimeUtc(f);
                    lock (namesLock) {
                        if (namesMap == null || namesPath != f || namesStamp != t) { namesMap = ItemNames.Parse(File.ReadAllText(f)); namesPath = f; namesStamp = t; }
                        return namesMap;
                    }
                }
            } catch { }
            return null;
        }
        string ScreenNames(string q) {
            Dictionary<string, string> map = NamesMap();
            System.Text.StringBuilder sb = new System.Text.StringBuilder("{");
            int n = 0;
            foreach (string part in q.Split(',')) {
                if (++n > 64) break;
                string name = map == null ? null : ItemNames.Find(map, part);
                if (name == null) continue;
                if (sb.Length > 1) sb.Append(',');
                string shortName = ItemNames.Find(map, ItemNames.ClassOf(part) + "_short");
                TelemetrySchema.Json(sb, ItemNames.ClassOf(part)); sb.Append(":{\"n\":"); TelemetrySchema.Json(sb, name);
                if (shortName != null) { sb.Append(",\"s\":"); TelemetrySchema.Json(sb, shortName); }
                sb.Append('}');
            }
            return sb.Append('}').ToString();
        }
        // every open page asks twice a minute: the binds are only read again when their file has changed
        static readonly object keysLock = new object(); static string keysOf, keysJson;
        string ScreenKeys() {
            string dir = ScreenDir(), xml = null;
            lock (keysLock) {
                string of = "";
                try { if (dir != null) { FileInfo f = new FileInfo(Path.Combine(dir, Keybinds.Rel)); if (f.Exists) { of = f.FullName + "|" + f.LastWriteTimeUtc.Ticks + "|" + f.Length; if (of == keysOf) return keysJson; xml = File.ReadAllText(f.FullName); } } } catch { of = ""; }
                string json = KeysJson(xml); keysOf = of == "" ? null : of; keysJson = json; return json;
            }
        }
        static string KeysJson(string xml) {
            System.Text.StringBuilder sb = new System.Text.StringBuilder("{");
            foreach (RemoteAction a in RemoteKeys.Catalog) {
                string key = RemoteKeys.KeyFor(a, xml);
                if (sb.Length > 1) sb.Append(',');
                TelemetrySchema.Json(sb, a.Id); sb.Append(":{\"k\":"); TelemetrySchema.Json(sb, RemoteKeys.Pretty(key));
                sb.Append(",\"ok\":").Append(RemoteKeys.Parse(key) != null ? "true" : "false").Append('}');
            }
            return sb.Append('}').ToString();
        }
        static string Embedded(string name) { using (Stream rs = typeof(MainWindow).Assembly.GetManifestResourceStream(name)) using (StreamReader r = new StreamReader(rs)) return r.ReadToEnd(); }
        void ScreenInit() {
            try { using (Stream rs = typeof(MainWindow).Assembly.GetManifestResourceStream("StarMaster.SecondScreen.html")) if (rs != null) using (StreamReader r = new StreamReader(rs)) SecondScreen.Page = r.ReadToEnd(); } catch { }
            try { SecondScreen.EditorPage = BindsEdit.Page(Embedded("StarMaster.Editor.html"), Embedded("StarMaster.StickLeft.svg"), Embedded("StarMaster.StickRight.svg"), Embedded("StarMaster.VirpilLeft.svg"), Embedded("StarMaster.VirpilRight.svg")); } catch { }
            SecondScreen.Version = Version;
            // only someone who already uses the second screen gets the network this PC is on allowed without asking
            if (!screenOn && ScreenNets.Text == null) ScreenNets.Text = "";
            ScreenNets.Changed = delegate { Dispatcher.BeginInvoke(new Action(delegate { SaveConfig(); ScreenRefresh(); })); };
            ScreenApply();
        }
        void ScreenApply() {
            if (screenOn) { ScreenStart(); if (SecondScreen.Running) Stream(true); }
            else { SecondScreen.Stop(); if (!VoiceRuns && !SpawnWanted) Stream(false); }   // v146: voice alerts read the same stream
            ScreenRefresh();
        }
        // every 3 s: a server that couldn't start is tried again now and then, so it runs as soon as the one-time setup is done
        void ScreenRetry() {
            if (!screenOn || SecondScreen.Running || ++screenTries % 2 != 0) return;
            ScreenStart(); if (SecondScreen.Running) Stream(true); ScreenRefresh();
        }
        void ScreenRefresh() {
            if (scrLine == null) return;
            if (screenSet != null) screenSet(screenOn);
            if (!screenOn) { scrDot.Background = Ui.Faint; scrLine.Text = "Off"; }
            else if (SecondScreen.Running) { scrDot.Background = Ui.Good; scrLine.Text = "Running on port " + SecondScreen.Port + (SecondScreen.Clients > 0 ? "  ·  " + SecondScreen.Clients + " screen" + (SecondScreen.Clients == 1 ? "" : "s") + " connected" : ""); }
            else { scrDot.Background = Ui.Crit; scrLine.Text = "Not running: " + (SecondScreen.Error ?? "unknown error"); }
            scrGameDot.Background = !screenOn ? Ui.Faint : LiveState.Connected ? Ui.Good : Ui.Warn;
            scrGameLine.Text = "Game data: " + (!screenOn ? "off" : LiveState.Connected ? "live" : LiveState.Status);
            if (screenOn && SecondScreen.Running) ScreenNets.Look();
            scrNet = screenOn ? ScreenNets.Blocked() : null; scrNetRow.Visibility = scrNet == null ? Visibility.Collapsed : Visibility.Visible;
            if (scrNet != null) scrNetLine.Text = "The network \"" + scrNet.Name + "\" isn't allowed yet: devices on it can't open the page.";
            scrForget.Visibility = screenOn && ScreenNets.Others > 0 ? Visibility.Visible : Visibility.Collapsed;
            scrAddr.Children.Clear();
            if (screenOn && SecondScreen.Running)
                foreach (string a in SecondScreen.Addresses()) {
                    TextBox tb = new TextBox { Text = a, IsReadOnly = true, BorderThickness = new Thickness(0), Background = Brushes.Transparent, Foreground = Ui.Text, FontFamily = Ui.Mono, FontSize = Ui.FsNote, Margin = new Thickness(0, 2, 0, 2) };
                    scrAddr.Children.Add(tb);
                }
        }
        static Dictionary<string, object> PerfDict(SysMon.Sample m) {
            Dictionary<string, object> p = new Dictionary<string, object>();
            p["fps"] = m.Fps; p["cpu"] = m.CpuTotal; p["cpuTemp"] = m.CpuTempC; p["cpuW"] = m.CpuPowerW; p["cpuName"] = m.CpuName;
            p["ramUsed"] = m.RamUsedGB; p["ramTotal"] = m.RamTotalGB;
            if (m.GpuOk) { p["gpu"] = m.GpuPct; p["gpuTemp"] = m.GpuTempC; p["gpuW"] = m.GpuPowerW; p["gpuName"] = m.GpuName; p["vramUsed"] = m.VramUsedGB; p["vramTotal"] = m.VramTotalGB; }
            return p;
        }
        string[] TelChannels() { try { return BackupOps.DetectChannels(scRoot.Text.Trim()); } catch { return new string[0]; } }
        void TelRefresh() {
            if (scRoot == null) return;
            string root = scRoot.Text.Trim(); List<string> on = new List<string>(), off = new List<string>();
            foreach (string ch in TelChannels()) {
                string p = Path.Combine(root, ch, "user.cfg"); string text = "";
                try { if (File.Exists(p)) text = File.ReadAllText(p); } catch { }
                (Telemetry.CfgOn(text) ? on : off).Add(ch);
            }
            bool env = Seam.Headless ? Seam.TelemetryEnv : Telemetry.EnvOn(), cfgAll = on.Count > 0 && off.Count == 0;
            if (telHeaderSet != null) telHeaderSet(cfgAll && env);
            bool was = telOn; telOn = on.Count > 0 && env;   // one version is enough for voice alerts
            if (voiceTelLine != null) {
                voiceTelDot.Background = telOn ? Ui.Good : Ui.Warn; voiceSwitch.Opacity = telOn ? 1 : 0.4; voiceTelBtn.Visibility = telOn ? Visibility.Collapsed : Visibility.Visible;
                voiceTelLine.Text = "Game telemetry: " + (!telOn ? "off" : off.Count == 0 ? "on" : "on for " + string.Join(", ", on.ToArray()) + ", off for " + string.Join(", ", off.ToArray()));
                if (was != telOn) VoiceApply(true);
            }
            if (telCfgDot == null) return;
            telCfgDot.Background = cfgAll ? Ui.Good : (on.Count > 0 ? Ui.Warn : Ui.Faint);
            telCfgLine.Text = "user.cfg: " + (on.Count + off.Count == 0 ? "no channels found" : (on.Count > 0 ? "on for " + string.Join(", ", on.ToArray()) : "off") + (on.Count > 0 && off.Count > 0 ? "  ·  off for " + string.Join(", ", off.ToArray()) : ""));
            telEnvDot.Background = env ? Ui.Good : Ui.Faint;
            telEnvLine.Text = "Windows setting (" + Telemetry.EnvVar + "): " + (env ? "on" : "off");
            if (telPassLine != null) {
                string pp = null;
                foreach (string ch in on) { try { pp = Telemetry.ReadPass(File.ReadAllText(Path.Combine(root, ch, "user.cfg"))); } catch { } if (pp != null) break; }
                telPassDot.Background = pp != null ? Ui.Good : Ui.Faint;
                telPassLine.Text = "Passphrase (Star Citizen 5.0): " + (pp ?? (on.Count > 0 ? "not set yet - it's added once the game is closed" : "set when you switch telemetry on"));
            }
            telSet(cfgAll && env);
        }
        bool telAuto;   // a new install still has to switch telemetry on (config `tel_auto`)
        void TelWrite(bool on, bool fromHeader) {
            telStatus.Foreground = Ui.Good; telStatus.Text = "";
            if (ScRunning()) {
                const string busy = "Close Star Citizen first - it only reads these settings when it starts.";
                telStatus.Foreground = Ui.Warn; telStatus.Text = busy; TelRefresh();
                if (fromHeader) ShowAlert("Game telemetry", busy);
                return;
            }
            if (telAuto) { telAuto = false; SaveConfig(); }   // tried once, or the player chose: never again by itself
            string root = scRoot.Text.Trim(); int n = 0; string err = null;
            foreach (string ch in TelChannels()) {
                try {
                    string p = Path.Combine(root, ch, "user.cfg");
                    string text = File.Exists(p) ? File.ReadAllText(p) : "";
                    text = Telemetry.SetCfg(text, on); if (on) text = Telemetry.SetTrig(Telemetry.SetPass(text, TelPass()));   // v181: 5.0 needs a passphrase
                    File.WriteAllText(p, text); n++;
                } catch (Exception ex) { err = ch + ": " + ex.Message; }
            }
            try { if (Seam.Headless) Seam.TelemetryEnv = on; else Telemetry.SetEnv(on); } catch (Exception ex) { err = "Windows setting: " + ex.Message; }
            TelRefresh();
            if (err != null) { telStatus.Foreground = Ui.DangerFg; telStatus.Text = "Couldn't change everything - " + err; }
            else Ui.Say(telStatus, "\uE73E Telemetry " + (on ? "on" : "off") + " for " + n + (n == 1 ? " channel" : " channels") + ". Now fully quit and restart the RSI Launcher.");
            if (fromHeader) ShowAlert("Game telemetry " + (on ? "on" : "off"), err != null ? "Couldn't change everything - " + err
                : "Done for " + n + (n == 1 ? " channel" : " channels") + ". Fully quit the RSI Launcher (from the tray too) and start it again so the game picks it up.");
        }

        Action<bool> hkDashSet, hkKbSet; Dropdown hkKbDrop;
        // one handler for both places the overlay hotkey can be changed, so the Dashboard card and this tab always agree
        void HotkeyChanged() {
            if (hkDashSet != null) hkDashSet(monHotkeyOn);
            if (hkKbSet != null) hkKbSet(monHotkeyOn);
            foreach (Dropdown d in new[] { monHotkeyDrop, hkKbDrop }) if (d != null) { d.SetItems(HotkeyChoices, HkLabel(monHotkey)); d.IsEnabled = monHotkeyOn; d.Opacity = monHotkeyOn ? 1.0 : 0.4; }
            ApplyHotkey(); SaveConfig();
            if (kbClash != null) KbClash();
        }
        // ---------- v102: give every player the Visor HUD toggle on Left Arrow, once per channel, before they play ----------
        // Runs at launch and every minute while the game is CLOSED (the game rewrites actionmaps.xml when it exits, so a
        // write while it runs would be lost). Only when that action has no keyboard key yet, and only once per channel
        // (`visor_auto` in config) - if the player later removes or changes it, StarMaster never puts it back.
        bool migrHotkeyRight; string visorAutoDone = "", doorsAutoDone = "", ahudAutoDone = "", mfdAutoDone = "";
        DispatcherTimer visorAutoTimer; int autoClosedTicks;
        void StartVisorAutoBind() {
            // v188: checked every 3 s (was once a minute, so a quick game restart was missed): runs ~6 s after the game
            // closes (it writes its own files on exit), and once a minute while it stays closed
            visorAutoTimer = new DispatcherTimer(DispatcherPriority.Background) { Interval = TimeSpan.FromSeconds(3) };
            visorAutoTimer.Tick += delegate {
                ScreenRetry();
                if (ScRunning()) { autoClosedTicks = 0; return; }
                autoClosedTicks++;
                if (autoClosedTicks == 2 || autoClosedTicks % 20 == 0) VisorAutoBind();
            };
            if (!Seam.Headless) visorAutoTimer.Start();
            Loaded += delegate { VisorAutoBind(); BbCollect(); };
        }
        void VisorAutoBind() {
            if (scRoot == null || ScRunning()) return;
            if (telAuto && TelChannels().Length > 0) TelWrite(true, false);   // v214: a new install starts with telemetry on, once the game is there
            TelPassMigrate();
            // Visor HUD -> Left Arrow (v102); skipped while StarMaster's own overlay hotkey is Left (it would swallow the key)
            string visor = visorAutoDone, doors = doorsAutoDone;
            if (!(monHotkeyOn && string.Equals(monHotkey, "Left", StringComparison.OrdinalIgnoreCase)))
                visor = AutoBindOnce(visor, new[] { new[] { Keybinds.VisorMap, Keybinds.VisorAction, Keybinds.VisorDefault } });
            // v120: Toggle all doors -> Insert (no default key in the game; Insert has no default bind anywhere), ships + ground vehicles
            if (!(monHotkeyOn && string.Equals(monHotkey, "Insert", StringComparison.OrdinalIgnoreCase)))
                doors = AutoBindOnce(doors, Keybinds.DoorsBinds);
            // v184: Toggle advanced HUD -> Delete (the second screen's Advanced HUD button)
            string ahud = ahudAutoDone, mfd = MfdProfileOnce(AutoBindOnce(mfdAutoDone, Keybinds.MfdBinds));   // v185: MFD keys
            if (!(monHotkeyOn && string.Equals(monHotkey, "Delete", StringComparison.OrdinalIgnoreCase)))
                ahud = AutoBindOnce(ahud, Keybinds.AdvHudBinds);
            // v121: store the new lists BEFORE saving (v120 saved first, so doors_auto stayed empty and a key the player
            // later cleared would have been bound again)
            if (visor != visorAutoDone || doors != doorsAutoDone || ahud != ahudAutoDone || mfd != mfdAutoDone) {
                visorAutoDone = visor; doorsAutoDone = doors; ahudAutoDone = ahud; mfdAutoDone = mfd; SaveConfig();
                if (kbPanel != null && kbPanel.Visibility == Visibility.Visible) { KbRefresh(); MfdRefresh(); }
            }
            System.Threading.ThreadPool.QueueUserWorkItem(delegate { BindLog.NoteAll(); });   // binds changed in the game's own menu join the change log
        }
        // gives each action its key in every channel's actionmaps.xml, ONCE per channel (done = "LIVE,HOTFIX"), and only
        // where the player has no keyboard key for it yet - a key they later change or clear is never overridden
        string AutoBindOnce(string doneList, string[][] binds) {
            try {
                string root = scRoot.Text.Trim(); bool changed = false;
                List<string> done = new List<string>(doneList.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries));
                foreach (string ch in BackupOps.DetectChannels(root)) {
                    if (done.Contains(ch)) continue;
                    string p = Path.Combine(root, ch, Keybinds.Rel);
                    if (!File.Exists(p)) continue;   // the game hasn't made this channel's keybinds file yet - try again later
                    lock (BindsServer.SaveLock) {   // the binding editor writes this file too
                    byte[] raw = File.ReadAllBytes(p);
                    bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                    string text = new UTF8Encoding(false).GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0)), was = text;
                    foreach (string[] b in binds) if (Keybinds.GetKb(text, b[0], b[1]) == null) text = Keybinds.SetKb(text, b[0], b[1], b[2]);
                    if (text != was) {
                        BindLog.Note(ch, BindLog.InGame); BindBackups.Add(p, BindBackups.Binds, ch);
                        File.WriteAllText(p, text, new UTF8Encoding(bom)); BindLog.Note(ch, BindLog.ByStarMaster);
                    }
                    }
                    done.Add(ch); changed = true;
                }
                if (changed) doneList = string.Join(",", done.ToArray());   // the caller stores + saves it
            } catch { }   // a locked or unreadable file just means: try again next minute
            return doneList;
        }

        // ---------- the second screen's MFD keys: in every version of the game and in the player's profile, so Save to game knows them ----------
        TextBlock mfdState, mfdSaid; Border mfdAdd;
        FrameworkElement MfdRow() {
            mfdState = new TextBlock { Foreground = Ui.Good, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center, HorizontalAlignment = HorizontalAlignment.Right };
            mfdAdd = Btn("Add the keys", Ui.Card2, Ui.Text, false, delegate { MfdAdd(); }); mfdAdd.Padding = new Thickness(14, 0, 14, 0); mfdAdd.HorizontalAlignment = HorizontalAlignment.Right; mfdAdd.VerticalAlignment = VerticalAlignment.Center;
            mfdSaid = new TextBlock { FontSize = Ui.FsDetail, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 6, 0, 0), Visibility = Visibility.Collapsed };
            Grid right = new Grid(); right.Children.Add(mfdState); right.Children.Add(mfdAdd); Grid.SetColumnSpan(right, 2);
            return BindRow("Second screen MFD keys", "StarMaster presses these for the Cockpit MFD buttons: Right Ctrl + F5 to F8, and Right Ctrl + Numpad 1 to 8.", right, null, mfdSaid);
        }
        // every place the keys belong: { name, path }
        List<string[]> MfdPlaces() {
            List<string[]> l = new List<string[]>(); string root = scRoot.Text.Trim();
            foreach (string ch in BackupOps.DetectChannels(root)) { string p = Path.Combine(root, ch, Keybinds.Rel); if (File.Exists(p)) l.Add(new[] { ch, p }); }
            string mine = BindsServer.ProfilePath(); if (mine != null && File.Exists(mine)) l.Add(new[] { null, mine });
            return l;
        }
        void MfdRefresh() {
            string gone = ""; int places = 0;
            try {
                foreach (string[] p in MfdPlaces()) { places++; int n = Keybinds.Missing(File.ReadAllText(p[1]), Keybinds.MfdBinds).Count; if (n > 0) gone += (gone.Length > 0 ? ", " : "") + n + " in " + (p[0] ?? "your profile"); }
            } catch (Exception ex) { mfdState.Visibility = mfdAdd.Visibility = Visibility.Collapsed; KbSay(mfdSaid, "Can't read the keybinds: " + ex.Message, Ui.Warn); return; }
            mfdAdd.Visibility = gone.Length > 0 ? Visibility.Visible : Visibility.Collapsed; mfdState.Visibility = gone.Length > 0 || places == 0 ? Visibility.Collapsed : Visibility.Visible;
            mfdState.Text = "\uE73E All set";
            KbSay(mfdSaid, places == 0 ? "No keybinds file yet - start the game once." : gone.Length > 0 ? "Missing: " + gone + "." : "", gone.Length > 0 && screenOn ? Ui.Warn : Ui.Faint);
        }
        void MfdAdd() {
            if (ScRunning()) { KbSay(mfdSaid, "Close Star Citizen first - it rewrites its keybinds when it exits, so a change made now would be lost.", Ui.Warn); return; }
            int left = 0; string why = null;
            try { foreach (string[] p in MfdPlaces()) { int n; string w = MfdPut(p[0], p[1], out n); left = Math.Max(left, n); why = why ?? w; } } catch (Exception ex) { why = ex.Message; }
            MfdRefresh();
            if (why != null) KbSay(mfdSaid, "Couldn't add them all: " + why, Ui.DangerFg);
            else if (left > 0) KbSay(mfdSaid, left + (left == 1 ? " is" : " are") + " still missing: you use " + (left == 1 ? "that key" : "those keys") + " for something else. Give " + (left == 1 ? "it another key" : "them other keys") + " in the editor.", Ui.Warn);
            else KbSay(mfdSaid, "\uE73E Added. Your old binds are backed up.", Ui.Good);
        }
        // channel null = the profile. Returns what went wrong; the old file is backed up first
        string MfdPut(string channel, string path, out int left) {
            lock (BindsServer.SaveLock) {   // the binding editor writes these files too
                if (channel == null) {
                    string mine = BindsServer.ReadFile(path), live = null; left = 0; if (mine == null) return "your profile can't be read";
                    foreach (string[] p in MfdPlaces()) if (p[0] != null && (live == null || p[0] == "LIVE")) live = File.ReadAllText(p[1]);
                    string now = Keybinds.AddMissing(mine, Keybinds.MfdBinds, live, out left);
                    return now == mine ? null : BindsServer.SaveProfile(now);
                }
                byte[] raw = File.ReadAllBytes(path); bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                string was = new UTF8Encoding(false).GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0)), text = Keybinds.AddMissing(was, Keybinds.MfdBinds, null, out left);
                if (text == was) return null;
                BindLog.Note(channel, BindLog.InGame); BindBackups.Add(path, BindBackups.Binds, channel);
                File.WriteAllText(path, text, new UTF8Encoding(bom)); BindLog.Note(channel, BindLog.ByStarMaster); return null;
            }
        }
        // once, like the keys in the game: a key the player later takes out of the profile stays out
        string MfdProfileOnce(string doneList) {
            try {
                if (("," + doneList + ",").Contains(",PROFILE,")) return doneList;
                string p = BindsServer.ProfilePath(); int left; if (p == null || !File.Exists(p) || MfdPut(null, p, out left) != null) return doneList;
                return doneList.Length > 0 ? doneList + ",PROFILE" : "PROFILE";
            } catch { return doneList; }   // try again next minute
        }

        string KbPath() { try { return Path.Combine(scRoot.Text.Trim(), gsChannel.Value, Keybinds.Rel); } catch { return null; } }
        // The row always shows what the game's file says: switch on = the action has a key
        void KbRefresh() {
            string p = KbPath(), problem = ""; kbFound = null;
            if (p == null || !File.Exists(p)) problem = "No keybinds file for " + gsChannel.Value + " yet - start the game once.";
            else try { kbFound = Keybinds.GetKb(File.ReadAllText(p), Keybinds.VisorMap, Keybinds.VisorAction); } catch (Exception ex) { problem = "Can't read the keybinds file: " + ex.Message; }
            KbSay(kbCurrent, problem, Ui.Warn);
            if (kbFound != null) kbPick = kbFound;
            List<string> names = new List<string>(Keybinds.Labels); string now = Keybinds.Label(kbPick);
            if (!names.Contains(now)) names.Add(now);   // bound in the game to a key that isn't in our list
            if (kbKey.Value != now) kbKey.SetItems(names.ToArray(), now);
            bool on = kbFound != null; kbSet(on); kbKey.IsEnabled = on; kbKey.Opacity = on ? 1.0 : 0.4;
            KbClash();
        }
        // StarMaster's own overlay hotkey grabs its key system-wide, so the game would never see the same key
        void KbClash() {
            string k = kbPick;
            string[] sc = { "right", "left", "up", "down", "insert", "delete", "home", "end", "pgup", "pgdn" };
            string[] ov = { "Right", "Left", "Up", "Down", "Insert", "Delete", "Home", "End", "PageUp", "PageDown" };
            int i = Array.IndexOf(sc, k);
            bool clash = kbFound != null && monHotkeyOn && i >= 0 && string.Equals(ov[i], monHotkey, StringComparison.OrdinalIgnoreCase);
            KbSay(kbClash, clash ? "The stats overlay uses " + Keybinds.Label(k) + " too, and takes the key before the game sees it. Pick another key for one of them." : "", Ui.Warn);
        }
        void KbWrite(string key) {
            KbSay(kbStatus, "", Ui.Good);
            if (ScRunning()) { KbRefresh(); KbSay(kbStatus, "Close Star Citizen first - it rewrites its keybinds when it exits, so a change made now would be lost.", Ui.Warn); return; }
            string p = KbPath();
            if (p == null || !File.Exists(p)) { KbRefresh(); return; }   // the row says why
            try {
                lock (BindsServer.SaveLock) {   // the binding editor writes this file too
                byte[] raw = File.ReadAllBytes(p);
                bool bom = raw.Length >= 3 && raw[0] == 0xEF && raw[1] == 0xBB && raw[2] == 0xBF;
                string text = new UTF8Encoding(false).GetString(raw, bom ? 3 : 0, raw.Length - (bom ? 3 : 0));
                BindLog.Note(gsChannel.Value, BindLog.InGame); BindBackups.Add(p, BindBackups.Binds, gsChannel.Value);
                File.WriteAllText(p, Keybinds.SetKb(text, Keybinds.VisorMap, Keybinds.VisorAction, key), new UTF8Encoding(bom)); BindLog.Note(gsChannel.Value, BindLog.ByStarMaster);
                }
                KbRefresh();
                KbSay(kbStatus, (key != null ? "\uE73E Set to " + Keybinds.Label(key) : "\uE73E Key removed") + " in " + gsChannel.Value, Ui.Good);
            } catch (Exception ex) { KbRefresh(); KbSay(kbStatus, "Couldn't save: " + ex.Message, Ui.DangerFg); }
        }

        Border SubTab(string name) {
            StackPanel r = new StackPanel { Orientation = Orientation.Horizontal, VerticalAlignment = VerticalAlignment.Center };
            r.Children.Add(new TextBlock { Text = name, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center });
            TextBlock badge = new TextBlock { Foreground = Ui.Ink, FontSize = Ui.FsNote, FontWeight = FontWeights.Bold, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            Border bw = new Border { MinWidth = 18, Height = 18, CornerRadius = new CornerRadius(9), Background = Ui.Accent, Padding = new Thickness(5, 0, 5, 0), Margin = new Thickness(8, 0, 0, 0), Child = badge, Visibility = Visibility.Collapsed };
            r.Children.Add(bw);
            Border b = new Border { Padding = new Thickness(16, 0, 16, 0), Margin = new Thickness(0, 0, 2, 0), CornerRadius = new CornerRadius(9), Cursor = Cursors.Hand, Child = r };
            Ui.Keyboard(b);
            b.MouseLeftButtonUp += delegate { SelectTab(name); };
            gsSubBtn[name] = b; gsSubBadge[name] = badge;
            return b;
        }
        void SelectTab(string name) {
            gsTab = name;
            foreach (KeyValuePair<string, Border> kv in gsSubBtn) {
                bool on = kv.Key == name; Border b = kv.Value; TextBlock t = (TextBlock)((StackPanel)b.Child).Children[0];
                b.Background = on ? (Brush)Ui.AccentGrad() : Brushes.Transparent;   // #219: the gradient marks the tab on show
                t.Foreground = on ? Ui.Ink : Ui.Dim; t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal;
            }
            foreach (KeyValuePair<string, FrameworkElement> kv in gsPanels) kv.Value.Visibility = kv.Key == name ? Visibility.Visible : Visibility.Collapsed;
        }

        FrameworkElement TabPanel(string tab) {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(22, 18, 22, 18) };
            StackPanel outer = new StackPanel();
            if (tab == "Quality") outer.Children.Add(PresetRow());
            Grid cols = new Grid();
            cols.ColumnDefinitions.Add(new ColumnDefinition()); cols.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(24) }); cols.ColumnDefinitions.Add(new ColumnDefinition());
            // groups in catalog order: first group -> left column, the rest -> right column (Display: all on the left; one group: the full width)
            List<string> groups = new List<string>();
            foreach (GsSetting s in GameSettings.Catalog()) if (s.Tab == tab && !groups.Contains(s.Group)) groups.Add(s.Group);
            StackPanel left = new StackPanel(), right = new StackPanel(); Grid.SetColumn(right, 2); if (tab == "Display" || groups.Count == 1) Grid.SetColumnSpan(left, 3);
            for (int gi = 0; gi < groups.Count; gi++) {
                StackPanel col = gi == 0 || tab == "Display" ? left : right;
                col.Children.Add(new TextBlock { Text = groups[gi].ToUpper(), Foreground = Ui.Faint, FontSize = Ui.FsNote, FontWeight = FontWeights.SemiBold, Margin = new Thickness(0, col.Children.Count > 0 ? 16 : 0, 0, 8) });
                foreach (GsSetting s in GameSettings.Catalog()) if (s.Tab == tab && s.Group == groups[gi]) col.Children.Add(SettingRow(s));
            }
            cols.Children.Add(left); cols.Children.Add(right);
            outer.Children.Add(cols);
            card.Child = outer; card.VerticalAlignment = VerticalAlignment.Stretch;
            return card;
        }
        TextBlock Note(string t) { return new TextBlock { Text = t, Foreground = Ui.Faint, FontSize = Ui.FsNote, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 18, 0, 0) }; }

        UIElement PresetRow() {
            Grid g = new Grid { Margin = new Thickness(0, 0, 0, 18) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(150) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            g.Children.Add(new TextBlock { Text = "Preset", Foreground = Ui.Text, FontSize = Ui.FsDetail, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            StackPanel r = new StackPanel { Orientation = Orientation.Horizontal }; Grid.SetColumn(r, 1);
            List<Border> opts = new List<Border>();
            string[] names = { "Low", "Medium", "High", "Very High", "Ultra", "Custom" };
            Border seg = SegShell(names.Length); Panel sp = (Panel)seg.Child;
            for (int i = 0; i < names.Length; i++) {
                int lvl = i < 5 ? i + 1 : 0;
                Border o = SegOpt(names[i]);
                // a preset caps each setting at the highest level the game offers for it (Shader Quality tops out at Very High)
                if (lvl > 0) Ui.Keyboard(o);
                if (lvl > 0) o.MouseLeftButtonUp += delegate {
                    foreach (GsSetting s in GameSettings.Catalog()) if (s.Quality) gsCur[s.Key] = GameSettings.PresetValue(s, lvl);
                    gsCur["SysSpec"] = lvl.ToString(); GsRender();
                };
                else o.Cursor = Cursors.Arrow;
                opts.Add(o); sp.Children.Add(o);
            }
            gsRefresh.Add(delegate {
                int match = 0;
                for (int lvl = 1; lvl <= 5 && match == 0; lvl++) {
                    bool all = true;
                    foreach (GsSetting s in GameSettings.Catalog()) if (s.Quality && Cur(s.Key) != GameSettings.PresetValue(s, lvl)) { all = false; break; }
                    if (all) match = lvl;
                }
                for (int i = 0; i < opts.Count; i++) SetSeg(opts[i], match > 0 ? i == match - 1 : i == 5);
            });
            r.Children.Add(seg);
            r.Children.Add(new TextBlock { Text = "Sets every row below.", Foreground = Ui.Faint, FontSize = Ui.FsNote, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(14, 0, 0, 0) });
            g.Children.Add(r);
            return g;
        }

        // ---------- one setting row ----------
        UIElement SettingRow(GsSetting s) {
            Grid g = new Grid { MinHeight = 40, Margin = new Thickness(0, 0, 0, 4) };
            g.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(160) }); g.ColumnDefinitions.Add(new ColumnDefinition());
            if (s.OnlyIfKey != null)   // e.g. the DLSS model only exists while DLSS is the technique (the game hides it too)
                gsRefresh.Add(delegate { g.Visibility = Cur(s.OnlyIfKey) == s.OnlyIfValue ? Visibility.Visible : Visibility.Collapsed; });
            StackPanel lbl = new StackPanel { VerticalAlignment = VerticalAlignment.Center };
            TextBlock name = new TextBlock { Text = s.Label, Foreground = Ui.Dim, FontSize = Ui.FsDetail };
            lbl.Children.Add(name);
            TextBlock under = new TextBlock { Text = s.Kind == GsKind.Resolution ? "Width × Height" : s.Key.Replace("_", "_\u200B"), Foreground = Ui.Faint, FontSize = Ui.FsNote, FontFamily = Ui.Mono, TextWrapping = TextWrapping.Wrap }; lbl.Children.Add(under);   // #219: a long key breaks after its _
            if (s.Key == Renderer.Key) gsRefresh.Add(delegate {   // no file yet for this version of the game: nothing to change
                bool has = gsRendPath != null; g.IsEnabled = has; g.Opacity = has ? 1 : 0.4; under.Text = has ? s.Key.Replace("_", "_\u200B") : "Start " + gsChannel.Value + " once to set this";
            });
            gsLabels[s.Key] = name;
            g.Children.Add(lbl);
            FrameworkElement ctl = Control(s); ctl.VerticalAlignment = VerticalAlignment.Center; ctl.HorizontalAlignment = ctl.Uid == "switch" ? HorizontalAlignment.Right : HorizontalAlignment.Left;   // #219: a switch sits at the right edge
            Grid.SetColumn(ctl, 1); g.Children.Add(ctl);
            return g;
        }
        FrameworkElement Control(GsSetting s) {
            if (s.Kind == GsKind.Seg) {
                Border seg = SegShell(s.Values.Length); Panel sp = (Panel)seg.Child; List<Border> opts = new List<Border>();
                for (int i = 0; i < s.Values.Length; i++) {
                    string v = s.Values[i];
                    Border o = SegOpt(s.Labels[i]);
                    if (v == null) {   // a level the game doesn't offer for this setting: keep the slot, struck through, not clickable
                        TextBlock t = (TextBlock)o.Child; t.TextDecorations = TextDecorations.Strikethrough; t.Foreground = Ui.Faint; o.Opacity = 0.4; o.Cursor = Cursors.Arrow;
                        o.ToolTip = "The game has no " + s.Labels[i] + " option for " + s.Label;
                    } else {
                        o.ToolTip = s.Default == v ? "game default (no line in the file)" : "value " + v;
                        Ui.Keyboard(o);
                        o.MouseLeftButtonUp += delegate { gsCur[s.Key] = v; GsRender(); };
                    }
                    opts.Add(o); sp.Children.Add(o);
                }
                gsRefresh.Add(delegate { string c = Cur(s.Key); for (int i = 0; i < opts.Count; i++) if (s.Values[i] != null) SetSeg(opts[i], s.Values[i] == c); });
                return seg;
            }
            if (s.Kind == GsKind.Toggle) {
                Action<bool> set;
                Border t = Toggle(Cur(s.Key) == "1", delegate (bool v) { gsCur[s.Key] = v ? "1" : "0"; GsRender(); }, out set);
                gsRefresh.Add(delegate { set(Cur(s.Key) == "1"); });
                return t;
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
            // slider (and FOV): MonSlider is 0-100; map it onto the SHOWN Min..Max in Step increments
            StackPanel row = new StackPanel { Orientation = Orientation.Horizontal };
            TextBlock val = new TextBlock { Foreground = Ui.Text, FontSize = Ui.FsDetail, FontFamily = Ui.Mono, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(12, 0, 0, 0), MinWidth = 56 };
            MonSlider sl = null;
            sl = new MonSlider(0, 1, delegate (int pct) {
                double shown = s.Min + (s.Max - s.Min) * pct / 100.0; shown = Math.Round(shown / s.Step) * s.Step;
                double stored = s.Kind == GsKind.Fov ? GameSettings.FovVertical(shown, Aspect()) : shown / s.Scale;
                gsCur[s.Key] = GameSettings.Num(stored); GsRender();
            });
            sl.VerticalAlignment = VerticalAlignment.Center;
            sl.KeyStep = Math.Max(1, (int)Math.Ceiling(100 * s.Step / (s.Max - s.Min)));   // #252: an arrow press is one shown step (FOV: 4 % = one degree)
            gsRefresh.Add(delegate {
                string c = Cur(s.Key);
                if (c.Length == 0) { sl.SetVal(50); val.Text = "default"; return; }   // not in the file and no known default
                double stored = GameSettings.ParseNum(c, 0);
                double shown = s.Kind == GsKind.Fov ? GameSettings.FovHorizontal(stored, Aspect()) : stored * s.Scale;
                sl.SetVal((int)Math.Round((shown - s.Min) / (s.Max - s.Min) * 100));
                val.Text = Math.Round(shown).ToString(System.Globalization.CultureInfo.InvariantCulture) + s.Unit;
            });
            row.Children.Add(sl); row.Children.Add(val);
            return row;
        }
        // the game shows FOV horizontally for the window's shape: Width / Height from the file (16:9 if unknown)
        double Aspect() {
            double w = GameSettings.ParseNum(Cur("Width"), 0), h = GameSettings.ParseNum(Cur("Height"), 0);
            return w > 0 && h > 0 ? w / h : 16.0 / 9;
        }
        // equal-width options (UniformGrid), sized to the longest label so every row lines up
        Border SegShell(int n) {
            return new Border { Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(8), Padding = new Thickness(2),
                MaxWidth = n >= 5 ? n * 96 + 6 : double.PositiveInfinity, HorizontalAlignment = HorizontalAlignment.Left, Child = new SegPanel() };
        }
        Border SegOpt(string text) {
            Border b = new Border { Padding = new Thickness(2, 5, 2, 5), CornerRadius = new CornerRadius(6), Cursor = Cursors.Hand,   // #219: room for 13 px names
                Child = new TextBlock { Text = text, FontSize = Ui.FsDetail, Foreground = Ui.Dim, HorizontalAlignment = HorizontalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis } };
            return b;
        }
        void SetSeg(Border b, bool on) { b.Background = on ? (Brush)Ui.AccentGrad() : Brushes.Transparent; TextBlock t = (TextBlock)b.Child; t.Foreground = on ? Ui.Ink : Ui.Dim;   // #219: the choice in the gradient
            t.FontWeight = on ? FontWeights.SemiBold : FontWeights.Normal; }
        string Cur(string k) { string v; return gsCur.TryGetValue(k, out v) ? v : ""; }
        string Orig(string k) { string v; return gsOrig.TryGetValue(k, out v) ? v : ""; }

        // ---------- side panel ----------
        UIElement ProfileCard() {
            Border card = new Border { CornerRadius = new CornerRadius(15), Background = Ui.Card, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), Padding = new Thickness(18, 16, 18, 16), Margin = new Thickness(0, 0, 0, 14) };
            StackPanel s = new StackPanel();
            DockPanel top = new DockPanel { LastChildFill = false, Margin = new Thickness(0, 0, 0, 12) };
            top.Children.Add(new TextBlock { Text = "Profile", Foreground = Ui.Text, FontSize = Ui.FsBody, FontWeight = FontWeights.SemiBold, VerticalAlignment = VerticalAlignment.Center });
            string[] chans = BackupOps.DetectChannels(scRoot != null ? scRoot.Text.Trim() : ""); if (chans.Length == 0) chans = new string[] { "LIVE", "HOTFIX" };
            gsChannel = new Dropdown(chans, Pick(chans, "LIVE"), 100);
            gsChannel.OnChange = delegate (string v) {
                bool had = GsChangeCount() > 0; GsLoad();   // switching channel loads that channel's file
                if (kbPanel != null && kbPanel.Visibility == Visibility.Visible) KbRefresh();
                if (had) { gsToast.Foreground = Ui.Warn; gsToast.Text = "Unsaved changes were discarded when switching to " + v + "."; }
            };
            DockPanel.SetDock(gsChannel, Dock.Right); top.Children.Add(gsChannel);
            s.Children.Add(top);
            s.Children.Add(StatusLine(out gsGameDot, out gsGameLine));
            s.Children.Add(StatusLine(out gsFileDot, out gsFileLine));
            Border d3; s.Children.Add(StatusLine(out d3, out gsStampLine)); d3.Background = Ui.Faint;
            card.Child = s; return card;
        }
        // #219: a status line in a half-width card wraps instead of running past its edge
        static void Wrap420(TextBlock t) { t.MaxWidth = 420; t.TextWrapping = TextWrapping.Wrap; t.TextTrimming = TextTrimming.None; }
        UIElement StatusLine(out Border dot, out TextBlock txt) {
            StackPanel r = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 7) };
            dot = new Border { Width = 8, Height = 8, CornerRadius = new CornerRadius(4), Background = Ui.Good, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 9, 0) };
            txt = new TextBlock { Foreground = Ui.Dim, FontSize = Ui.FsDetail, VerticalAlignment = VerticalAlignment.Center, TextTrimming = TextTrimming.CharacterEllipsis, MaxWidth = 270 };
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
            h.Inlines.Add(new Run("Will be written") { Foreground = Ui.Text, FontSize = Ui.FsBody, FontWeight = FontWeights.SemiBold });
            gsCount = new TextBlock(); h.Inlines.Add(new Run("   ")); h.Inlines.Add(new InlineUIContainer(gsCount));
            gsCount.Foreground = Ui.Faint; gsCount.FontSize = Ui.FsNote;
            g.Children.Add(h);
            gsDiff = new StackPanel();
            Border box = new Border { Background = Ui.Inset, BorderBrush = Ui.Line, BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Padding = new Thickness(12, 10, 12, 10), ClipToBounds = true, Child = gsDiff };
            Grid.SetRow(box, 1); g.Children.Add(box);
            StackPanel btns = new StackPanel { Orientation = Orientation.Horizontal, HorizontalAlignment = HorizontalAlignment.Right, Margin = new Thickness(0, 12, 0, 0) };
            gsRevert = Btn("Revert", Ui.Card2, Ui.Text, false, delegate { if (GsChangeCount() > 0) GsLoad(); });   // reload: also picks up anything the game saved meanwhile
            gsRevert.Padding = new Thickness(18, 0, 18, 0); btns.Children.Add(gsRevert); btns.Children.Add(Sp(10));
            gsSave = Btn("Save", Ui.AccentGrad(), Ui.Ink, true, delegate { GsSaveClick(); });
            gsSave.Padding = new Thickness(22, 0, 22, 0); btns.Children.Add(gsSave);
            Grid.SetRow(btns, 2); g.Children.Add(btns);
            gsToast = new TextBlock { Foreground = Ui.Good, FontSize = Ui.FsNote, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 10, 0, 0) };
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
            gsToast.Text = ""; gsWarned = false;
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
            gsRendPath = null;
            try {
                string rp = Renderer.FileOf(Path.Combine(root, chan)), rv = null;
                if (rp != null) { gsRendStamp = File.GetLastWriteTime(rp); rv = Renderer.Get(File.ReadAllText(rp)); }
                if (rv != null) { gsRendPath = rp; gsOrig[Renderer.Key] = rv; }
            } catch { }
            // the game leaves a setting out of the file when it's at its default - show that default
            foreach (GsSetting s in GameSettings.Catalog()) if (s.Default != null && !gsOrig.ContainsKey(s.Key)) gsOrig[s.Key] = s.Default;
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
                // live: the game saves this file when you back out of its options menu, so follow it while it runs too
                bool rewritten = File.Exists(want) && File.GetLastWriteTime(want) != gsStamp;
                string rp = Renderer.FileOf(Path.Combine(scRoot.Text.Trim(), gsChannel.Value));
                if (rp != null && (gsRendPath == null ? File.GetLastWriteTime(rp) != gsRendStamp : rp != gsRendPath || File.GetLastWriteTime(rp) != gsRendStamp)) rewritten = true;
                if (moved || rewritten) {
                    if (GsChangeCount() == 0) GsLoad();
                    else if (rewritten && !gsWarned) { gsWarned = true; gsToast.Foreground = Ui.Warn; gsToast.Text = "The game changed these settings. Revert to see its values (your edits are kept until then)."; }
                }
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
                gsDiff.Children.Add(new TextBlock { Text = "Change a setting to see exactly what StarMaster will write. Everything else in the file stays as it is.", Foreground = Ui.Faint, FontSize = Ui.FsDetail, TextWrapping = TextWrapping.Wrap });
            const int Max = 16;
            for (int i = 0; i < keys.Count && i < Max; i++) {
                string k = keys[i];
                TextBlock t = new TextBlock { FontFamily = Ui.Mono, FontSize = Ui.FsNote, Margin = new Thickness(0, 0, 0, 5), TextTrimming = TextTrimming.CharacterEllipsis };
                GsSetting st = GameSettings.Find(k);
                t.Inlines.Add(new Run((st != null ? st.Label : k) + "  ") { Foreground = Ui.Dim });
                t.Inlines.Add(new Run(Shown(k, Orig(k))) { Foreground = Ui.Crit, TextDecorations = TextDecorations.Strikethrough });
                t.Inlines.Add(new Run("  →  ") { Foreground = Ui.Faint });
                t.Inlines.Add(new Run(Shown(k, Cur(k))) { Foreground = Ui.Good });
                t.ToolTip = k + ": " + (Orig(k).Length > 0 ? Orig(k) : "(none)") + " -> " + (st != null && st.Default == Cur(k) ? "line removed (game default)" : Cur(k));
                gsDiff.Children.Add(t);
            }
            if (keys.Count > Max) gsDiff.Children.Add(new TextBlock { Text = "+ " + (keys.Count - Max) + " more, all saved together", Foreground = Ui.Faint, FontSize = Ui.FsNote });
            GsButtons();
        }

        // a stored value the way the game's menu shows it (label / horizontal FOV / 0-100)
        string Shown(string key, string v) {
            if (v == null || v.Length == 0) return "(none)";
            GsSetting s = GameSettings.Find(key);
            if (s == null) return v;
            if (s.Kind == GsKind.Seg) { int i = GameSettings.IndexOf(s, v); return i >= 0 ? s.Labels[i] : "value " + v; }
            if (s.Kind == GsKind.Toggle) return v == "1" ? "Yes" : "No";
            if (s.Kind == GsKind.Fov) return Math.Round(GameSettings.FovHorizontal(GameSettings.ParseNum(v, 0), Aspect())).ToString() + "°";
            if (s.Kind == GsKind.Slider) return Math.Round(GameSettings.ParseNum(v, 0) * s.Scale).ToString();
            return v;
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
                string rend = keys.Remove(Renderer.Key) ? Cur(Renderer.Key) : null, json = null, chan = gsChannel.Value, failed = null;
                if (rend != null) { json = Renderer.Set(File.ReadAllText(gsRendPath), rend); if (Renderer.Get(json) != rend) throw new IOException("the renderer is no longer in GraphicsSettings.json"); }
                foreach (string k in keys) { GsSetting st = GameSettings.Find(k); ch[k] = st != null && st.Default != null && st.Default == Cur(k) ? null : Cur(k); }   // a default is stored the game's way: no line
                text = GameSettings.Apply(text, ch);
                // every backup first, then the settings, then the renderer: whatever goes wrong, nothing is written that isn't backed up
                string bak = keys.Count > 0 ? BindBackups.Add(gsPath, BindBackups.Settings, chan) : null, rbak = rend != null ? BindBackups.Add(gsRendPath, BindBackups.Render, chan) : null;
                if (bak != null) File.WriteAllText(gsPath, text, new UTF8Encoding(bom));
                if (rend != null) try { File.WriteAllText(gsRendPath, json, new UTF8Encoding(false)); } catch (Exception ex) { if (bak == null) throw; failed = ex.Message; }
                GsLoad();
                int count = keys.Count + (rend != null && failed == null ? 1 : 0); string saved = "Saved " + count + (count == 1 ? " setting" : " settings") + " to " + chan;
                if (failed != null) { gsCur[Renderer.Key] = rend; GsRender(); gsToast.Foreground = Ui.DangerFg; gsToast.Text = saved + ", but not the renderer: " + failed; return; }
                gsToast.Foreground = Ui.Good;
                Ui.Say(gsToast, "\uE73E " + saved + ". " + (bak != null && rbak != null ? "Backups: " + Path.GetFileName(bak) + ", " + Path.GetFileName(rbak) : "Backup: " + Path.GetFileName(bak ?? rbak)));
            } catch (Exception ex) {
                gsToast.Foreground = Ui.DangerFg; gsToast.Text = "Couldn't save: " + ex.Message;
            }
        }
    }
}
