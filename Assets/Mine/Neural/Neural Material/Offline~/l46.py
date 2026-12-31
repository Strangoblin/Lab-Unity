"""Bake linear 2:1 panoramas into residual SH and energy-preserving light samples."""
import argparse
import hashlib
import json
from pathlib import Path

import cv2
import numpy as np

ROOT = Path(__file__).resolve().parents[1]
OUT = ROOT/"Offline~/results/L46"
ATLAS = ROOT/"Runtime/LightRouting.l46sky"
NAMES = ("studio_small_09", "spruit_sunrise", "overcast_soil", "venice_sunset",
         "kloofendal_48d_partly_cloudy_puresky", "poly_haven_studio",
         "brown_photostudio_02", "industrial_sunset_02", "forest_slope")
LUMA = np.array([.2126, .7152, .0722])
MODES = ("background", "centers", "adaptive", "four")


def geometry(h):
    # Each pixel weight is its exact solid angle divided by 4 pi.
    phi = ((np.arange(2*h)+.5)/h-1)*np.pi
    theta = (np.arange(h)+.5)[:, None]*np.pi/h
    w = -np.diff(np.cos(np.linspace(0, np.pi, h+1)))[:, None]/(4*h)
    d = np.stack(np.broadcast_arrays(np.sin(theta)*np.sin(phi), np.cos(theta),
                                     -np.sin(theta)*np.cos(phi)), axis=-1)
    return d, w


def panorama(path):
    raw = cv2.imread(str(path), cv2.IMREAD_UNCHANGED)
    if raw is None or raw.ndim != 3 or raw.shape[1:] != (2*len(raw), 3) or raw.dtype != np.float32:
        raise ValueError(f"Expected linear floating-point 2:1 RGB panorama: {path}")
    rgb = raw[:, :, ::-1].astype(float)
    if not np.isfinite(rgb).all() or rgb.min() < 0:
        raise ValueError("Invalid radiance")
    d, w = geometry(len(rgb))
    exposure = float(((rgb @ LUMA)*w).sum())
    return rgb/max(exposure, 1e-12), d, w, exposure


def components(mask):
    # Eight-neighbour regions with a circular longitude seam.
    count, labels = cv2.connectedComponents(mask.astype(np.uint8), connectivity=8)
    parent = np.arange(count)
    def root(k):
        while k != parent[k]:
            k = parent[k]
        return k
    for y in np.flatnonzero(mask[:, 0]):
        for other in labels[max(0, y-1):y+2, -1]:
            if other:
                parent[root(other)] = root(labels[y, 0])
    return np.array([root(i) for i in range(count)])[labels]


def coefficients(rgb, d, w):
    x, y, z = d.transpose(2, 0, 1)
    basis = [np.ones_like(x), 3*x, 3*y, 3*z, 15*x*y, 15*y*z, 15*z*x,
             3.75*(x*x-y*y), 1.25*(3*z*z-1)]
    flux = (rgb*w[:, :, None]).reshape(-1, 3)
    return np.stack([b.ravel() @ flux for b in basis])


def higher_basis(x, y, z):
    """Real degree-three and degree-four harmonics in the shader's order."""
    z2, a, b = z*z, x*x-y*y, 2*x*y
    c, s = x*a-y*b, y*a+x*b
    return (z*(5*z2-3), x*(5*z2-1), y*(5*z2-1), a*z, b*z, c, s,
            35*z2*z2-30*z2+3, x*z*(7*z2-3), y*z*(7*z2-3),
            a*(7*z2-1), b*(7*z2-1), c*z, s*z, a*a-b*b, 2*a*b)


def higher_coefficients(rgb, d, w):
    # Reciprocal sphere averages of squared basis functions.
    scales = np.array([7/4, 21/8, 21/8, 105/4, 105/4, 35/8, 35/8,
                       9/64, 45/8, 45/8, 45/16, 45/16, 315/8, 315/8, 315/64, 315/64])
    flux = (rgb*w[:, :, None]).reshape(-1, 3)
    raw = np.stack([b.ravel() @ flux for b in higher_basis(*d.transpose(2, 0, 1))])
    bands = raw*scales[:, None]
    # RMS per degree over all directions in units of mean scene luminance.
    energy = (bands @ LUMA)**2/scales
    return bands, np.sqrt([energy[:7].sum(), energy[7:].sum()])


def representative(d, flux):
    direction = (flux @ LUMA) @ d
    return np.array([direction/np.linalg.norm(direction), 4*flux.sum(0)])


