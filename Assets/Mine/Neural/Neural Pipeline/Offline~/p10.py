"""P1.0: fixed RGB, conditioned RGB, supervised and RGB-only painting layers."""
import hashlib
import json
from pathlib import Path

import p0
import numpy as np
from p10_inputs import probes, FRAMES, CHANNELS
from p10_style import STYLES, check_compositor, fields, paint

HERE = Path(__file__).resolve().parent
OUT = HERE/"results/P10"
WIDTH, STEPS = 24, 2400
METHODS = ["fixed", "conditioned", "layers", "rgb_layers"]
DEFAULT = np.full(3, .5, 'f')
TRAIN = np.vstack([DEFAULT, DEFAULT+.5*np.eye(3), DEFAULT-.5*np.eye(3)]).astype('f')
MIX = np.array([[.85,.9,.85], [.15,.2,.3], [.25,.8,.95], [.75,.25,.05]], 'f')
INSIDE = np.array([[.6,.65,.6], [.4,.35,.4], [.45,.65,.65], [.55,.35,.35]], 'f')
GROUPS = {"seen_default": ([0,1], [DEFAULT]), "seen_mix": ([0,1], MIX),
          "light_inside": ([2,3], INSIDE),
          "light_default": ([2,3], [DEFAULT]), "light_mix": ([2,3], MIX),
          "shape_mix": ([4,5], MIX)}


def train(style, x, seed):
    rng = np.random.default_rng(seed)
    idx = rng.integers(len(x), size=98304)
    X = x[idx]
    knobs = TRAIN[rng.integers(len(TRAIN), size=len(X))]
    h = fields(style, X)
    varied = paint(style, h, knobs)
    def solve(a, b, gradient=None):
        return p0.fit(a, b, seed, width=WIDTH, steps=STEPS, gradient=gradient)
    # D sees only the RGB residual propagated through the known compositor.
    def backward(raw, target, ids):
        return paint(style, raw+.5, knobs[ids], target)
    return [solve(X, paint(style,h,DEFAULT)), solve(np.column_stack([X,knobs]), varied),
            solve(X, h-.5), solve(X, varied, backward)]


def predictor(style, model, inputs, mode):
    if mode == "conditioned":
        def predict(knobs):
            z = np.column_stack([inputs, np.broadcast_to(knobs, (len(inputs),3))])
            return np.clip(p0.infer(z, model), 0, 1)
        return predict, None
    raw = p0.infer(inputs, model)
    if mode == "fixed":
        return lambda knobs: np.clip(raw, 0, 1), None
    layers = np.clip(raw+.5, 0, 1)
    return lambda knobs: paint(style, layers, knobs), layers


def power(x):
    return float(np.sum(x*x, dtype='d'))


def scan(predict, teacher):
    # Evaluate controls independently, excluding inactive steps from the direction score.
    stats = []
    for axis in range(3):
        sweep = DEFAULT + np.linspace(-.5,.5,9,dtype='f')[:,None]*np.eye(3,dtype='f')[axis]
        preds = np.stack([predict(k) for k in sweep])
        refs = np.stack([teacher(k) for k in sweep])
        dp, dt = preds[-1]-preds[0], refs[-1]-refs[0]
        quiet = np.max(np.abs(dt),axis=1) < .001
        luma = np.array([.2126,.7152,.0722], 'f')
        pd, td = np.diff(preds @ luma,axis=0), np.diff(refs @ luma,axis=0)
        active = np.abs(td) > .001
        assert active.any() and power(dt) > 0
        stats.append(dict(change_error=np.sqrt(power(dp-dt)/power(dt)),
                          gain=np.sqrt(power(dp)/power(dt)),
                          quiet_rmse=np.sqrt(power(dp[quiet])/(3*quiet.sum())) if quiet.any() else None,
                          quiet_pixels=int(quiet.sum()), active_steps=int(active.sum()),
                          direction=float(np.mean((np.sign(td[active])*pd[active])>.0001))))
    return stats


