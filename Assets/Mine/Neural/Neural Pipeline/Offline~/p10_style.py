"""P1.0 painting rules and the differentiable layer compositor. Linear RGB."""
import numpy as np

STYLES = {
    "cel": dict(name="二分", width=.045, palette=[
        [.99,.55,.19], [.24,.055,.145], [.028,.012,.055], [1,.96,.68]]),
    "cut": dict(name="硬朗分面", width=.16, palette=[
        [.42,.88,.85], [.035,.12,.29], [.007,.013,.059], [1,.94,.75]]),
    "wash": dict(name="水彩", width=.53, palette=[
        [1,.82,.58], [.17,.32,.55], [.15,.035,.125], [1,.98,.92]]),
    "hatch": dict(name="排线", width=.49, palette=[
        [.98,.9,.69], [.40,.34,.265], [.019,.029,.049], [1,.99,.925]])}


def ramp(a, b, x):
    t = np.clip((x-a)/(b-a), 0, 1)
    return t*t*(3-2*t)


def fields(style, x):
    """Three author-defined painting layers: tone coordinate, mark, paper reserve."""
    light, rgb, v, edge, avg, grain, paper, p, q = x.T
    tone = .77*light+.23*rgb
    rim = ramp(.34,.08,v)
    if style == "cel":
        d = .885-.95*tone+.09*(1-v)
        m = np.maximum(edge, .48*rim)
        r = .90*ramp(.86,.90,tone)*ramp(.995,.95,v)
    elif style == "cut":
        facet = .47*tone+.27*v+.26*light
        d = .90-.28*ramp(.28,.33,facet)-.38*ramp(.56,.61,facet)-.17*ramp(.79,.83,facet)
        m = np.maximum(edge, .90*ramp(.23,.15,v)+.42*ramp(.28,.24,facet))
        r = .8*ramp(.81,.84,facet)*ramp(.99,.89,v)+.6*rim*light
    elif style == "wash":
        wet = .55*avg+.45*tone+.26*(paper-.5)
        d = 1.04-1.05*wet+.15*(grain-.5)
        pool = np.abs(wet-.48)
        m = (.40*edge+.57*ramp(.12,.008,pool)+.54*ramp(.41,.11,grain))*(1.1-.6*paper)
        r = .78*ramp(.52,.94,wet)+.32*ramp(.63,.86,grain)
    elif style == "hatch":
        d = .97-.88*tone
        m = np.maximum(edge, np.maximum(p*ramp(.89,.53,tone), q*ramp(.50,.20,tone)))
        r = .66*ramp(.70,.92,tone)*(1-grain)
    else:
        raise KeyError(style)
    return np.clip(np.stack([d,m,r], axis=-1), 0, 1)


def paint(style, layers, knobs, target=None, *, palette=None):
    """If target is supplied, return gradient of half squared RGB loss w.r.t. layers."""
    lit, dark, ink, white = np.asarray(STYLES[palette or style]["palette"], 'f')
    width = STYLES[style]["width"]
    shift, density, pressure = np.asarray(knobs, 'f').T
    d, mark, reserve = np.clip(layers, 0, 1).T
    t = np.clip(.5+(d-.5+.40*(shift-.5))/(2*width), 0, 1)
    strength = .38+.62*density
    a = strength*t*t*(3-2*t)
    b = mark*pressure
    base = lit+a[:,None]*(dark-lit)
    colored = base+b[:,None]*(ink-base)
    result = colored+reserve[:,None]*(white-colored)
    if target is None:
        return result
    error = result-target
    dd = np.sum(error*(dark-lit), axis=1)*(1-reserve)*(1-b)*strength*3*t*(1-t)/width
    dm = np.sum(error*(ink-base), axis=1)*(1-reserve)*pressure
    dr = np.sum(error*(white-colored), axis=1)
    grad = np.stack([dd,dm,dr], axis=-1)
    # Outside the valid box the compositor is flat. A barrier pulls outputs back.
    over = layers-np.clip(layers, 0, 1)
    return np.where(over == 0, grad, .35*over)


def check_compositor():
    rng = np.random.default_rng(303)
    h, control, target = rng.uniform(.1,.9,(3,128,3))
    for style in STYLES:
        ref = paint(style, h, control, target)
        for i in range(3):
            step = np.eye(3)[i]*1e-6
            def loss(z):
                return .5*np.sum((paint(style,z,control)-target)**2, axis=-1)
            num = (loss(h+step)-loss(h-step))/2e-6
            np.testing.assert_allclose(ref[:,i], num, rtol=1e-4, atol=2e-6)
