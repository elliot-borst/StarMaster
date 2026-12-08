"""A scripted flight that should trigger every SC Betty callout. Writes a recording (SC Betty's JSONL format).
t is k/1024 s (exact in binary) and also written as tk = k so other languages read the same double."""
import json, sys
AS = "ANNUNCIATOR_STATE_"; DS = "VEHICLE_COMPONENT_DEPLOYMENT_STATE_"
DT = 64  # ticks of 1/1024 s = 0.0625 s
S = dict(landed=True, gear="DEPLOYED", vtol="RETRACTED", engines=True, coupled=True, dens=1.2, alt=1300.0, radar=3.0, vs=0.0, speed=0.0,
         h2=1.0, qt=0.9, reserves=1.0, crit=False, decoy=48, noise=5, prox="NOMINAL", misl="NOMINAL", hit="NOMINAL", thr="NOMINAL", qdrv="OFF",
         gs=True, gsa=True, esp=True, espa=True, wing=True, broken=False, pw=dict(powerplants=True, engines=True, weapons=True, coolers=True,
         life_support=True, sensors=True, shield_generators=True, shield_emitters=True, gravity_generators=True))
EV = []   # (time, dict of changes)
RAMP = [] # (t0, t1, key, v0, v1)
def at(t, **kw): EV.append((t, kw))
def ramp(t0, t1, k, v0, v1): RAMP.append((t0, t1, k, v0, v1))
at(10, landed=False, vs=5.0, speed=10.0); ramp(10, 13, "radar", 3, 60)
at(13, gear="RETRACTING"); at(15, gear="RETRACTED"); ramp(13, 20, "radar", 60, 400); at(15, vs=0.0, speed=120.0)
at(16, vtol="DEPLOYING"); at(17, vtol="DEPLOYED"); at(20, vtol="RETRACTING"); at(21, vtol="RETRACTED")
at(22, coupled=False); at(30, coupled=True)
at(35, wing=False); at(42, wing=True)
at(45, crit=True, reserves=0.2); at(50, crit=False, reserves=0.3)
at(55, misl="MINOR_ON"); at(59, misl="MAJOR_ON"); at(64.5, misl="NOMINAL")
at(66, hit="MAJOR_FLASHING"); at(67, hit="NOMINAL")
at(70, decoy=10, noise=1); at(74, decoy=0, noise=0)
at(80, broken=True); at(88, broken=False)
at(90, thr="MINOR_ON"); at(93, thr="MAJOR_ON"); at(96, thr="NOMINAL")
at(100, pw_engines=False); at(103, pw_engines=True)
at(106, pw_weapons=False); at(106.25, pw_coolers=False); at(106.5, pw_sensors=False); at(106.75, pw_life_support=False)
at(110, pw_weapons=True, pw_coolers=True, pw_sensors=True, pw_life_support=True)
at(115, qdrv="NOMINAL", pw_shield_generators=False); at(118, gsa=False, espa=False, thr="MAJOR_ON"); at(128, gsa=True, espa=True, thr="NOMINAL")
at(131, qdrv="OFF", pw_shield_generators=True)
at(135, dens=0.0); at(145, dens=0.3)
at(150, h2=0.2, qt=0.2)
ramp(160, 169.5, "radar", 3000, 0); at(160, vs=-200.0, speed=260.0); at(166, prox="MAJOR_ON"); at(169.6, vs=-5.0, speed=90.0, prox="NOMINAL", radar_set=150.0)
at(175, radar_set=3.4e38, alt=3.4e38, dens=0.0, vs=0.0, speed=300.0, prox="MINOR_ON"); at(178, prox="NOMINAL")
at(185, radar_set=40.0, alt=1000.0, dens=1.0, vs=-3.0, speed=30.0, gear="RETRACTED"); at(190, gear="DEPLOYING", prox="MAJOR_ON"); at(191, gear="DEPLOYED")
at(195, landed=True, vs=0.0, speed=0.0, radar_set=3.0); at(197, prox="NOMINAL")
END = 205
GUNS = ["BEHR_BallisticGatling_S4_2000000101", "BEHR_BallisticGatling_S4_2000000102", "KLWE_LaserRepeater_S3_2000000103", "KLWE_LaserRepeater_S3_2000000104"]
WING = ["APAR_MassDriver_S5_2000000201", "APAR_MassDriver_S5_2000000202"]
def frame(t):
    radar_override = None
    for (t0, kw) in EV:
        pass
    v = S
    guns = [{"name": g, "is_powered": True, "ready_to_fire": not (v["broken"] and g.endswith("103")), "contained_in_preset": True} for g in GUNS]
    if v["wing"]: guns += [{"name": g, "is_powered": True, "ready_to_fire": True, "contained_in_preset": True} for g in WING]
    ins = {"speed": v["speed"], "hydrogen_fuel": v["h2"], "quantum_fuel": v["qt"], "boost": {"engaged": False, "output": 0.0, "reserves": v["reserves"], "critical": v["crit"]},
           "altitude": v["alt"], "radar_altitude": v["radar"], "vertical_speed_indicator": v["vs"], "atmospheric_density": v["dens"], "heading": 0.0}
    veh = {"state": {"name": "DRAK_Corsair_2000000001", "class_name": "DRAK_Corsair", "type": "VEHICLE_TYPE_SPACESHIP",
        "annunciators": {"pwr": AS+"NOMINAL", "thr": AS+v["thr"], "qdrv": AS+v["qdrv"], "prox": AS+v["prox"], "hit": AS+v["hit"], "misl": AS+v["misl"]},
        "flight": {"state": {"is_landed": v["landed"], "gear": DS+v["gear"], "vtol": DS+v["vtol"]},
                   "settings": {"ifcs_coupled": {"enabled": v["coupled"], "active": v["coupled"]}, "ifcs_g_safe": {"enabled": v["gs"], "active": v["gsa"]}, "ifcs_esp": {"enabled": v["esp"], "active": v["espa"]}},
                   "instruments": ins},
        "power": dict(v["pw"])}}
    wp = {"weapons": guns, "countermeasures": [{"type": "COUNTERMEASURE_TYPE_DECOY", "amount": v["decoy"]}, {"type": "COUNTERMEASURE_TYPE_NOISE", "amount": v["noise"]}]}
    return {"vehicle": veh, "weapons": wp}
out = open(sys.argv[1], "w", newline="\n")
out.write(json.dumps({"_meta": {"app": "StarMaster voice test", "note": "scripted flight, every callout"}}) + "\n")
k = 1000 * 1024; ev = sorted(EV, key=lambda e: e[0]); i = 0; T0 = k
while (k - T0) / 1024 <= END:
    rel = (k - T0) / 1024
    while i < len(ev) and ev[i][0] <= rel:
        for kk, vv in ev[i][1].items():
            if kk.startswith("pw_"): S["pw"][kk[3:]] = vv
            elif kk == "radar_set": S["radar"] = vv
            else: S[kk] = vv
        i += 1
    for (t0, t1, key, v0, v1) in RAMP:
        if t0 <= rel <= t1: S[key] = round(v0 + (v1 - v0) * (rel - t0) / (t1 - t0), 3)
    f = frame(rel); f = {"t": k / 1024, "tk": k, **f}
    if int(rel * 16) % 16 == 0: f["actor"] = {"state": {"locomotion": "ACTOR_LOCOMOTION_STATE_SEATED", "crew_role": "ACTOR_CREW_ROLE_PILOT"}}
    out.write(json.dumps(f) + "\n")
    k += DT
