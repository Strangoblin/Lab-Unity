"""P0. Single-frame information tests on Lab forward captures, no Editor changes."""
import hashlib
import json
import os
from pathlib import Path

os.environ["OPENBLAS_NUM_THREADS"] = "1"
import numpy as np
from scipy.ndimage import uniform_filter, map_coordinates

ROOT = Path(__file__).resolve().parents[2]
HERE = Path(__file__).resolve().parent
OUT = HERE / "results/P0"
L48 = ROOT / "Neural Opaque/Offline~/results/L48/gpu"
T4 = ROOT / "Neural Transparent/Offline~/results/T4"
SEEDS = (17, 31, 53)


def read(path, *shape):
    frame = np.fromfile(path, "<f4").reshape(*shape, 4)
    assert np.isfinite(frame).all() and (frame[..., 3] == 1).all()
    return frame[..., :3].copy()


def collision(path):
    # Same front depth and transmission at every receiver distance. The mean
    # minimizes squared error for any predictor blind to the distance.
    with np.load(path) as d:
        y = d["cmaps"].astype(float)
        mask = d["sd"] < .995
        assert y.shape == (4, *d["sc"].shape) == (4, 96, 96, 3)
        best = y.mean(0)
        err = (y - best) ** 2
        result = dict(dz=d["dz"].tolist(), full=np.sqrt(err.sum() / (y*y).sum()),
                      shadow=np.sqrt(err[:, mask].sum() / (y[:, mask]**2).sum()))
        return result, (d["sc"], best, *y)


def data():
    # Same frame indices as compare_l48.forward and compare_t4; split by
    # lighting direction / material / camera before sampling pixels.
    a = read(L48 / "aligned.bin", 5, 5, 384, 384)[1:]
    assert (a[:, (1, 3)] >= 0).all()
    yield "style", ["15°", "60°", "110°", "155°"], 2, a[:, 1], a[:, 3], a[:, 0]
    m = read(T4 / "gpu/materials.bin", 6, 3, 256, 256)
    h = read(T4 / "gpu/height_sweep.bin", 4, 2, 256, 256)
    frames = np.concatenate((m[:, 1:], h))
    assert (frames >= 0).all()
    labels = ["泡膜", "油膜", "磨砂", "紫晶", "冰晶", "镀膜",
              "紫晶 Y=0.65", "紫晶 Y=1.05", "紫晶 Y=1.55", "紫晶 Y=2.15"]
    yield "caustic", labels, 4, frames[:, 0], frames[:, 1], None


def features(x, kind, guide):
    f = [np.log1p(x)]
    if kind == "local":
        for width in (3, 9):
            f.append(uniform_filter(f[0], (1, width, width, 1)))
    if kind == "geometry":
        f.append(guide)
    return np.concatenate(f, axis=-1)


