"""Verify the exported constants against Unity readbacks and publish an offline viewer."""
import base64
import html
import io
import json
import re
import numpy as np
from PIL import Image
import torch
from torch import nn
from l0 import OUT, WEIGHTS, directions, metrics, predict, reference, samples, weight_id

SLICES = [(0.75, 1, 0.7), (0.1, 3, 1), (1, 0, 0)]


def load_network(path=WEIGHTS, outputs=3, features=5, hidden=16):
    # Each group in L0Weights starts with its bias followed by one vector per input.
    values = re.findall(r"-?\d\.\d+e[+-]\d+", path.read_text(encoding="utf-8"))
    flat = torch.tensor(list(map(float, values)))
    net = nn.Sequential(nn.Linear(features, hidden), nn.ReLU(), nn.Linear(hidden, hidden), nn.ReLU(), nn.Linear(hidden, outputs))
    if len(flat) != sum(p.numel() for p in net.parameters()) or not torch.equal(flat.half().float(), flat):
        raise ValueError("Unexpected weight count or precision")
    for layer in net[::2]:
        width = min(outputs, 3) if layer is net[-1] else 4
        size = (layer.in_features+1)*layer.out_features
        rows = flat[:size].view(-1, layer.in_features+1, width).transpose(1, 2).reshape(layer.out_features, -1)
        layer.bias.copy_(rows[:, 0])
        layer.weight.copy_(rows[:, 1:])
        flat = flat[size:]
    return net


def sweep_inputs():
    t, mu = torch.meshgrid((torch.arange(128)+0.5)/64, (torch.arange(256)+0.5)/128-1, indexing="ij")
    return torch.stack([directions(mu, torch.full_like(t, v), torch.full_like(t, phi), t, torch.full_like(t, p))
                        for v, phi, p in SLICES])


def verify(net):
    folder = OUT / "gpu"
    binary = folder / "sweep.bin"
    sources = [WEIGHTS, *(WEIGHTS.parent / name for name in (
        "ThinInputs.hlsl", "ThinForward.hlsl", "NeuralThinLayer.hlsl", "NeuralThinLayer.shader"))]
    if binary.stat().st_mtime < max(p.stat().st_mtime for p in sources):
        raise RuntimeError("Refresh Unity readbacks after exporting weights")
    gpu = torch.from_numpy(np.fromfile(binary, "<f4").reshape(3, 2, 128, 256, 4))
    if not (gpu[..., 3] == 1).all():
        raise ValueError("Incomplete readback")
    gpu = gpu[..., :3]
    x = sweep_inputs()
    result = dict(device=(folder / "device.txt").read_text(encoding="utf-8"), weights_sha256=weight_id(),
                  count=x[..., 0].numel(), reference=metrics(gpu[:, 0], reference(x)),
                  exported=metrics(gpu[:, 1], predict(net, x)), fit=metrics(gpu[:, 1], gpu[:, 0]))
    for name in ("reference", "exported"):
        if result[name]["maximum"] > 1e-5:
            raise RuntimeError(f"{name} CPU/GPU mismatch: {result[name]}")
    return gpu, result


def leaf_inputs(angle):
    # Procedural stress case only. Surface ridges and veins modulate normal and optical depth.
    y, x = torch.meshgrid(torch.linspace(-1, 1, 256), torch.linspace(-1, 1, 384), indexing="ij")
    u = 0.99*x + 0.20*y
    v = y - 0.34*x + 0.1*(1-u.square())
    width = 0.66*(1-(u/0.93).square()).relu().pow(0.84)*(1-0.24*u)
    side = v.abs()/(width+0.001)
    mask = (width > 0) & (side < 1)
    rib = torch.exp(-4000*v.square())
    veins = torch.exp(-180*((u-0.58*v.abs()-0.25*v.square())*5.2+0.5).remainder(1).sub(0.5).square())
    detail = torch.sin(150*u-60*v.abs())*torch.cos(95*v+30*u)
    depth = (0.88-0.55*side+0.1*u+0.80*rib+0.29*veins+0.025*detail).clamp(0.1, 2)
    p = (0.86-0.32*rib-0.13*veins+0.05*detail).clamp(0, 1)
    normal = torch.stack((0.34*u+0.08*torch.sin(11*v), 0.82*v+0.24*torch.tanh(18*v), torch.ones_like(x)), -1)
    normal = nn.functional.normalize(normal, dim=-1)
    theta = np.deg2rad(angle)
    light = torch.tensor([np.sin(theta)*0.6, np.sin(theta)*0.8, np.cos(theta)], dtype=torch.float32)
    inputs = torch.stack((normal @ light, normal[..., 2], light[2].expand_as(x), depth, p), -1)
    return inputs, mask


