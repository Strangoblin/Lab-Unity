"""Compare exported HLSL with linear Metal/D3D readbacks and the slab solver."""
import json
from pathlib import Path
import numpy as np
import torch
from compare import metrics, png
from fit_slab import network, queries
from l3 import OUT, PRESETS, WEIGHTS, predict, reference, samples, score, SEED


def evaluate(net, uv, params, style):
    y, mu = uv
    k = torch.where(mu >= 0, 1-.8*(style == 1), 1-.8*(style == 2))
    mu = mu/(mu.square()+k.square()*(1-mu.square())).sqrt()
    u = mu.abs().clamp(min=.06)
    q = queries(torch.stack([u, y.clamp(min=.06)], -1).reshape(-1, 2), torch.tensor(params))
    def select(rt):
        r, t = rt.reshape(*mu.shape, 3, 2).unbind(-1)
        return torch.where(mu[..., None] >= 0, r, t)*(mu.abs()/u)[..., None]
    # Stratify the teacher check over the actual pixel centers.
    grid = q.view(*mu.shape, 3, 4)[2::4, 2::4].reshape(-1, 4)
    r, t = reference(grid, 80, 40).reshape(32, 32, 3, 2).unbind(-1)
    ref = torch.where(mu[2::4, 2::4, None] >= 0, r, t)*(mu.abs()/u)[2::4, 2::4, None]
    return select(predict(net, q)), ref


def read(name, shape):
    file = OUT/"gpu"/name
    sources = [WEIGHTS, WEIGHTS.parent/"SlabTransport.hlsl", WEIGHTS.parent/"SingleSlab.shader",
               WEIGHTS.parents[1]/"Editor/SingleSlabCheck.cs"]
    if file.stat().st_mtime < max(p.stat().st_mtime for p in sources):
        raise RuntimeError("Refresh Check L3 after changing shader, weights or capture")
    data = torch.from_numpy(np.fromfile(file, "<f4")).reshape(*shape, 128, 128, 4)
    if not data.isfinite().all() or data[..., :3].min() < 0:
        raise ValueError(name)
    return data[..., :3]


@torch.no_grad()
def verify():
    net = network()
    fit = json.loads((OUT/"fit.json").read_text())
    val = samples(16384, SEED+42)
    check = score(predict(net, val), reference(val, 80, 40))
    assert abs(check["all"]-fit["models"]["12"]["test"]["all"]) < 1e-6
    sweep = read("sweep.bin", (4, 3))
    views = read("views.bin", (4, 3, 2))
    axis = (torch.arange(128)+.5)/128
    uv = torch.meshgrid(axis, 2*axis-1, indexing="ij")
    data = dict(device=(OUT/"gpu/device.txt").read_text(), media={})
    base, far, behind, front = read("visibility.bin", (4,))
    center = (slice(56, 72), slice(56, 72))
    data["visibility"] = dict(ortho_far=metrics(far, base), hidden=metrics(behind, base),
                              uncovered_mean=base[center].mean().item(),
                              occluded_max=front[center].max().item())
    assert base[center].mean() > .03 and front[center].max() < .001
    assert data["visibility"]["ortho_far"]["nrmse"] < .025
    assert data["visibility"]["hidden"]["nrmse"] < .025
    assert views[..., 0, :, :].amax() < .001
    expected, truth = [], []
    for i, (key, params) in enumerate(PRESETS.items()):
        group = [evaluate(net, uv, params, mode) for mode in range(3)]
        cpu, ref = [torch.stack(batch) for batch in zip(*group)]
        expected.append(cpu)
        truth.append(ref)
        delta = (sweep[i, 1:]-sweep[i, 0]).abs()
        assert delta[0, :, :64].max() < 1e-6 and delta[1, :, 64:].max() < 1e-6
        assert delta[0, :, 64:].mean() > .001 and delta[1, :, :64].mean() > .001
        # Camera readbacks are smoke tests. Screen-space effects may change the background.
        view_delta = (views[i, 1:]-views[i, 0]).abs().mean((-3,-2,-1))
        assert view_delta.min() > .001 and (views[i, :, 0]-views[i, :, 1]).abs().mean() > .001
        data["media"][key] = dict(style_delta=view_delta.tolist(),
                                  sweep=[metrics(a[2::4, 2::4], b)["nrmse"] for a, b in zip(sweep[i], ref)])
    data["gpu_cpu"] = metrics(sweep, torch.stack(expected))
    data["gpu_reference"] = metrics(sweep[:, :, 2::4, 2::4], torch.stack(truth))
    assert data["gpu_cpu"]["maximum"] < 1e-5 and data["gpu_reference"]["nrmse"] < .04
    print(json.dumps(data, indent=2))
    (OUT/"gpu.json").write_text(json.dumps(data, indent=2)+"\n")
    return views, sweep, data, fit


