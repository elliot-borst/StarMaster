# Voice Alerts: specification for a fresh implementation

Spoken cockpit callouts for a Star Citizen companion app. It reads the game's own telemetry and plays short voice clips.
Write it from this document alone.

## Build rules
- C# 5 only (`C:\Windows\Microsoft.NET\Framework64\v4.0.30319\csc.exe`): no string interpolation, `?.`, expression bodies, `nameof`, `out var`. .NET Framework only, no packages. ASCII source. Namespace `StarMaster`.
- Three files: `VoiceAlerts.cs` (rules and scheduling: no Windows calls, no clock of its own, time is always passed in), `VoiceAudio.cs` (clips, radio effect, mixer, host), `VoiceAlertsTests.cs` (console asserts, class `VoiceTests` with `public static void Run(Action<bool, string> check)`; the string names the check).
- Plain, compact code, short comments that say why. Data from the game is untrusted: missing, null, wrong type, NaN, absurdly long names or thousands of entries must never throw or grow memory without limit.

## Telemetry
`OnFrame(Dictionary<string, object> frame)` gets decoded messages, up to 30 a second. A frame holds one or more of the keys `vehicle`, `weapons`, `actor`, each a nested `Dictionary<string, object>`; repeated messages are `List<object>` of dictionaries. Numbers can be any boxed numeric type; an enum is a number, or a string when the game's own layout names it (the name can carry a prefix such as `ANNUNCIATOR_STATE_MAJOR_ON`: match on the ending). **False, 0 and empty are not sent**: inside a message that did arrive, a missing bool is false. A missing number is 0 only where this document says so; else unknown.

vehicle.state: `name`, `class_name` (e.g. `DRAK_Corsair`), `annunciators` {pwr wpn thr shld cool qdrv radr prox hit misl}, `flight`, `power` {powerplants engines weapons coolers life_support gravity_generators sensors shield_generators shield_emitters : bool}
vehicle.state.flight.state: `is_landed` bool, `gear`, `vtol`, `transformation` (all three: 1 RETRACTED, 2 DEPLOYING, 3 DEPLOYED, 4 RETRACTING)
vehicle.state.flight.settings.ifcs_coupled: {`enabled` = the ship offers it, `active` = on}
vehicle.state.flight.instruments: `speed` m/s, `hydrogen_fuel` 0..1, `quantum_fuel` 0..1, `g_meter` {current max}, `boost` {engaged output reserves(0..1) critical(bool)}, `altitude` m above the planet (absent in space), `radar_altitude` m to the ground right below (absent when nothing is there), `vertical_speed_indicator` m/s (negative = down), `atmospheric_density` (missing = 0 = vacuum)
weapons: `weapons` list of {`name` class + instance id e.g. `ESPR_BallisticCannon_S4_974832380122`, `is_powered`, `ready_to_fire`}, `countermeasures` list of {`type` 1 = DECOY 2 = NOISE, `amount` (missing = 0)}
actor.state: `crew_role` 1 pilot, 2 gunner, 3 crew.

Annunciator lamps: 0 no data, 1 NOMINAL, 2 OFF, 3 MINOR_FLASHING, 4 MINOR_ON, 5 MAJOR_FLASHING, 6 MAJOR_ON. 3-4 = "minor", 5-6 = "major".

Known facts about the data (measured in game)
- The vehicle message stops when the player leaves the seat. No vehicle frame for 3 s = not in a ship: forget everything about it. The same for a changed `class_name`.
- `radar_altitude` jumps for a frame or two, down or up. Take a sudden big change only after it has held for about 0.4 s; steady flight must not be delayed.
- A ship without VTOL can report `vtol` 3 for ever: only a change counts.
- `hydrogen_fuel` is missing when the engines are off and in a gunner's seat. For the pilot with engines on, missing means 0. `quantum_fuel` is sent only now and then: missing = unknown, keep the last value.
- With engines off or in quantum travel `thr` lights up for normal reasons, also while aligning and after arriving. 5.0 sends `quantum_travel.state` (OFF, IDLE, ALIGNING, TRAVELING, COOLDOWN): ALIGNING, TRAVELING and the first 30 s of COOLDOWN (the game can stay in it for minutes) are a jump, and after it `thr` counts again once it has gone out, or after 30 s.
- `qdrv`: 2 or 0 = drive off; 1 = on and idle; lit (3-6) = spooling / travelling. During the jump itself `speed` is far above anything a ship can do (over 5,000 m/s).