def fit(x, y, seed, *, width=16, steps=1200, gradient=None):
    """Two ReLU layers. A custom loss returns the gradient w.r.t. raw output."""
    rng = np.random.default_rng(seed)
    params = []
    for a, b in ((x.shape[1], width), (width, width), (width, y.shape[1])):
        params.extend([(rng.standard_normal((a, b)) * np.sqrt(1/a)).astype('f'),
                       np.zeros(b, 'f')])
    w, b, v, c, u, d = params
    m, s = [[np.zeros_like(p) for p in params] for _ in range(2)]
    indices = np.random.default_rng(seed)
    for t in range(1, steps+1):
        idx = indices.integers(len(x), size=512)
        a = x[idx]
        h = np.maximum(a @ w + b, 0)
        k = np.maximum(h @ v + c, 0)
        raw = k @ u + d
        e = (raw-y[idx] if gradient is None else gradient(raw, y[idx], idx)) / len(a)
        dk = (e @ u.T) * (k > 0)
        dh = (dk @ v.T) * (h > 0)
        grads = (a.T @ dh, dh.sum(0), h.T @ dk, dk.sum(0), k.T @ e, e.sum(0))
        lr = (.004 if t <= steps*3//4 else .001) * np.sqrt(1-.999**t) / (1-.9**t)
        for i, (p, g) in enumerate(zip(params, grads)):
            m[i] = .9*m[i] + .1*g
            s[i] = .999*s[i] + .001*g*g
            p -= lr*m[i] / (np.sqrt(s[i]) + 1e-8)
    return params


def infer(z, params):
    w, b, v, c, u, d = params
    return np.maximum(np.maximum(z @ w + b, 0) @ v + c, 0) @ u + d


def compressed(mu):
    return mu / np.sqrt(.04 + .96*mu**2)


def shade(mu, u):
    # compare_l48.sphere_lut, nominal curvature of the diameter-one sphere.
    lut = np.fromfile(L48/"aligned-lut.bin", "<f2").reshape(128, 128, 4)[..., :3].astype('f')
    row = .3 * (len(lut)-1)
    line = lut[int(row)] + (row % 1)*(lut[int(row)+1] - lut[int(row)])
    coord = (.5 + .5*np.clip(u, 0, 1)) * (len(line)-1)
    idx = np.minimum(coord.astype(int), len(line)-2)
    rgb = line[idx] + (coord-idx)[..., None]*(line[idx+1]-line[idx])
    return np.where((mu > 0)[..., None], rgb, 0).astype('f')


def parameter_predictions(mu, count):
    train = mu[:count].reshape(-1, 1)
    teacher = compressed(train)
    test = mu[count:]
    for seed in SEEDS:
        params = fit(train, teacher, seed)
        yield shade(test, infer(test[..., None], params)[..., 0])


def interpolate(src, stride, oy, ox):
    # Point samples only. No area filter that would peek at missing pixels.
    yy, xx = np.indices(src.shape[1:3], dtype='f')
    uv = ((yy-oy)/stride, (xx-ox)/stride)
    samples = src[:, oy::stride, ox::stride]
    out = np.empty_like(src)
    for i, frame in enumerate(samples):
        for j in range(3):
            out[i, ..., j] = map_coordinates(frame[..., j], uv, order=1, mode='nearest')
    np.testing.assert_allclose(out[:, oy::stride, ox::stride], samples, atol=1e-6)
    return out


def metrics(x, y, p):
    assert np.isfinite(p).all()
    err = (p.astype(float)-y)**2
    energy = np.sum(y.astype(float)**2)
    delta = np.sum((x.astype(float)-y)**2)
    quiet = np.max(np.abs(x-y), -1) < .002
    return dict(frame=float(np.sqrt(err.sum()/energy)),
                relative_to_identity=float(np.sqrt(err.sum()/delta)),
                quiet_rmse=float(np.sqrt(err[quiet].mean())))


def sparse_features(x, y, oy, ox):
    # Only one known correction per 2x2. Train to refine bilinear interpolation.
    d = interpolate(y-x, 2, oy, ox)
    avg = uniform_filter(d, (1, 3, 3, 1))
    scale = uniform_filter(np.abs(d), (1, 3, 3, 1)).max(-1, keepdims=True)
    scale = np.where(scale > 1e-5, scale, 0)
    z = np.concatenate([np.log1p(x), d, avg, scale], axis=-1)
    scale[:, oy::2, ox::2] = 0
    return z, d, scale


def refine(x, y, count, linear=False):
    train_x, train_y = [], []
    for oy in range(2):
        for ox in range(2):
            z, d, scale = sparse_features(x[:count], y[:count], oy, ox)
            valid = scale[..., 0] > 0
            train_x.append(z[valid])
            corr = (y[:count]-x[:count]-d)[valid] / scale[valid]
            train_y.append(np.clip(corr, -1, 1))
    a, b = x[count:], y[count:]
    tx, ty = np.concatenate(train_x), np.concatenate(train_y)
    for seed in ([None] if linear else SEEDS):
        if linear:
            weights = np.linalg.lstsq(np.column_stack([tx, np.ones(len(tx))]), ty, rcond=None)[0]
        else:
            params = fit(tx, ty, seed)
        for oy in range(2):
            for ox in range(2):
                z, d, scale = sparse_features(a, b, oy, ox)
                correction = z @ weights[:-1] + weights[-1] if linear else infer(z, params)
                pred = np.maximum(a + d + scale*np.clip(correction, -1, 1), 0)
                np.testing.assert_allclose(pred[:, oy::2, ox::2], b[:, oy::2, ox::2], atol=1e-5)
                yield pred


def evaluate(labels, count, x, y, guide):
    a, b = x[count:], y[count:]
    shots = {"forward": a, "target": b}
    rows = {}

    def record(key, preds):
        trials = []
        for pred in preds:
            if not trials:
                shots[key] = pred
            trials.append(metrics(a, b, pred))
        rows[key] = dict(trials=trials, per_frame=[
            metrics(u, v, p) for u, v, p in zip(a, b, shots[key])])
        print(key, np.round([100*t["relative_to_identity"] for t in trials], 2))

    record("forward", [a])
    for key, kind in (("cover", "rgb"), ("delta", "rgb"), ("local", "local"),
                      ("geometry", "geometry")):
        if guide is None and kind == "geometry":
            continue
        f = features(x, kind, guide)
        z = f[:count].reshape(-1, f.shape[-1])
        target = np.log1p(y[:count])
        if key != "cover":
            target -= np.log1p(x[:count])
        def predictions():
            for seed in SEEDS:
                params = fit(z, target.reshape(-1, 3), seed)
                pred = infer(f[count:], params)
                if key != "cover":
                    pred += np.log1p(a)
                yield np.maximum(np.expm1(pred), 0)
        record(key, predictions())
    if guide is not None:
        mu = guide[..., 0]
        test = mu[count:]
        record("parameter", parameter_predictions(mu, count))
        record("analytic", [shade(test, compressed(test))])
    for stride in (4, 2):
        for residual in (False, True):
            def samples():
                for oy in range(stride):
                    for ox in range(stride):
                        pred = interpolate(b-a if residual else b, stride, oy, ox)
                        yield np.maximum(pred+a, 0) if residual else pred
            record(("sparse" if residual else "replace")+str(stride), samples())
    record("linear", refine(x, y, count, linear=True))
    record("refine", refine(x, y, count))
    return dict(train=labels[:count], test=labels[count:], rows=rows), shots


def run():
    from viewer import publish
    paths = [L48/"aligned.bin", L48/"aligned-lut.bin", T4/"gpu/materials.bin", T4/"gpu/height_sweep.bin",
             T4/"photon_val_strip.npz"]
    if (T4/"gpu/photon_val_strip.npz").exists():
        paths[-1] = T4/"gpu/photon_val_strip.npz"
    for path in paths:
        if not path.is_file():
            raise FileNotFoundError(f"{path} — see README.md for capture steps")
    report = dict(seeds=SEEDS, sha256={p.relative_to(ROOT).as_posix():
                  hashlib.sha256(p.read_bytes()).hexdigest() for p in paths})
    report["collision"], strip = collision(paths[-1])
    print(report["collision"])
    images = {}
    for key, *args in data():
        report[key], images[key] = evaluate(*args)
    OUT.mkdir(parents=True, exist_ok=True)
    (OUT/"report.json").write_text(json.dumps(report, ensure_ascii=False, indent=2,
                                               allow_nan=False)+"\n", encoding="utf8")
    publish(OUT, report, strip, images)


if __name__ == "__main__":
    run()
