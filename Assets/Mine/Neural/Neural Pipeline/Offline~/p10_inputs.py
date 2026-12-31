"""P1.0 forward probes. Screen coordinates have their origin in the top left."""
import numpy as np
from scipy.ndimage import gaussian_filter, maximum_filter, minimum_filter

from p0 import read, L48

SIZE = 384
FRAMES = ["球面 · 15°", "球面 · 60°", "球面 · 110°", "球面 · 155°", "茶壶 · 侧光", "茶壶 · 逆光"]
CHANNELS = ["light", "forward", "view", "edge", "wash_mean", "grain", "paper", "stroke1", "stroke2"]


def still_life():
    """Original orthographic SDF fixture, only used for out-of-domain checks."""
    yy, xx = np.indices((SIZE, SIZE), dtype='f')
    x = (xx-191.5)/146
    y = (205-yy)/146

    def distance(x, y, z):
        def oval(cx, cy, cz, rx, ry, rz):
            return (np.sqrt(((x-cx)/rx)**2 + ((y-cy)/ry)**2 + ((z-cz)/rz)**2)-1)*min(rx, ry, rz)

        body = oval(-.07, -.05, 0, .68, .56, .68)
        foot = np.maximum(np.hypot(x+.07, z)-.42, np.abs(y+.51)-.038)
        body = np.minimum(np.maximum(body, np.maximum(y-.39, -.51-y)), foot)
        handle = np.hypot(np.hypot(x+.73, (y-.08)*1.1)-.335, z)-.073
        lid = oval(-.07, .395, 0, .466, .156, .466)
        knob = oval(-.07, .60, 0, .12, .09, .12)
        # Rising curved spout, flared at the mouth.
        t = np.clip((x-.41)/.68, 0, 1)
        r = .21-.14*t+.055*t**9
        axis = np.hypot((y-.012-.53*t*t)*.67, z)
        spout = np.maximum(axis-r, np.maximum(.41-x, x-1.09+.4*(y-.542)))
        spout = np.maximum(spout, np.minimum(.96-x, .055-axis))
        pot = np.minimum.reduce((body, handle, lid, knob, spout))
        fruit = oval(.57, -.37, .65, .31, .26, .31)
        u, v = x-.72, y+.056
        leaf = (np.sqrt(((u-.4*v)/.24)**2+((v+.44*u)/.075)**2+((z-.68)/.085)**2)-1)*.065
        return np.minimum(pot, np.minimum(fruit, leaf))

    def world(z):
        return x, .985*y+.174*z, .985*z-.174*y

    z = np.full_like(x, 1.5)
    for _ in range(105):
        d = distance(*world(z))
        z -= np.where((z > -1.3) & (d > .0002), .75*d, 0)
    a, b, c = world(z)
    mask = (z > -1.3) & (distance(a, b, c) < .001)
    eps = .001
    n = np.stack([distance(a+i, b+j, c+k)-distance(a-i, b-j, c-k)
                  for i,j,k in ((eps,0,0), (0,eps,0), (0,0,eps))], axis=-1)
    n /= np.maximum(np.linalg.norm(n, axis=-1, keepdims=True), 1e-6)
    view = np.clip(n @ np.array([0, .174, .985], 'f'), .06, 1)
    crease = maximum_filter(z, 3) - minimum_filter(z, 3) > .105
    for direction in ((-.72,.64,.38), (.68,.50,-.6)):
        l = np.asarray(direction, 'f')
        l /= np.linalg.norm(l)
        mu = n @ l
        visibility = np.ones_like(x)
        for t in np.geomspace(.02, 1.9, 36).astype('f'):
            gap = distance(a+l[0]*t, b+l[1]*t, c+l[2]*t)
            visibility = np.minimum(visibility, np.clip(18*gap/t, 0, 1))
        direct = np.maximum(mu, 0)*visibility
        yield mask, np.minimum(mu, 0)+direct, view, direct, crease


def signals(mask, mu, view, forward, crease, seed):
    rng = np.random.default_rng(seed)
    def noise(radius):
        z = gaussian_filter(rng.standard_normal(mask.shape).astype('f'), radius)
        return np.clip(.5 + .18*z/z.std(), 0, 1)

    # Both spatial guides and paper/stroke carriers are available to every model.
    y, x = np.indices(mask.shape, dtype='f')
    paper = .68*noise(7)+.32*noise(24)
    grain = .56*noise(.45)+.44*noise(1.6)
    def line(phase):
        return np.clip((np.sin(phase + 2.6*paper + .55*grain)-.55)*3.2, 0, 1)
    p = line(.44*x+.65*y)
    q = line(.67*x-.34*y)
    light = .5+.5*mu
    tone = .77*light+.23*forward
    blur = gaussian_filter(mask*tone, 4) / np.maximum(gaussian_filter(mask.astype('f'), 4), 1e-5)
    border = mask & ~minimum_filter(mask, 3)
    edge = np.maximum(gaussian_filter((border | crease).astype('f'), .88)*2.0,
                      np.clip((maximum_filter(tone, 3)-minimum_filter(tone, 3))*1.8, 0, 1))
    values = np.stack([light, forward, view, edge, blur, grain, paper, p, q], axis=-1)
    values = np.clip(values[mask], 0, 1).astype('f')
    assert np.isfinite(values).all()
    return mask, values


def probes():
    frames = read(L48/"aligned.bin", 5, 5, SIZE, SIZE)[1:, :, ::-1]
    for i, frame in enumerate(frames):
        front, back, view = frame[0].transpose(2, 0, 1)
        yield signals(view > 0, front-back, view, frame[1] @ np.array([.2126,.7152,.0722], 'f'),
                      np.zeros_like(view, bool), 81+i)
    for i, args in enumerate(still_life()):
        yield signals(*args, 131+i)