## Alerts
ids, in order of importance. "steady s" = how long the condition must hold; "again" = when it may repeat while it still holds (- = once until it has been clear for 3 s). Numbers are defaults in one table at the top.

| id | label | group | clip | when | steady | again |
|---|---|---|---|---|---|---|
| pull_up | Pull up | Ground | pull_up | the ground is closer than the ship needs (see Ground) at reaction time 1.2 s | 0.1 | 1.6 |
| terrain | Terrain | Ground | terrain | prox lamp lit, speed > 120, descending > 8 m/s, radar altitude < 900 | 0.3 | 3 |
| missile | Missile inbound | Combat | missile | misl major | 0 | 2.2 |
| launch_noise | Launch noise | Combat | launch_noise | misl major for 1 s and noise left (or unknown) | 1 | 6 |
| lock | Missile lock | Combat | lock | misl minor | 0.2 | 5 |
| engines_critical | Engines critical | Combat | engines_critical | thr major, engines on, not in quantum, held | 4 | 20 |
| hit | Taking hits | Combat | hit | hit lamp lit | 0 | 8 |
| sink_rate | Descending too fast | Ground | sink_rate | as pull_up at reaction time 3 s, and the path is steeper than 12 degrees | 0.3 | 4 |
| too_low_gear | Landing gear | Ground | too_low_gear | gear up or going up, radar altitude < 45, speed < 60, descending > 0.8 | 0.6 | 6 |
| surfaces | Wings near the ground | Ground | surfaces | transformation deployed, gear down, prox lit, radar altitude < 60 | 0.5 | 8 |
| proximity | Proximity | Ground | proximity | prox lit and none of pull_up, terrain, sink_rate; radar altitude unknown or > 250 | 0.4 | 6 |
| weapon_down | Weapon down | Combat | (see Weapons) | a gun stops working | | |
| engine_damage | Engine damage | Combat | engine_damage | thr minor, engines on, not in quantum | 1.5 | - |
| decoys_out / noise_out | Out of decoys / noise | Combat | same | had some, now 0 | 0.3 | - |
| decoys_low / noise_low | Decoys low / Noise low | Combat | same | at or under a quarter of the most seen on this ship (only if that was 4 or more), not 0 | 0.3 | - |
| hydrogen_low | Hydrogen low | Fuel & atmosphere | hydrogen_low | hydrogen < 20 % | 3 | 180 |
| quantum_low | Quantum fuel low | Fuel & atmosphere | quantum_low | quantum < 20 % | 3 | 180 |
| boost_low | Boost low | Fuel & atmosphere | boost_low | boost.critical | 0.2 | 12 |
| boost_ready | Boost ready | Fuel & atmosphere | boost_ready | after critical, reserves back over 0.9 | 0.3 | event |
| systems | Systems on / off | Ship voice | (see Systems) | | | |
| quantum_ready | Quantum drive ready | Ship voice | same | qdrv from off to on | 0.5 | event |
| quantum_jump | Quantum jump | Ship voice | same | speed goes over 5,000 with qdrv lit or on | 0 | event |
| quantum_arrived | Arrived | Ship voice | same | that jump ends (speed under 2,000) | 0.5 | event |
| quantum_off | Quantum drive off | Ship voice | same | qdrv from on to off, not within 3 s of a jump | 0.5 | event |
| decoupled / coupled | same | Flight | same | ifcs_coupled.active changes while flying with engines on and `enabled` | 0.25 | event |
| takeoff / touchdown | Take-off / Landed | Flight | same | is_landed changes | 0.6 | event |
| gear_up / gear_down | Gear up / down | Flight | same | gear starts to move (or jumps to the end) | 0 | event |
| vtol_on / vtol_off | VTOL on / off | Flight | same | vtol starts to change | 0 | event |
| wings_out / wings_in | Wings out / in | Flight | same | transformation starts to change | 0 | event |
| atmo_enter / atmo_leave | Entering / leaving atmosphere | Fuel & atmosphere | same | density crosses 0.02 upwards / 0.005 downwards | 1.5 | event |

