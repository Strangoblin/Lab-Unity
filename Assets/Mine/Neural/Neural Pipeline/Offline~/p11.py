"""Train only on paired 2-D cards. Evaluate meshes after freezing the models."""
import json

import p0
import numpy as np

import p11_cards as cards
from p11_cards import OUT
from p10_views import checksum, rms

WIDTH, STEPS = 24, 5200
MODES = {"gray":1, "lighting":6, "no_view":9, "surface":9}
WEIGHTS = OUT/"weights.json"


def sources():
    return {name:checksum(OUT/name) for name in ["waves.png","train.png"]}


def train():
    rng = np.random.default_rng(537)
    samples = []
    for x,y in cards.pairs(True):
        ids = rng.choice(len(x), 8192, replace=False)
        samples.append(np.column_stack((x[ids],y[ids])))
    data = np.vstack(samples)
    models = {}
    for mode,n in MODES.items():
        models[mode] = []
        for seed in p0.SEEDS:
            x = data[:,:9].copy()
            x[:,n:] = 0
            if mode=="no_view":
                x[:,2:4] = 0
            net = p0.fit(x,data[:,9:].copy(),seed,width=WIDTH,steps=STEPS)
            models[mode].append([p.tolist() for p in net])
            print(mode,seed,flush=True)
    WEIGHTS.write_text(json.dumps(dict(sources=sources(),width=WIDTH,steps=STEPS,
                        features=cards.FEATURES,seeds=p0.SEEDS,models=models),allow_nan=False),
                        encoding="utf8")


def predict(x,net,n=9):
    if n<9:
        x = x.copy()
        x[:,n:] = 0
    return np.clip(p0.infer(x,net),0,1)


def validate(models):
    results = {"engraved":[], "plain":[]}
    for i,(x,y) in enumerate(cards.pairs(False)):
        metrics = {}
        for mode,n in MODES.items():
            inputs = x.copy()
            if mode=="no_view":
                inputs[:,2:4] = 0
            metrics[mode] = [rms(predict(inputs,net,n)-y)/rms(y) for net in models[mode]]
        results["plain" if i%2 else "engraved"].append(metrics)
    for key,rows in results.items():
        print(key,np.median([[m[k] for k in MODES] for m in rows],axis=(0,2)))
    return results


def load():
    saved = json.loads(WEIGHTS.read_text(encoding="utf8"))
    assert saved["sources"]==sources() and saved["features"]==cards.FEATURES
    return {mode:[[np.array(p,'f') for p in net] for net in nets]
            for mode,nets in saved["models"].items()}
