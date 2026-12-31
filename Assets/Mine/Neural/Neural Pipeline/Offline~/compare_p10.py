"""Build a standalone, interactive P1.0 viewer from fitted weights and probes."""
import base64
import json
from pathlib import Path
import zlib

from p10 import OUT, STYLES, CHANNELS, probes, fields, p0, np, hashlib


def payload(mask, x):
    # Pack foreground values by channel. Delta coding only compresses the preview.
    planes = np.column_stack([x] + [fields(style, x) for style in STYLES])
    packed = np.rint(planes.T*65535).astype("<u2")
    packed[:,1:] -= packed[:,:-1]
    data = np.packbits(mask, bitorder="little").tobytes()+packed.tobytes()
    return base64.b64encode(zlib.compress(data, 7)).decode()


def publish():
    report = json.loads((OUT/"report.json").read_text(encoding="utf8"))
    assert report["sha256"] == hashlib.sha256((p0.L48/"aligned.bin").read_bytes()).hexdigest()
    assert report["styles"] == STYLES and report["channels"] == CHANNELS
    models = json.loads((OUT/"weights.json").read_text(encoding="utf8"))
    data = dict(report=report, models=models, frames=[payload(m,x) for m,x in probes()])
    template = Path(__file__).with_name("viewer_p10.html").read_text(encoding="utf8")
    html = template.replace("/*PAYLOAD*/null", json.dumps(data, ensure_ascii=False,
                                                          separators=(',',':'), allow_nan=False))
    (OUT/"compare.html").write_text(html, encoding="utf8")


if __name__ == "__main__":
    publish()
