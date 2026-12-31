"""Check Unity's three L1 variants, independently hold out directions, and build the report."""
import html
import json
import numpy as np
import torch
from compare import SLICES, leaf_inputs, load_network, png, sweep_inputs
from l0 import SEED, metrics, predict, samples, weight_id
from l1 import OUT, WEIGHTS, bake, lookup, reference

GPU = OUT / "gpu"
NAMES = ("reference", "network", "lut")


def readback(name, shape):
    path = GPU / (name + ".bin")
    sources = [WEIGHTS, *(WEIGHTS.parent / f for f in (
        "ThinInputs.hlsl", "ThinForward.hlsl", "TwoFlux.hlsl", "LayeredTransport.hlsl", "LayeredSheet.shader"))]
    if path.stat().st_mtime < max(p.stat().st_mtime for p in sources):
        raise ValueError("Refresh L1 readbacks after editing the material")
    pixels = torch.from_numpy(np.fromfile(path, "<f4").reshape(*shape, 4))
    if not torch.isfinite(pixels).all() or (name == "sweep" and not (pixels[..., 3] == 1).all()):
        raise ValueError(f"Invalid {name} capture")
    return pixels[..., :3]


def timings():
    raw = (GPU / "timing.csv").read_text(encoding="utf-8")
    a = np.loadtxt(raw.splitlines(), delimiter=",", skiprows=1).reshape(6, 3, 12, 7)
    assert np.isfinite(a).all() and (a[..., 4] > 0).all() and (a[..., 5] >= a[..., 4]).all()
    assert np.all(a[..., 0] == np.arange(6)[:, None, None])
    assert np.all(a[..., 1] == np.arange(3)[None, :, None]) and np.all(a[..., 3] == np.arange(12))
    assert len(set(map(tuple, a[:, :, 0, 2]))) == 6
    result = {}
    for i, name in enumerate(NAMES):
        mode = a[a[..., 2] == i].reshape(6, 12, 7)
        assert (mode[..., 6] > 0).all() and np.all(mode[..., 0] == np.arange(6)[:, None])
        ms = mode[..., 5]
        result[name] = dict(blocks=np.median(ms, axis=1).tolist(), median=float(np.median(ms)),
                            p95=float(np.percentile(ms, 95)), center=float(np.median(mode[..., 6])))
    for name in NAMES[1:]:
        result[name]["delta_pct"] = (100*(np.array(result[name]["blocks"])/result["reference"]["blocks"]-1)).tolist()
    (OUT / "timing.csv").write_text(raw, encoding="utf-8", newline="\n")
    return result


def panel(values, mask, note):
    ref, network, lut = values
    stats = [metrics(y[mask], ref[mask]) for y in (network, lut)]
    figures = []
    for j, (y, label) in enumerate(zip(values, ["三层解析", "MLP · 16 × 16", "LUT · 8 × 12"])):
        err = "" if j == 0 else f' data-error="{png((y-ref).abs()*20, mask)}"'
        detail = "" if j == 0 else f"　{stats[j-1]['nrmse']:.2%}"
        figures.append(f'<figure><img alt="{label}" src="{png(y, mask)}"{err}><figcaption>{label}{detail}</figcaption></figure>')
    return f'<section hidden><div class="grid">{"".join(figures)}</div><p>{note}</p></section>'


