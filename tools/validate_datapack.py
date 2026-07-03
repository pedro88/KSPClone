#!/usr/bin/env python3
"""validate_all.py — Validation croisée des catalogues KSPClone.
Usage: python tools/validate_datapack.py [dossier]   (defaut: content/config)
Code retour 0 si tout passe -> branchable en CI (GitHub Actions)."""
import json, sys, math
from collections import defaultdict

D = sys.argv[1] if len(sys.argv) > 1 else "content/config"
def load(n): return json.load(open(f"{D}/{n}"))
parts = load("rocket_parts_v1.3.json")
star  = load("star_system_v1.1.json")
tech  = load("tech_tree.json")
missions = load("mission_tree.json")
crew  = load("crew_system.json")

E, W = [], []
part_ids  = {p["id"] for p in parts["parts"]}
spare_ids = set(parts["spares_catalog"])
mode_ids  = set(parts["failure_modes_catalog"])
body_ids  = {b["id"] for b in star["bodies"]} | {star["star"]["id"], star["asteroid_belt"]["id"]}
art_ids   = {a["id"] for a in star["precursor_artifacts"]["artifacts"]}
res_ids   = set(tech["resources"])
cap_ids   = set(tech["capabilities"])

# ---- rocket_parts interne ----
for p in parts["parts"]:
    for fm in p.get("failure_modes", []):
        if fm["type"] not in mode_ids: E.append(f"parts/{p['id']}: mode inconnu {fm['type']}")
    if "durability" not in p: E.append(f"parts/{p['id']}: durability manquante")
    g = p.get("geometry")
    if not g or g.get("height_m",0) <= 0 or g.get("radius_m",0) <= 0:
        E.append(f"parts/{p['id']}: geometry manquante ou invalide (contrat PartCatalogLoader)")
for mid, m in parts["failure_modes_catalog"].items():
    rs = m.get("required_spare")
    if rs is not None and rs not in spare_ids: E.append(f"mode {mid}: spare inconnu {rs}")
    if m.get("repairable_eva") and "repair_time_s" not in m: E.append(f"mode {mid}: repairable sans repair_time_s")

# ---- tech tree -> parts / resources / caps ----
KIT_AS_UNLOCK = spare_ids  # les kits se débloquent via l'arbre mais vivent dans spares_catalog
for n in tech["nodes"]:
    for pid in n["unlocks_parts"]:
        if pid not in part_ids and pid not in KIT_AS_UNLOCK:
            E.append(f"tech/{n['id']}: pièce inconnue {pid}")
    for r in n["cost"]:
        if r not in res_ids: E.append(f"tech/{n['id']}: ressource inconnue {r}")
    if n["grants_capability"] and n["grants_capability"] not in cap_ids:
        E.append(f"tech/{n['id']}: capacité inconnue {n['grants_capability']}")
# couverture: toute pièce v1.3 est déblocable (hors spares)
unlocked = {pid for n in tech["nodes"] for pid in n["unlocks_parts"]}
for pid in part_ids - unlocked: E.append(f"pièce jamais déblocable: {pid}")
for r in tech["resources"].values():
    rc = r.get("requires_capability")
    if rc and rc not in cap_ids: E.append(f"resource: capacité inconnue {rc}")

# ---- missions -> star_system / tech / crew ----
covered_arts = [m["artifact"] for m in missions["missions"] if m.get("artifact")]
for a in art_ids:
    if covered_arts.count(a) != 1: E.append(f"artefact {a}: couvert {covered_arts.count(a)} fois par les missions")
for m in missions["missions"]:
    if m["requires_capability"] and m["requires_capability"] not in cap_ids:
        E.append(f"mission/{m['id']}: capacité inconnue")
milestones = {m["grants_milestone"] for m in missions["missions"] if m.get("grants_milestone")}
if milestones != cap_ids: E.append(f"jalons missions {milestones} != capacités tech {cap_ids}")

# ---- lore & alliage: missions == star_system, budgets ----
lore_m  = sum(m["rewards"].get("lore_fragments",0) for m in missions["missions"])
lore_s  = sum(a["reward"]["lore_fragment"] for a in star["precursor_artifacts"]["artifacts"])
alloy_m = sum(m["rewards"].get("alliage_precurseur",0) for m in missions["missions"])
alloy_s = sum(a["reward"]["alliage_precurseur"] for a in star["precursor_artifacts"]["artifacts"])
if lore_m != 12 or lore_s != 12: E.append(f"lore: missions={lore_m}, star_system={lore_s}, attendu 12/12")
if alloy_m != alloy_s: E.append(f"alliage: missions={alloy_m} != star_system={alloy_s}")
alloy_cost = sum(n["cost"].get("alliage_precurseur",0) for n in tech["nodes"])
if alloy_cost > alloy_s: E.append(f"alliage: coût tech {alloy_cost} > distribué {alloy_s} (impossible)")

# ---- ressources: chaque ressource physique a une source ----
for rid, r in tech["resources"].items():
    if rid in ("science","alliage_precurseur"): continue
    src = r["source"].lower()
    if not any(bn in src for bn in ("méline","meline","croc","ocre","astéroïde","vulcain","glacia","goliath","errante","frimas")):
        W.append(f"resource {rid}: source non localisée dans le système ?")

# ---- star_system: blocs sim cohérents (radians dans [0, 2π), SOI>0) ----
for b in star["bodies"]:
    s = b["sim"]["orbitAroundParent"]
    for k in ("inclination","longitudeOfAscendingNode","argumentOfPeriapsis","meanAnomalyAtEpoch"):
        if not (-0.001 <= s[k] < 2*math.pi + 0.001): E.append(f"sim/{b['id']}: {k}={s[k]} hors [0,2π)")
    if b["sim"]["soiRadius"] <= 0: E.append(f"sim/{b['id']}: soiRadius <= 0 (SimCore le rejette)")
    if b["sim"]["parentId"] not in body_ids: E.append(f"sim/{b['id']}: parent inconnu")
    # cohérence sim <-> champs lisibles
    if abs(s["inclination"] - b["orbit"]["inclination_deg"]*math.pi/180) > 1e-9:
        E.append(f"sim/{b['id']}: inclinaison sim != deg")

# ---- crew: modes/mécaniques référencés existent ----
for spec in crew["specializations"].values():
    pass  # texte libre, pas de refs dures
if "bricoleur" not in {t["id"] for t in crew["traits"]["pool"]}:
    E.append("trait 'bricoleur' absent (référencé par SPEC-COOP-03 REQ-03-023)")

print(f"=== Validation croisée KSPClone ===")
print(f"parts:{len(part_ids)} spares:{len(spare_ids)} modes:{len(mode_ids)} corps:{len(body_ids)} "
      f"artefacts:{len(art_ids)} tech:{len(tech['nodes'])} missions:{len(missions['missions'])}")
for e in E: print("ERREUR:", e)
for w in W: print("warn:", w)
print("RÉSULTAT:", "ÉCHEC" if E else "OK ✓")
sys.exit(1 if E else 0)