def leaf(net, angle):
    inputs, mask = leaf_inputs(angle)
    pair = torch.stack([reference(inputs), predict(net, inputs)])
    return pair, mask


def png(data, mask):
    values = data.clamp(0, 1).numpy()
    rgb = np.where(values <= 0.0031308, 12.92*values, 1.055*values**(1/2.4)-0.055)
    pixels = np.round(255*rgb).astype(np.uint8)
    pixels[~mask.numpy()] = [18, 24, 30]
    buffer = io.BytesIO()
    Image.fromarray(pixels).save(buffer, format="PNG")
    return "data:image/png;base64," + base64.b64encode(buffer.getvalue()).decode("ascii")


def panel(pair, mask, info):
    a, b = pair
    err = metrics(b[mask], a[mask])
    images = "".join(f'<figure><img alt="{name}" src="{png(data, mask)}"><figcaption>{name}</figcaption></figure>'
                     for name, data in [("解析参考", a), ("MLP · 16 × 16", b), ("绝对误差 × 20", (a-b).abs()*20)])
    return f"""<section hidden><div class="grid">{images}</div><p>{info}</p>
    <p>当前区域 NRMSE　<b>{err['nrmse']:.2%}</b>　　P99　<b>{err['p99']:.5f}</b>　　最大绝对误差　<b>{err['maximum']:.5f}</b></p></section>"""


@torch.no_grad()
def main():
    fit = json.loads((OUT / "fit.json").read_text(encoding="utf-8"))
    if fit["weights_sha256"] != weight_id():
        raise RuntimeError("Weights do not match fit.json")
    net = load_network()
    test = samples(fit["tests"]["random"], fit["seed"]+1)
    check = metrics(predict(net, test), reference(test))["nrmse"]
    if abs(check - fit["models"]["16"]["random"]["nrmse"]) > 1e-6:
        raise RuntimeError("Export drift")
    gpu, result = verify(net)
    sphere = torch.from_numpy(np.fromfile(OUT / "gpu/sphere.bin", "<f4").reshape(2, 256, 256, 4))[..., :3]
    result["sphere"] = metrics(sphere[1], sphere[0])
    if sphere[0].amax() < 0.1 or result["sphere"]["rmse"] < 1e-6 or result["sphere"]["nrmse"] > 0.03:
        raise RuntimeError(f"Invalid sphere capture: {result['sphere']}")
    print(json.dumps(result, indent=2))
    (OUT / "gpu.json").write_text(json.dumps(result, indent=2)+"\n", encoding="utf-8")
    tabs = ["Unity · 球体"]
    panels = [panel(sphere.flip(1), torch.ones_like(sphere[0, ..., 0], dtype=torch.bool),
                    "Unity 预览场景　正交相机，单方向光，光学厚度 1，色素 0.7。球面用于检查角度变化，厚度不随弦长改变。")]
    for name, angle in [("叶片 · 背光", 145), ("叶片 · 侧光", 84), ("叶片 · 正光", 32)]:
        tabs.append(name)
        panels.append(panel(*leaf(net, angle), f"离线合成叶片　光源角 {angle}°　叶脉与叶肉使用不同的厚度和色素浓度。"))
    for pair, (v, phi, p) in zip(gpu, SLICES):
        tabs.append(f"GPU · 色素 {p:g}")
        panels.append(panel(pair.flip(1), torch.ones_like(pair[0, ..., 0], dtype=torch.bool),
                            f"Unity 读回　N·V = {v:g}　相对方位 {phi:g} rad　横轴 N·L 从 −1 到 1，纵轴光学厚度自下而上从 0 到 2。"))
    rows = ""
    for width, m in fit["models"].items():
        cells = "".join(f"<td>{m[key]['nrmse']:.2%}</td>" for key in ("random","front","back","depth_gap","grazing"))
        rows += f"<tr><td>5 → {width} → {width} → 3</td><td>{m['parameters']}</td>{cells}</tr>"
    page = (OUT.parent / "viewer.html").read_text(encoding="utf-8")
    page = page.replace("{{style}}", (OUT.parent / "viewer.css").read_text(encoding="utf-8").strip())
    values = dict(buttons="".join(f"<button>{name}</button>" for name in tabs), panels="".join(panels),
                  rows=rows, device=html.escape(result["device"]), gpu=f"{result['fit']['nrmse']:.2%}",
                  parity=f"{result['exported']['maximum']:.2e}", score=f"{check:.2%}")
    for key, value in values.items():
        page = page.replace("{{"+key+"}}", value)
    (OUT / "compare.html").write_text(page, encoding="utf-8")
    if max(check, result["fit"]["nrmse"], fit["models"]["16"]["depth_gap"]["nrmse"]) > 0.03:
        raise RuntimeError("L0 fit exceeds the 3% acceptance threshold")


if __name__ == "__main__":
    main()