An event happens once. The state at the moment the player sits down is the starting point: never announce it. An event not spoken within 4 s is dropped. Low-fuel alerts that are already true when sitting down are spoken, after 5 s.

**Ground.** Height needed = descent x reaction + descent^2 / (2 x brake). Compare with the filtered radar altitude. Only when descending > 6 m/s. `brake` starts at 20 m/s2 and adapts to the ship: the hardest upward acceleration (change of vertical speed over about half a second) seen in this ship while descending, times 0.85, kept in 12..45. Nothing is said when the ship is already stopping in time: braking measured over the last half second would stop it within 85 % of the height. Ground alerts (pull_up, terrain, sink_rate, too_low_gear, surfaces, proximity) are off while landed, for 4 s after take-off, in quantum, and without the flight instruments. Landing gently must stay silent: gear down, radar altitude < 80 and descending < 12 m/s.

**Weapons.** A gun counts once it has been seen ready. It is down when `is_powered` stays true, or the ship's weapon power is on, but `ready_to_fire` has been false for 2.5 s without coming back (overheating and firing blink it) while no other gun recovered in that time and `wpn` is lit; or when it disappears from the list for 2 s while other guns stay. Not while weapons power is off, nor for 3 s after it changes. Each gun once until it has been ready again for 5 s. Say `size_<n>` (from `_S<n>` in the class, 1..10; left out when unknown) then `gun_<slug>`. The slug comes from the gun's shown name through a delegate `Func<string, string> GunName` (class name -> e.g. "Deadbolt IV Cannon", or null): it is the first entry of the clip list whose words appear in that name (whole words, case-insensitive; `FL-33` is slug `fl_33`), longest first; none = `gun_unknown`. At most 3 waiting, the rest dropped.

**Systems.** power fields -> clip word: powerplants power, engines engines, weapons weapons, shield_generators shields, coolers coolers, sensors sensors, life_support life. After a change settles for 0.7 s: one or two changes are spoken by name (`engines_online`, `shields_offline`), three or more the same way at once are `all_online` / `all_offline`, only if every known one is now on / off, else the two most important (order as listed).

## Speaking
One voice at a time. Levels: urgent = pull_up, terrain, missile, engines_critical, hit, launch_noise, sink_rate, too_low_gear, surfaces; normal = the rest. When something should be spoken and nothing plays, the highest in the table goes first. An urgent alert higher in the table cuts off a normal one at once (a 10 ms fade), but never another urgent one: that finishes first. A condition that has ended before its turn is not spoken. 0.12 s between lines. A muted alert takes no time at all.

