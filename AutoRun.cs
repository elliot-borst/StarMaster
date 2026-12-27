// Auto run: tap W three times and StarMaster holds W; three more taps, or S, let go of it.
using System;
using System.Threading;

namespace StarMaster {
    // Key() is called by the keyboard hook for every real key press (never for keys StarMaster sends) and must return at once:
    // Windows waits for it. Everything slower (which window is in front, sending the key) happens in Settle, on a worker.
    static class AutoRun {
        public const int W = 0x57, S = 0x53;
        public const int TapMs = 300, GapMs = 450;   // a tap is at most this long; the next one starts at most this much later
        internal static volatile bool On, Always, Holding;   // On: the switch. Always: not only while Star Citizen is in front
        internal static Func<bool> InGame = Native.GameInFront;
        internal static Action<bool> Send = delegate (bool down) { Native.Hold((byte)W, down); };
        internal static Action Changed = delegate { };
        internal static Action<Action> Later = delegate (Action a) { ThreadPool.QueueUserWorkItem(delegate { Thread.Sleep(10); a(); }); };   // after the player's own key-up has reached the game
        static readonly object gate = new object(), sending = new object();   // sending is never taken by the hook, so the hook can't wait for a key we send
        static bool down, sent, watching, owed;   // owed: W was let go while another window was in front, see Watch
        static int taps, downAt;

        // plain: no Alt or Windows key held (Shift and Ctrl are sprint and crouch, so they are fine)
        public static void Key(int vk, bool isDown, bool plain, int now) {
            if (!On || (vk != W && vk != S)) return;
            lock (gate) {
                if (vk == S) { if (!isDown || !Holding) return; Holding = false; taps = 0; }
                else if (isDown) {
                    if (down) return;   // Windows repeats a held key
                    taps = !plain ? 0 : taps > 0 && unchecked(now - downAt) <= GapMs ? taps + 1 : 1;
                    down = true; downAt = now; return;
                } else {
                    down = false;
                    if (unchecked(now - downAt) > TapMs) taps = 0;
                    if (taps == 3) { taps = 0; Holding = !Holding; }
                    else if (!Holding) return;   // while running, every real key-up stops the character: hold W again
                }
            }
            Later(Settle);
        }
        public static void Set(bool on) { lock (gate) { On = on; down = false; taps = 0; if (!on) Holding = owed = false; } Settle(); }
        public static void Stop() { lock (gate) { Holding = false; taps = 0; } Settle(); }
        // makes the key match Holding
        internal static void Settle() {
            bool ok = !Holding || Always || InGame(), watch = false;
            lock (sending) {
                bool hold, up;
                lock (gate) {
                    if (!ok) Holding = false;
                    hold = Holding; up = !hold && sent && !down; sent = hold; if (hold) owed = false;   // the player is pressing W: their own key-up ends it
                    if (hold && !watching) watching = watch = true;
                }
                if (hold) Send(true); else if (up) Send(false);
            }
            Changed();
            if (watch && !Seam.Headless) ThreadPool.QueueUserWorkItem(delegate { while (Watch()) Thread.Sleep(Holding ? 100 : 500); });
        }
        // Lets go as soon as another window is in front. Windows drops keys sent during an admin prompt or the lock screen, so W is
        // let go once more when the game is back. False = nothing left to watch
        internal static bool Watch() {
            bool game = Always || InGame();
            if (Holding && !game) { Stop(); lock (gate) if (On && !Holding) owed = true; }
            else if (owed && game) lock (sending) {
                bool up; lock (gate) { up = owed && !Holding && !down; owed = false; }
                if (up) Send(false);
            }
            lock (gate) { if (!Holding && !owed) watching = false; return Holding || owed; }
        }
    }
}
