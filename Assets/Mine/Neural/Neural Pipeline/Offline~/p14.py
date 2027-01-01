"""P1.4. Cross input evidence with the representation of the enhanced image."""
import json
import p0
import numpy as np
from scipy.ndimage import uniform_filter
import p12
import p13

OUT = p13.HERE/"results/P14"
WEIGHTS = OUT/"weights.json"
# Columns in the common training tensor. Pack only active inputs in each MLP.
RGB = [0, 1, 2]
SURFACE = list(range(3, 17))
JOINT = RGB + SURFACE
DIRECT = [4, *range(11, 17)]  # P1.3 direct and six material classes
SPECS = {
    "A": (RGB, "affine"), "B": (RGB, "delta"), "C": (RGB, "color"),
    "I": (SURFACE, "affine"), "D": (SURFACE, "delta"), "J": (SURFACE, "color"),
    "K": (JOINT, "affine"), "E": (JOINT, "delta"), "F": (JOINT, "color"),
    "G": (list(range(23)), "delta"),
    "L": (DIRECT, "delta"), "M": (RGB+DIRECT, "delta"),
}
RADII = [1, 4]
HUBER = .10


def design(f):
    # White outside the silhouette, matching the input plates. No teacher samples.
    image = np.ones((*f.mask.shape, 3), "f")
    image[f.mask] = f.rgb
    means = [uniform_filter(image, (2*r+1, 2*r+1, 1), mode="nearest")[f.mask] for r in RADII]
    return np.column_stack((f.rgb, f.x, *means))


def candidate(head, raw, rgb):
    if head == "color":
        return raw
    if head == "delta":
        return rgb + raw
    assert head == "affine"
    matrix = raw.reshape(-1, 3, 4)
    return rgb + (matrix[:, :, :3] * rgb[:, None, :]).sum(2) + matrix[:, :, 3]


def derivative(head, raw, rgb, target):
    # Huber on the unclipped linear image. No division by a near-black forward value.
    g = np.clip(candidate(head, raw, rgb) - target, -HUBER, HUBER)
    if head != "affine":
        return g
    basis = np.column_stack((rgb, np.ones(len(rgb), "f")))
    return (g[:, :, None] * basis[:, None, :]).reshape(-1, 12)


def contract():
    return dict(inputs=["r","g","b",*p12.FEATURES,"r3","g3","b3","r9","g9","b9"],
                specs={k:list(v) for k,v in SPECS.items()}, radii=RADII, huber=HUBER,
                sources=p13.sources(), seeds=list(p0.SEEDS), width=p12.WIDTH, steps=p12.STEPS)


def train():
    OUT.mkdir(exist_ok=True)
    data = np.vstack([np.column_stack((design(f)[ix], f.truth[ix]))
                      for f, ix in p13.training_samples()])
    assert data.shape == (9*16384, 26) and np.isfinite(data).all()
    models = {}
    for key, (columns, head) in SPECS.items():
        x = np.ascontiguousarray(data[:, columns])
        # fit uses the target width for the final layer. Pair indices stay identical.
        target = np.zeros((len(x), 12 if head == "affine" else 3), "f")
        target[:, :3] = data[:, -3:]

        def gradient(raw, t, ids):
            return derivative(head, raw, data[ids, :3], t[:, :3])

        models[key] = []
        for seed in p0.SEEDS:
            net = p0.fit(x, target, seed, width=p12.WIDTH, steps=p12.STEPS, gradient=gradient)
            models[key].append([a.tolist() for a in net])
        print("Fit", key, flush=True)
    WEIGHTS.write_text(json.dumps(dict(contract=contract(), models=models), allow_nan=False), encoding="utf8")


def load():
    payload = json.loads(WEIGHTS.read_text(encoding="utf8"))
    assert payload["contract"] == contract() and list(payload["models"]) == list(SPECS)
    models = {k:[[np.asarray(a, "f") for a in net] for net in nets]
              for k,nets in payload["models"].items()}
    models["H"] = p13.load()["direct"]
    assert all(len(v) == len(p0.SEEDS) for v in models.values())
    return {"forward":[None], **models}


def predict(f, x, key, net):
    if key == "forward":
        return f.rgb
    if key == "H":
        return p13.predict(f, "direct", net)
    columns, head = SPECS[key]
    raw = p0.infer(x[:, columns], net)
    return np.clip(candidate(head, raw, f.rgb), 0, 1)


def mix(rgb, result, strength):
    if strength == 0:
        return rgb
    if strength == 1:
        return result
    return rgb + strength * (result-rgb)


if __name__ == "__main__":
    train()
