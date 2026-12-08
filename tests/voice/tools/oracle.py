"""Regenerate: python oracle.py <sc-betty checkout> ../flight.jsonl.gz > ../flight.expected.txt  (likewise sample_flight, radar_glitch)
Run a recording through SC Betty's own engine (real settings, ship list, weapon names) and print every alert change
and every sound call, in the format StarMaster's C# port prints. argv: betty repo, recording."""
import sys, json, gzip, math
sys.path.insert(0, sys.argv[1])
from betty import config
from betty.state import GameState
from betty.engine import Engine
from betty.ships import ShipClasses, load_ship_db
def make_state(settings, field_map):
    return GameState(field_map, stale_after_s=settings["connection"]["stale_after_seconds"],
                     missing_after_s=settings["engine"]["missing_field_after_seconds"], schema=None,
                     spike_filter=settings.get("spike_filter"), wing_guns=config.load_ship_classes().get("wing_guns", {}),
                     weapon_names=config.load_weapon_names())
def make_engine(settings, player):
    return Engine(settings, player, ShipClasses(config.load_ship_classes(), settings["ship_classes"], load_ship_db(config.ship_db_path())))
from betty.sound import BasePlayer
from betty.replay import read_frames
LOG = []
class P(BasePlayer):
    def play_once(self, name, filename, now):
        if name in self.mutes: return
        LOG.append("play %s %s" % (name, "+".join(filename) if isinstance(filename, (list, tuple)) else filename))
        self.voice_name, self.voice_until = name, now + 1.0
    def loop(self, name, filename, now): LOG.append("loop " + name); self.loop_name = name
    def stop_loop(self): LOG.append("stop %s" % self.loop_name); self.loop_name = None
    def stop(self): LOG.append("stop %s" % self.loop_name); self.loop_name = self.voice_name = None
st = config.load_settings()
state = make_state(st, config.load_field_map())
engine = make_engine(st, P())
start = None
def on_change(name, on, approx, t):
    ms = int(math.floor((t - start) * 1000 + 0.5))   # whole ms, the same IEEE steps in C# (no decimal rounding rules involved)
    LOG.append("%s %d.%03d %s%s" % ("ON " if on else "off", ms // 1000, ms % 1000, name, " approx" if approx and on else ""))
engine.on_change = on_change
frames = []
for line in (gzip.open(sys.argv[2], "rt", encoding="utf-8") if sys.argv[2].endswith(".gz") else open(sys.argv[2], encoding="utf-8")):
    line = line.strip()
    if not line: continue
    rec = json.loads(line)
    if "_meta" in rec or "t" not in rec: continue
    t = rec["tk"] / 1024 if "tk" in rec else rec["t"]
    rec.pop("t"); rec.pop("tk", None)
    frames.append((t, rec))
last_t = None; tick_hz = 20
for t, frame in frames:
    if start is None: start = t
    if last_t is not None:
        step = 1.0 / tick_hz; tt = last_t + step
        while tt < t:
            state.tick(tt); engine.tick(state, tt); tt += step
    state.update(frame, t); engine.tick(state, t); last_t = t
for i in range(1, 4 * tick_hz):
    tt = last_t + i / tick_hz; state.tick(tt); engine.tick(state, tt)
engine.player.stop()
print("\n".join(LOG))