## Public surface (the app uses exactly this)
```csharp
public class VoiceAlert { public string Id, Label, Group; public string[] TestClips; public bool Urgent; }
public static class VoiceRules { public static readonly VoiceAlert[] All; }            // 38, in table order
public class VoiceEngine {                                                            // pure; tests drive it
    public VoiceEngine(Func<string, string> gunName, IEnumerable<string> gunSlugs);
    public Func<string, bool> Muted;                                                  // by id, may be null
    public void OnFrame(Dictionary<string, object> frame, double now);
    public Say Next(double now, string playingId);                                    // what to start now, or null; playingId null = silent
    public string Ship;                                                               // class_name, null when not in a ship
    public string GroundOff;                                                          // why ground alerts are off, in a few words, else null
    public List<string> Active(double now);                                           // ids whose condition holds
    public void Reset();
}
public class Say { public string Id; public string[] Clips; public bool Cut; }        // Cut = stop what plays
public class VoiceInfo { public string Id, Name; }                                    // a voice the player can pick
public class VoiceAudio {
    public const int Rate = 48000;
    public VoiceAudio(string folder); public bool Silent;                             // Silent: no sound card (tests)
    public static readonly VoiceInfo[] Voices;                                        // us_f "American woman", us_m "American man", gb_f "British woman", gb_m "British man", au_f "Australian woman", au_m "Australian man", robot1 "Robot 1", robot2 "Robot 2"
    public string Voice; public bool Radio; public double Master;                     // live; an unknown Voice = us_f
    public void SetVolume(string id, double v); public void SetMute(string id, bool m); public bool IsMuted(string id);
    public void Play(string id, string[] clips, bool cut); public void Test(VoiceAlert a); // Test plays even when muted
    public string Playing { get; }                                                    // id, or null
    public void Stop(); public string LastError; public string[] MissingFiles { get; }
    public void Render(short[] stereo);                                               // mixes the next samples; tests call it
}
public static class VoiceHost {
    public static VoiceAudio Audio; public static volatile string LastError; public static Func<string, string> GunName;
    public static void Init(string folder); public static bool On { get; } public static void SetOn(bool v);
    public static void OnFrame(Dictionary<string, object> frame);                     // telemetry thread; cheap; ignored while off
    public static bool Snapshot(out string ship, out string groundOff, out List<string> active);   // true = frames in the last 3 s
}
```

## Sound
- Clips: `<folder>\<voice>\<clip>.vox`. Format: ASCII `SMV1`, int32 LE sample count, int16 LE predictor, byte step index, byte 0, then IMA ADPCM nibbles, low nibble first; 24,000 Hz mono. `VoxCodec.Encode(short[])` and `VoxCodec.Decode(byte[])` are public; a broken file is refused (null), never a crash. Resample 24 -> 48 kHz with a short windowed-sinc, not by repeating samples.
- Several clips are joined with 40 ms between them. A missing clip is skipped and named in `MissingFiles`; if none is left play a short two-tone chime, made in code.
- Decode on demand, keep the current voice's clips in memory; a new `Voice` drops them.
- Volume = Master (0..2) x the alert's own (0..2), with a soft limiter so 200 % x 200 % doesn't crackle.
- **Radio effect** (applied while playing, so the switch works for all voices): 4th-order band-pass 320-3600 Hz, loudness evened out (envelope follower 18 Hz, gain = (max(env, 0.02)/0.12)^-0.45), a small lift of +2 dB between 1200 and 2400 Hz, then the same loudness as the clean clip. No hiss, no distortion.
- Output: winmm waveOut, 48 kHz 16-bit stereo, 4 buffers of 20 ms, on its own thread; opened when something plays, closed after 3 s of silence; device errors go to LastError and are retried at the next clip, never thrown.
- VoiceHost: a 50 ms ticker calls `Next`; everything behind one lock; an exception is noted in LastError and doesn't end it. Fast off / on must not leave two tickers. OnFrame takes its time from a Stopwatch.

## Tests
Build frames in code. For every alert: it speaks when it should, at the edges it doesn't, it repeats and stops as the table says. Also: the starting state is silent; leaving the seat and changing ship reset; radar spikes; a gentle landing and a normal take-off are silent apart from their events; braking hard in time stays silent, not braking doesn't; cut-in and ordering; muted alerts; guns blinking while firing are silent; junk data (random types, NaN, 5,000 guns with new names each frame: memory stays bounded); codec round trip (under 2 % error on speech-like sound), broken files; radio effect output has no added noise in silence, same loudness within 1 dB; resampler; missing clips; limiter; host on / off race. A full scripted flight checks the exact list of lines spoken with their times.