def assess(style, mode, model, frames):
    combined = np.concatenate(frames)
    h = fields(style, combined)
    pred, layers = predictor(style, model, combined, mode)
    def teacher(k):
        return paint(style, h, k)
    # Each frame gets the same number of foreground samples.
    n = len(frames[0])
    trials = {}
    for k in np.vstack([DEFAULT,MIX,INSIDE]):
        gt = teacher(k)
        diff = pred(k)-gt
        trials[tuple(k)] = np.array([(power(a),power(b)) for a,b in zip(
            diff.reshape(-1,n,3), gt.reshape(-1,n,3))])
    result = {}
    for name,(ids,controls) in GROUPS.items():
        squared = sum(trials[tuple(k)][ids] for k in controls)
        err, total = squared.sum(axis=0)
        result[name] = np.sqrt(err/total)
    held = combined[2*n:4*n]
    sample, _ = predictor(style, model, held, mode)
    result["control"] = scan(sample, lambda k: paint(style, h[2*n:4*n], k))
    # Palette replacement tests the edit interface, not a fair color-fit contest.
    original = sample(DEFAULT)
    err = total = 0
    for other in STYLES:
        if other == style:
            continue
        gt = paint(style, h[2*n:4*n], DEFAULT, palette=other)
        rgb = original if layers is None else paint(style, layers[2*n:4*n], DEFAULT, palette=other)
        err += power(rgb-gt)
        total += power(gt)
    result["palette_swap"] = np.sqrt(err/total)
    if layers is not None:
        result["layer_rmse"] = np.sqrt(np.mean(
            (layers[2*n:4*n]-h[2*n:4*n])**2, axis=0, dtype='d')).tolist()
    return result


def run():
    check_compositor()
    assert not set(map(tuple, TRAIN)).intersection(map(tuple, np.vstack([MIX,INSIDE])))
    assert (np.abs(INSIDE-.5).sum(1)<.5).all() and (np.abs(MIX-.5).sum(1)>.5).all()
    OUT.mkdir(parents=True, exist_ok=True)
    frames = list(probes())
    train_x = np.concatenate([x for _,x in frames[:2]])
    rng = np.random.default_rng(101)
    samples = [x[rng.choice(len(x), 8192, replace=False)] for _,x in frames]
    report = dict(source="Neural Opaque/Offline~/results/L48/gpu/aligned.bin",
                  sha256=hashlib.sha256((p0.L48/"aligned.bin").read_bytes()).hexdigest(),
                  frames=FRAMES, channels=CHANNELS, foreground=[len(x) for _,x in frames],
                  evaluation_pixels=8192, evaluation_seed=101, train_frames=[0,1],
                  train_controls=TRAIN.tolist(), test_controls=MIX.tolist(), inside=INSIDE.tolist(),
                  groups={name: ids for name,(ids,_) in GROUPS.items()} | {"palette_swap":[2,3]},
                  controls=["shadow_area","shadow_density","mark_opacity"],
                  width=WIDTH, steps=STEPS, seeds=p0.SEEDS, styles=STYLES, results={})
    weights = {}
    for style in STYLES:
        results = {m:[] for m in METHODS}
        weights[style] = []
        for seed in p0.SEEDS:
            models = train(style, train_x, seed)
            weights[style].append([[p.tolist() for p in model] for model in models])
            for mode, model in zip(METHODS, models):
                results[mode].append(assess(style,mode,model,samples))
            print(style, seed, [round(100*float(results[m][-1]["light_mix"]),2) for m in METHODS],
                  flush=True)
        report["results"][style] = results
    for name, data in (("report",report),("weights",weights)):
        (OUT/(name+".json")).write_text(json.dumps(data, ensure_ascii=False,
            indent=2 if name=="report" else None, allow_nan=False)+"\n", encoding="utf8")


if __name__ == "__main__":
    run()
