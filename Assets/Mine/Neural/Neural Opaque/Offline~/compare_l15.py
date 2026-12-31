"""Verify all nine controls on the GPU, then pack the live HTML viewer."""
import json
import html
import numpy as np
import torch
from compare import load_network, png
from l0 import metrics, weight_id
from l15 import PARAMS, OUT, WEIGHTS, bake, fixtures, evaluate

GPU = OUT / "gpu"
OFFLINE = OUT.parents[1]
NAMES = ("reference", "network", "lut")


def grid(controls):
    v, mu = torch.meshgrid((torch.arange(64)+0.5)/64, (torch.arange(128)+0.5)/64-1, indexing="ij")
    lv = mu*v+((1-mu**2)*(1-v**2)).sqrt()*np.cos(2.6)
    angles = torch.stack((mu, v, lv), -1)
    face = torch.arange(2)[None, :, None, None, None]
    return torch.cat((angles.expand(len(controls), 2, -1, -1, -1),
                      controls[:, None, None, None, :].expand(-1, 2, 64, 128, -1),
                      face.expand(len(controls), 2, 64, 128, 1)), -1)


def readback(name, shape):
    raw = GPU / (name+".bin")
    sources = [WEIGHTS, *(WEIGHTS.parent / name for name in (
        "ThinInputs.hlsl", "ThinForward.hlsl", "TwoFlux.hlsl", "VariableTransport.hlsl", "VariableSheet.shader"))]
    if raw.stat().st_mtime < max(p.stat().st_mtime for p in sources):
        raise RuntimeError("Refresh L1.5 in Unity")
    y = torch.from_numpy(np.fromfile(raw, "<f4").reshape(*shape, 4))
    assert torch.isfinite(y).all() and y[..., :3].max() > 0.1
    if name == "sweep":
        assert (y[..., 3] == 1).all()
    return y[..., :3]


def check_controls(sweep):
    delta = {}
    for j, (key, *_) in enumerate(PARAMS):
        diff = (sweep[2*j+1, :, 0]-sweep[2*j+2, :, 0]).abs().mean(dim=(0, 2, 3, 4))
        assert (diff > 1e-4).all(), key
        delta[key] = diff.tolist()
    # Flipping a reciprocal sheet leaves transmission unchanged, but changes reflection.
    change = (sweep[0, 0, 1]-sweep[0, 1, 1]).abs()
    assert change[:, :, :64].max() < 1e-6
    assert (change[:, :, 64:].mean((1, 2, 3)) > 1e-4).all()
    assert torch.equal(sweep[15, :, 1], sweep[16, :, 1])  # No roughness in the body-only output.
    return delta


def publish(fit, result, net, atlas, sphere):
    layers = [torch.cat((l.bias[:, None], l.weight), dim=1).flatten().tolist() for l in net[::2]]
    model = dict(layers=layers, lut=atlas.flatten().tolist(), params=PARAMS)
    pictures = "".join(f'<img alt="{name}" src="{png(y, torch.ones_like(y[..., 0], dtype=torch.bool))}">'
                       for name, y in zip(NAMES, sphere.flip(1)))
    rows = ""
    for label, data in [("独立样本 · 介质", fit["body"]), ("留出厚度 · 介质", fit["body"]),
                        ("GPU 扫描 · 介质", result["body"]), ("GPU 扫描 · 含高光", result["lit"]),
                        ("Unity 球体 · 含高光", result["sphere"])]:
        rows += f"<tr><td>{label}</td>"
        for method in NAMES[1:]:
            m = data[method]
            if data is fit["body"]:
                m = m["gap" if label.startswith("留出") else "full"]
            rows += f'<td>{m["nrmse"]:.2%}</td>'
        rows += "</tr>"
    page = (OFFLINE / "viewer_l15.html").read_text(encoding="utf-8")
    for key, value in dict(model=json.dumps(model, ensure_ascii=False, separators=(",", ":")),
                           evaluator=(OFFLINE / "variable.js").read_text(encoding="utf-8"),
                           device=html.escape(result["device"]), pictures=pictures, rows=rows).items():
        page = page.replace("{{"+key+"}}", value)
    (OUT / "compare.html").write_text(page, encoding="utf-8")


@torch.no_grad()
def main():
    fit = json.loads((OUT / "fit.json").read_text(encoding="utf-8"))
    assert fit["weights_sha256"] == weight_id(WEIGHTS)
    net = load_network(WEIGHTS, 6)
    atlas = bake()
    data = atlas.numpy().tobytes()
    assert (OUT / "core.rg16").read_bytes() == data
    asset = (WEIGHTS.parent / "CoreFlux.asset").read_text(encoding="utf-8")
    assert bytes.fromhex(asset.split("_typelessdata: ")[1].splitlines()[0]) == data
    controls = torch.tensor(fixtures(), dtype=torch.float32)
    assert (OUT / "controls.f32").read_bytes() == controls.numpy().tobytes()
    sweep = readback("sweep", (len(controls), 2, 2, 3, 64, 128))
    sphere = readback("sphere", (3, 256, 256))
    result = dict(device=(GPU / "device.txt").read_text(), weights_sha256=weight_id(WEIGHTS),
                  controls=check_controls(sweep), transmission_flip_max=float(
                      (sweep[:, 0, :, :, :, :64]-sweep[:, 1, :, :, :, :64]).abs().max()))
    assert result["transmission_flip_max"] < 1e-6
    body, lit = evaluate(grid(controls), net, atlas)
    for h, (label, values) in enumerate([("lit", lit), ("body", body)]):
        gpu = sweep[:, :, h].movedim(2, 0)
        result[label] = {}
        for i, name in enumerate(NAMES):
            error = metrics(gpu[i], values[i])
            assert error["maximum"] < (0.002 if i == 2 else (1e-5 if h else 0.0002))
            result[label][name] = dict(metrics(gpu[i], gpu[0]), parity=error)
    result["endpoints"] = [metrics(y[:, 1, 1], y[:, 1, 0])["nrmse"] for y in sweep]
    result["sphere"] = {name: metrics(sphere[i], sphere[0]) for i, name in enumerate(NAMES) if i}
    assert 0 < result["sphere"]["network"]["nrmse"] < 0.03
    assert max(result["endpoints"]) < 0.03 and result["body"]["lut"]["nrmse"] < 0.03
    (OUT / "gpu.json").write_text(json.dumps(result, indent=2)+"\n", encoding="utf-8")
    publish(fit, result, net, atlas, sphere)
    print("Controls:", len(result["controls"]), "Max fixture NRMSE:", max(result["endpoints"]))


if __name__ == "__main__":
    main()