def publish(views, sweep, data, fit):
    inverse = json.loads((OUT/"inverse.json").read_text())
    css = Path(__file__).with_name("viewer.css").read_text()
    labels = ["琥珀色", "玉绿色", "乳白色", "蓝色"]
    tabs = "".join(f'<button data-i="{i}">{label}</button>' for i, label in enumerate(labels))
    groups = []
    for i, (name, params) in enumerate(PRESETS.items()):
        albedo = " · ".join(f"{a:.3g}" for a in params[:3])
        for j, images in enumerate((views[i, :, 0], views[i, :, 1], sweep[i])):
            notes = ["原始光照", "正面压缩 0.8", "背面压缩 0.8"]
            figures = []
            for k, frame in enumerate(images):
                url = png(frame.flip(0), torch.ones_like(frame[...,0], dtype=torch.bool))
                caption = notes[k]
                if j == 2:
                    err = data["media"][name]["sweep"][k]
                    caption += f"　误差 {err:.2%}"
                figures.append(f'<figure><img alt="{caption}" src="{url}"><figcaption>{caption}</figcaption></figure>')
            groups.append(f'<section hidden><p>单次散射反照率　<b>{albedo}</b>　　法向光学厚度　<b>{params[3]}</b></p>'
                          f'<div class="grid">{"".join(figures)}</div></section>')
    rows = "".join(f"<tr><td>{labels[i]}</td><td>{m['known']['all']:.2%}</td>"
                   f"<td>{m['fitted']['all']:.2%}</td><td>{m['inferred'][3]:.3f}</td></tr>"
                   for i, m in enumerate(inverse.values()))
    page = f"""<!doctype html><html lang="zh-CN"><meta charset="UTF-8">
<meta name="viewport" content="width=device-width, initial-scale=1">
<title>单层散射 · Neural Material L3</title><style>{css}
main{{max-width:960px;margin:auto}}nav{{margin:10px 0}}section p{{margin:18px 0}}
img{{background:black}}figure{{min-width:140px}}nav+nav button{{font-size:14px;padding:6px 13px}}
</style><main><small>NEURAL MATERIAL　 /　 L3</small><h1>单层散射与风格控制</h1>
<p>四组介质共用 242 个权重与偏置。正面和背面可分别压缩明暗过渡。图像由线性 RGB 转为 sRGB 显示。</p>
<nav>{tabs}</nav><nav><button data-i="0">正交相机</button><button data-i="1">透视相机</button>
<button data-i="2">角度扫描</button></nav>{"".join(groups)}
<p id="note"></p><h2>冻结网络后的材质拟合</h2>
<p>每组使用 16 个角度的反射与透射值，反推 RGB 反照率与厚度。表中为另 512 个角度的线性响应 NRMSE。</p>
<div class="table"><table><thead><tr><th>合成介质</th><th>已知物性</th><th>反推物性</th><th>反推厚度</th></tr></thead>
<tbody>{rows}</tbody></table></div>
<footer>{data['device']}　·　Unity 实际读回<br>
独立物性测试 {fit['models']['12']['test']['all']:.2%}　·　GPU 与离线网络最大绝对差 {data['gpu_cpu']['maximum']:.2e}
<p>球体采用均匀片层近似，固定主方向光，关闭投影与高光。预设为合成系数，未标定真实物质。</p></footer>
<script>
const choices=[1,0];
function show(){{
 document.querySelectorAll('nav').forEach((bar,n)=>bar.querySelectorAll('button').forEach(b=>{{
 b.setAttribute('aria-pressed', +b.dataset.i===choices[n]);
 b.onclick=()=>{{choices[n]=+b.dataset.i;show()}};
 }}));
 document.querySelectorAll('section').forEach((s,i)=>s.hidden=i!==3*choices[0]+choices[1]);
 document.querySelector('#note').textContent=choices[1]===2 ?
 '横轴为原始 N·L（左透射，右反射），纵轴为 N·V（从下到上递增）。误差为与施加相同风格输入的离线积分结果对比。':
 '对照同一相机下的三个球体。分别观察受光侧和背光侧，物性和网格保持不变。';
}}
show();
</script></main></html>"""
    (OUT/"compare.html").write_text(page, encoding="utf-8")


if __name__ == "__main__":
    publish(*verify())
