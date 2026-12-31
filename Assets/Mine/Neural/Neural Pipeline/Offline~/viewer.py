"""Self-contained P0 comparison sheet. All metrics are linear HDR, before display."""
import base64
from io import BytesIO
import json

import numpy as np
from PIL import Image


def png(rgb):
    mapped = rgb / (1 + rgb)
    srgb = np.where(mapped <= .0031308, 12.92*mapped, 1.055*mapped**(1/2.4)-.055)
    buf = BytesIO()
    Image.fromarray(np.rint(255*srgb[::-1]).astype('uint8')).save(buf, "PNG")
    return 'data:image/png;base64,'+base64.b64encode(buf.getvalue()).decode()


def publish(out, report, strip, images):
    html = (out.parents[1]/"viewer.html").read_text(encoding="utf8")
    gallery = {}
    for name, shots in images.items():
        gallery[name] = {
            k: [[png(a), png(4*np.abs(a-y))] for a, y in zip(frames, shots['target'])]
            for k, frames in shots.items()}
    data = dict(report=report, gallery=gallery, strip=list(map(png, strip)))
    (out/"compare.html").write_text(html.replace("/*DATA*/null", json.dumps(data)),
                                    encoding="utf8")
