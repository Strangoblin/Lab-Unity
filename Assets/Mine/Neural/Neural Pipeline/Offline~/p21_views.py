"""P2.1 same images, inputs, initializations, display transform and metrics as P2.0."""
import json
import p20 as a
import p20_views as v
from p21 import OUT

REUSE=("target","forward","few")
METHODS=[
    ("few","纯二维 · 3 张","每景仅一张，14 000 步都只学习最终 RGB。"),
    ("pre","三维预训练 → 微调","前半段用 36 帧和分项标签，后半段仅用 3 张成图。"),
    ("joint","三维与二维联合","36 帧含分项监督，与 3 张成图逐批交替训练。"),
    ("preImages","扩量 → 微调","同样的预训练顺序，移除三维分项标签，只给最终 RGB。"),
    ("jointImages","扩量与少样本联合","同样的逐批交替顺序，移除三维分项标签，只给最终 RGB。"),
]


def review():
    info=json.loads((OUT/"training.json").read_text(encoding="utf8"))
    assert info["control"]==a.sha(a.OUT/"weights.npz")
    models={"few":a.load()["few"],**a.load(OUT)}
    v.review(OUT,models,REUSE)


def publish():
    v.board(OUT,[69,73,62,65],["few","pre","joint","target"],"schedule",REUSE)
    v.board(OUT,[70,73,71,74],["jointImages","joint","target"],"labels",REUSE)
    v.viewer(OUT,"P2.1 · 三维监督怎样加入训练","同架构 · 每条路线 14 000 步 · 切换右列查看三维教师",
             METHODS,["few","pre","joint"],"joint",REUSE)


if __name__=="__main__":
    review()
    publish()
