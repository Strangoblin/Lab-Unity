"""Validate the L2 shader on identical queries and on separately rendered mesh silhouettes."""
import html
import json
import torch
from compare import load_network, png
from l0 import metrics, weight_id
from l2 import WEIGHTS, datasets, features, predict, raw
from volume_cases import CACHE, OUT, SIDE, CASES, image_queries

WIDTHS = {"small": 16, "wide": 32}


def verify(fit, x, truth, slices):
    queries = raw("inference.bin", 4).view(2, len(x), 4)
    assert (queries[..., 3] == 1).all() and queries.isfinite().all()
    geometry = raw("meshes.bin", 4).view(len(CASES), 2, 2, SIDE, SIDE, 4)
    # Unity readback starts at bottom left, and the preview camera faces local -Z.
    geometry = geometry[..., :3].flip((3, 4))
    assert geometry.isfinite().all() and (geometry >= 0).all()
    for p in ("test.f32", "train.f32", "testA.trace", "testB.trace", "train.trace"):
        if (CACHE/p).stat().st_mtime > (OUT/"fit.json").stat().st_mtime:
            raise ValueError("Rebuild fit after refreshing traces")
    newest = max((WEIGHTS.parent / name).stat().st_mtime for name in (
        "VolumeL2.shader", "L2SmallWeights.hlsl", "L2Weights.hlsl", "EllipsoidTransport.hlsl"))
    if any((CACHE/f).stat().st_mtime < newest for f in ("inference.bin", "meshes.bin")):
        raise ValueError("Refresh Unity L2 check")
    _, z, prob = features(x)
    gpu = queries[..., :3]
    report = {}
    for i, (key, width) in enumerate(WIDTHS.items()):
        path = WEIGHTS if width == 32 else WEIGHTS.with_name("L2SmallWeights.hlsl")
        assert weight_id(path) == fit["models"][key]["weights_sha256"]
        cpu = predict(load_network(path, 3, 16, width), z, prob)
        parity = metrics(gpu[i], cpu)
        assert parity["maximum"] < 1e-5
        scores = [metrics(gpu[i, s], truth[s]) for s in slices]
        assert all(m["nrmse"] < 0.03 for m in scores[:2])
        report[key] = dict(parity=parity, scores=scores)
    return report, gpu, geometry


def render_frame(truth, pred):
    rgb = torch.tensor([0.2126, 0.7152, 0.0722])
    def image(x):
        return png(x, torch.ones((SIDE, SIDE), dtype=torch.bool))
    def line(x):
        return [round(v, 5) for v in (x[SIDE//2] @ rgb).tolist()]
    return dict(image=image(pred), line=line(pred), error=image((truth-pred).abs()*20),
                score=metrics(pred, truth)["nrmse"])


@torch.no_grad()
def main():
    fit = json.loads((OUT/"fit.json").read_text(encoding="utf-8"))
    x, a, b, slices = datasets()
    avg = (a+b)*0.5
    truth = avg[:, :3]
    report, gpu, geometry = verify(fit, x, truth, slices)
    matched = raw("matched.bin", 3)
    frames = []
    report["images"] = []
    for i, (title, axes, angle, yaw) in enumerate(CASES):
        _, mask = image_queries(CASES[i])
        s = slices[i+2]
        def raster(values):
            im = torch.zeros(SIDE, SIDE, 3)
            im[mask] = values[s]
            return im
        ref = raster(truth)
        comparison = dict(wide=geometry[i, 0, 1], small=geometry[i, 0, 0],
                          raw=geometry[i, 1, 1], direct=raster(avg[:, 4:7]),
                          local=raster(matched), pixel=raster(gpu[1]))
        scores = {k: metrics(im, ref) for k, im in comparison.items()}
        assert all(0 < scores[k]["nrmse"] < 0.05 for k in WIDTHS)
        summary = dict(title=title, axes=axes, angle=angle, yaw=yaw,
                       higher_green=float((ref[..., 1]-comparison["direct"][..., 1]).sum()/ref[..., 1].sum()),
                       noise=fit["noise"][i+2]["nrmse"])
        report["images"].append(dict(**summary, methods=scores))
        views = {k: render_frame(ref, im) for k, im in comparison.items()}
        frames.append(dict(**summary, reference=png(ref, torch.ones_like(mask)),
                           line=render_frame(ref, ref)["line"], views=views))
        print(title, {k: round(v["nrmse"]*100, 2) for k,v in scores.items()})
    (OUT/"gpu.json").write_text(json.dumps(report, indent=2, ensure_ascii=False)+"\n", encoding="utf-8")
    rows = ""
    for name, cost, data in [
        ("仅单次散射", "—", fit["single"]),
        ("局部输入 · 16 宽", 419, fit["models"]["local"]["scores"]),
        ("局部输入 · 20 宽", 603, fit["models"]["matched"]["scores"]),
        ("几何输入 · 16 宽", 595, report["small"]["scores"]),
        ("几何输入 · 32 宽", 1699, report["wide"]["scores"]),
        ("参考噪声估计", "—", fit["noise"])]:
        rows += f"<tr><td>{name}</td><td>{cost}</td>" + "".join(
            f"<td>{m['nrmse']:.2%}</td>" for m in data[:2]) + "</tr>"
    template = OUT.parents[1] / "viewer_l2.html"
    page = template.read_text(encoding="utf-8").replace("{{rows}}", rows)
    page = page.replace("{{device}}", html.escape(fit["device"]))
    page = page.replace("{{style}}", (template.parent/"viewer.css").read_text(encoding="utf-8"))
    page = page.replace("{{frames}}", json.dumps(frames, ensure_ascii=False, separators=(",", ":")))
    (OUT/"compare.html").write_text(page, encoding="utf-8")


if __name__ == "__main__":
    main()
