"""convert.py tk IN OUT : give every frame an exact time (tk = round(t*1024), t = tk/1024).
   convert.py proto IN OUT : the same flight as StarMaster's decoder delivers it (proto3: zero / false / "" / empty
   lists left out, enums as numbers)."""
import json, sys
ENUMS = {"ANNUNCIATOR_STATE_": ["UNSPECIFIED","NOMINAL","OFF","MINOR_FLASHING","MINOR_ON","MAJOR_FLASHING","MAJOR_ON"],
         "VEHICLE_COMPONENT_DEPLOYMENT_STATE_": ["UNSPECIFIED","RETRACTED","DEPLOYING","DEPLOYED","RETRACTING"],
         "VEHICLE_TYPE_": ["UNSPECIFIED","SPACESHIP","GROUND","GRAVLEV","BOAT"], "ACTOR_LOCOMOTION_STATE_": ["UNSPECIFIED","ON_FOOT","EVA","SEATED"],
         "ACTOR_CREW_ROLE_": ["UNSPECIFIED","PILOT","GUNNER","CREW"], "COUNTERMEASURE_TYPE_": ["UNSPECIFIED","DECOY","NOISE"]}
def enum(v):
    for p, names in ENUMS.items():
        if v.startswith(p): return names.index(v[len(p):])
    return None
def strip(o):
    if isinstance(o, dict):
        r = {}
        for k, v in o.items():
            if isinstance(v, dict): r[k] = strip(v); continue          # messages keep their presence
            if isinstance(v, list):
                if v: r[k] = [strip(x) for x in v]
                continue
            if isinstance(v, str) and enum(v) is not None: v = enum(v)
            if v is False or v == 0 or v == "": continue
            r[k] = v
        return r
    return o
mode, src, dst = sys.argv[1:4]
out = open(dst, "w", newline="\n")
for line in open(src, encoding="utf-8"):
    line = line.strip()
    if not line: continue
    rec = json.loads(line)
    if "t" in rec:
        tk = rec.get("tk", round(rec["t"] * 1024)); rec["t"] = tk / 1024; rec["tk"] = tk
        if mode == "proto":
            rec = {k: (strip(v) if isinstance(v, dict) else v) for k, v in rec.items()}
    out.write(json.dumps(rec) + "\n")