def publish(fit, report, panels):
    page = (OUT.parents[1] / "viewer_l1.html").read_text(encoding="utf-8")
    page = page.replace("{{style}}", (OUT.parents[1] / "viewer.css").read_text(encoding="utf-8"))
    rows = ""
    for key, title in [("network", "MLP · 419 个参数"), ("lut", "非均匀 LUT · 768 B"), ("no_feedback", "关闭层间反复散射")]:
        cells = "".join(f"<td>{fit[key][group]['nrmse']:.2%}</td>" for group in ("full", "front", "back", "depth_gap", "grazing"))
        rows += f"<tr><td>{title}</td>{cells}</tr>"
    wall = ""
    for key, title in zip(NAMES, ["解析", "MLP", "LUT"]):
        v = report["timing"][key]
        blocks = "".join(f"<td>{x:.3f}</td>" for x in v["blocks"])
        wall += f"<tr><td>{title}</td>{blocks}<td>{v['median']:.3f}</td><td>{v['p95']:.3f}</td></tr>"
    values = dict(buttons="".join(f"<button>{name}</button>" for name in panels), panels="".join(panels.values()),
                  rows=rows, wall=wall, device=html.escape(report["device"]+" / "+report["pipeline"]),
                  parity=f"{report['parity']['network']['maximum']:.2e}",
                  nn=f"{report['fresh']['network']['nrmse']:.2%}", lut=f"{report['fresh']['lut']['nrmse']:.2%}",
                  uniform=f"{fit['lut_sizes']['768']['nrmse']:.2%}")
    for key, value in values.items():
        page = page.replace("{{"+key+"}}", value)
    (OUT / "compare.html").write_text(page, encoding="utf-8")


@torch.no_grad()
def main():
    fit = json.loads((OUT / "fit.json").read_text(encoding="utf-8"))
    assert weight_id(WEIGHTS) == fit["weights_sha256"]
    net = load_network(WEIGHTS)
    atlas = bake(warp=True)
    assert (OUT / "transport.rgba16").read_bytes() == atlas.numpy().tobytes()
    texture = (WEIGHTS.parent / "LayerFlux.asset").read_text(encoding="utf-8")
    assert bytes.fromhex(texture.split("_typelessdata: ")[1].splitlines()[0]) == atlas.numpy().tobytes()
    def run(x):
        return torch.stack([reference(x), predict(net, x), lookup(x, atlas, True)])

    fresh = run(samples(131072, SEED+2))
    sweep = readback("sweep", (3, 3, 128, 256)).transpose(0, 1)
    sphere = readback("sphere", (3, 256, 256))
    cpu = run(sweep_inputs())
    report = dict(device=(GPU / "device.txt").read_text(), pipeline=(GPU / "pipeline.txt").read_text(),
                  weights_sha256=weight_id(WEIGHTS), timing=timings(), fresh_seed=SEED+2,
                  parity={k: metrics(sweep[i], cpu[i]) for i, k in enumerate(NAMES)})
    for key, values in [("fresh", fresh), ("sweep", sweep), ("sphere", sphere)]:
        report[key] = {k: metrics(values[i], values[0]) for i, k in enumerate(NAMES) if i}
        print(key, {k: round(v["nrmse"]*100, 4) for k, v in report[key].items()})
        assert all(0 < v["nrmse"] < 0.03 for v in report[key].values())
    assert sphere[0].max() > 0.1 and fit["network"]["depth_gap"]["nrmse"] < 0.03
    for k, tolerance in zip(NAMES, (1e-5, 1e-5, 0.002)):
        assert report["parity"][k]["maximum"] < tolerance
    (OUT / "gpu.json").write_text(json.dumps(report, indent=2)+"\n", encoding="utf-8")
    panels = {"Unity 球体": panel(sphere.flip(1), torch.ones_like(sphere[0, ..., 0], dtype=torch.bool),
                               "URP 正交相机与单方向光。光学厚度固定为 1，色素浓度 0.7，观察正背面过渡。")}
    for title, angle in [("叶片 · 背光", 145), ("叶片 · 侧光", 84), ("叶片 · 正光", 32)]:
        x, mask = leaf_inputs(angle)
        panels[title] = panel(run(x), mask, f"离线程序叶片，光源角 {angle}°。厚度随叶脉与叶肉变化。")
    for idx, (v, phi, p) in enumerate(SLICES):
        panels[f"GPU · 色素 {p:g}"] = panel(sweep[:, idx].flip(1), torch.ones_like(sweep[0, idx, ..., 0], dtype=torch.bool),
            f"Unity Forward 参数扫描。N·V = {v:g}，相对方位 {phi:g} rad。横轴 N·L 从 −1 到 1，纵轴光学厚度自下而上从 0 到 2。")
    publish(fit, report, panels)


if __name__ == "__main__":
    main()