def split(d, flux):
    # Four weighted spherical clusters. Seed at high energy far from existing centers.
    weights = flux @ LUMA
    centers = [d[weights.argmax()]]
    for _ in range(min(4, len(d))-1):
        cost = weights*(1-(d @ np.array(centers).T).max(1))
        centers.append(d[cost.argmax()])
    for _ in range(10):
        # Symmetric texels can be equidistant to within BLAS roundoff.
        # Resolve numerical ties by seed order before updating cluster flux.
        index = np.round(d @ np.array(centers).T, 12).argmax(1)
        samples = [representative(d[index == i], flux[index == i]) for i in np.unique(index)]
        centers = [s[0] for s in samples]
    return np.array(samples)


def classify(rgb, d, w):
    y = rgb @ LUMA
    # The input has unit mean luminance. Remove only the excess, preserving hue.
    excess = rgb*np.maximum(0, 1-3/np.maximum(y, 1e-12))[:, :, None]
    labels = components(y > 3)
    flux = excess*w[:, :, None]
    mass = np.bincount(labels.ravel(), (flux @ LUMA).ravel())
    sources, background = [], rgb.copy()
    for label in np.argsort(-mass):
        if mass[label] < .01 or len(sources) >= 4:
            break
        mask = labels == label
        dirs, energy = d[mask], flux[mask]
        axis = representative(dirs, energy)
        angle = np.arccos(np.clip(dirs @ axis[0], -1, 1))
        rms = np.degrees(np.sqrt(np.average(angle**2, weights=energy @ LUMA)))
        if rms > 18:
            continue
        background[mask] -= excess[mask]
        sources.append((axis, split(dirs, energy), rms, mass[label]))
    atlas = np.zeros((4, 41, 4))
    atlas[0, :9, :3] = coefficients(rgb, d, w)
    atlas[1:, :9, :3] = coefficients(background, d, w)
    # Row zero has no explicit emitters. L4.8 reuses the unoccupied texels
    # for residual radiance, keeping the original full-sky SH in columns 0–8.
    bands, rms = higher_coefficients(background, d, w)
    atlas[0, 9:25, :3] = bands
    atlas[0, 1:3, 3] = rms
    for row in (1, 2, 3):
        taps = []
        for axis, area, rms, _ in sources:
            taps.extend(area if row == 3 or (row == 2 and rms > 3) else [axis])
        atlas[row, 0, 3] = len(taps)
        if taps:
            atlas[row, 9:9+2*len(taps), :3] = np.array(taps).reshape(-1, 3)
    summed = atlas[:, 0, :3].copy()
    summed[1:] += atlas[1:, 10::2, :3].sum(1)/4
    assert np.allclose(summed, atlas[0, 0, :3], atol=1e-10)
    details = [dict(degrees=rms, fraction=f, direction=axis[0].tolist(),
                    samples=len(area) if rms > 3 else 1) for axis, area, rms, f in sources]
    return atlas.astype(np.float32), background, details


def fetch_examples():
    """Restore only the published example inputs. Never overwrite a local panorama."""
    from urllib.request import urlopen
    manifest = json.loads((OUT/"report.json").read_text())["sky"]
    (OUT/"gpu").mkdir(parents=True, exist_ok=True)
    for name in NAMES:
        dest = OUT/"gpu"/(name+".hdr")
        if dest.exists():
            data = dest.read_bytes()
        else:
            url = f"https://dl.polyhaven.org/file/ph-assets/HDRIs/hdr/1k/{name}_1k.hdr"
            with urlopen(url, timeout=45) as response:
                data = response.read()
        if hashlib.sha256(data).hexdigest() != manifest[name]["sha256"]:
            raise ValueError(f"Unexpected HDR data: {dest}")
        if not dest.exists():
            with dest.open("xb") as stream:
                stream.write(data)


def bake(paths, output):
    if not 1 <= len(paths) <= 9:
        raise ValueError("Supply one to nine skies")
    rows = []
    for path in paths:
        rgb, d, w, scale = panorama(path)
        atlas, _, lights = classify(rgb, d, w)
        print(path.name, "taps", atlas[:, 0, 3], "rms", [round(s["degrees"], 2) for s in lights])
        rows.append(dict(name=path.stem, sha256=hashlib.sha256(path.read_bytes()).hexdigest(),
                         mean=scale, lights=lights, pixels=atlas.ravel().tolist()))
    output.write_text(json.dumps(dict(skies=rows), indent=None)+"\n")


if __name__ == "__main__":
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument("paths", nargs="*", type=Path, help="Local Radiance HDR panoramas")
    parser.add_argument("--output", type=Path, default=ATLAS)
    parser.add_argument("--fetch", action="store_true", help="Fetch missing Poly Haven examples and verify hashes")
    args = parser.parse_args()
    if args.fetch:
        if args.paths:
            parser.error("--fetch is only for the nine example skies")
        fetch_examples()
    bake(args.paths or [OUT/"gpu"/(k+".hdr") for k in NAMES], args.output)
