"""P1.1. Paired 2-D lit-sphere sheets. Only this authoring step knows the palette."""
from pathlib import Path
import numpy as np
from PIL import Image
from p10_style import ramp

OUT = Path(__file__).resolve().parent/"results/P11"
SIDE = 256
# (azimuth around the disk, angular separation of light and eye, cast shadow)
TRAIN = [(140, 50, False), (40, 82, True), (76, 120, False), (185, 30, True),
         (15, 146, False), (114, 97, False), (302, 65, True), (245, 12, False)]
TEST = [(122, 73, False), (32, 110, True), (205, 43, False)]
AMOUNTS = [0, .5, 1]
HELD = .75
FEATURES = ["gray", "N.L", "N.V", "positive(N.H)^8", "visible_direct", "N.y",
            "cut", "lip", "wash"]


def encode(a):
    a = np.clip(a, 0, 1)
    return np.rint(255*np.where(a < .0031308, 12.92*a, 1.055*a**(1/2.4)-.055)).astype('u1')


def decode(a):
    t = a.astype('f')/255
    return np.where(t < .04045, t/12.92, ((t+.055)/1.055)**2.4)


def tile():
    """Repeatable overlapping fan arcs. Channels store line, bevel and wash masks."""
    y,x = (np.indices((256,256))+.5)/256
    u,v = x*3, y*6
    v += .033*np.sin(2*np.pi*u)+.012*np.cos(4*np.pi*u)
    field = np.zeros_like(x)
    for j in (-1,0,1):
        row = np.floor(v)+j
        dx = (u-.5*(row%2)+.5)%1-.5
        dy = (row+1-v)*.5
        radius = np.hypot(dx,dy)
        field = np.where(radius <= .625, radius, field)
    line = np.minimum.reduce([abs(field-r) for r in (.145,.3,.455,.605)])
    lip = np.minimum.reduce([abs(field-r) for r in (.098,.253,.408,.558)])
    return np.rint(255*np.stack([ramp(.043,.012,line),ramp(.038,.008,lip),
                                 ramp(.59,.15,field)],axis=-1)).astype('u1')


def guide(i, amount, texture):
    # The input is a front-facing disk. The light tag, occluder and alignment
    # are supplied metadata, not inferred from the artist's RGB.
    angle,theta,blocked = (TRAIN+TEST)[i]
    y,x = (np.indices((SIDE,SIDE),dtype='f')+.5)/SIDE
    u,v = 2*x-1,1-2*y
    r2 = u*u+v*v
    z = np.sqrt(np.maximum(0,1-r2))
    a,t = np.deg2rad([angle,theta]).astype('f')
    along = np.cos(a)*u+np.sin(a)*v
    mu = along*np.sin(t)+z*np.cos(t)
    nh = along*np.sin(.5*t)+z*np.cos(.5*t)
    vis = ramp(-.04,.04,v+.32*u+.35) if blocked else np.ones_like(z)
    direct = np.maximum(mu,0)*vis
    gray = .65*(.145+.107*v+.93*direct)+.018
    tx = np.floor((x*2.7+.18*i)*256).astype(int)%256
    ty = np.floor((y*2.7+.31*i)*256).astype(int)%256
    ink = texture[ty,tx].astype('f')*(amount/255)
    maps = np.dstack([gray,mu,z,np.maximum(0,nh)**8,direct,v,ink])
    return r2 < 1, maps, (u,v,a,t,vis)


def illustrate(maps, layout):
    """Draw stepped bands, an off-centre glint and a broken reflected crescent."""
    u,v,a,t,vis = layout
    _,mu,z,_,light,_,cut,lip,wash = maps.transpose(2,0,1)
    def color(rgb):
        return decode(np.frombuffer(bytes.fromhex(rgb),'u1'))
    def blend(base, rgb, alpha):
        return base+(color(rgb)-base)*alpha[...,None]
    base = blend(color("0d2540"),"17636e",ramp(-.8,.7,v))
    base = blend(base,"158b8b",ramp(-.05,.13,mu)*vis)
    base = blend(base,"51beb0",ramp(.19,.27,light))
    base = blend(base,"9de0c5",ramp(.56,.64,light))
    base = blend(base,"ecf4ce",.83*ramp(.75,1,light))
    base = blend(base,"76ded6",.6*ramp(.46,.18,z))
    base = blend(base,"f4d59e",.65*ramp(.29,.16,z)*ramp(.2,-.55,v))
    base = blend(base,"092339",ramp(.19,.065,z))
    base = blend(base,"005566",.23*wash)
    base = blend(base,"072a3c",cut*.77)
    base = blend(base,"fff2ba",lip*(.095+.41*light))
    # Two drawn ellipses with a small satellite accent. No 3D shader call.
    dx = (u*np.cos(a)+v*np.sin(a)-np.sin(t/2))/max(.3,np.cos(t/2))
    dy = -u*np.sin(a)+v*np.cos(a)
    halo = ramp(.38,.08,np.hypot(dx,dy))
    main = ramp(1,.72,np.hypot(dx/.098,dy/.165))
    dot = ramp(.055,.032,np.hypot(dx+.048,dy-.23))
    return blend(base,"fffce1",np.maximum(.33*halo,np.maximum(main,dot))*vis)


def author():
    OUT.mkdir(parents=True,exist_ok=True)
    texture = tile()
    Image.fromarray(texture).save(OUT/"waves.png")
    for split,rows,start,amounts in [("train",TRAIN,0,AMOUNTS),("test",TEST,len(TRAIN),[HELD,0])]:
        sheet = Image.new("RGBA",(SIDE*(1+len(amounts)),SIDE*len(rows)))
        for row in range(len(rows)):
            for j,amount in enumerate(amounts):
                mask,maps,layout = guide(start+row,amount,texture)
                for col,pixels in [(0,np.repeat(maps[:,:,:1],3,axis=2)),(j+1,illustrate(maps,layout))]:
                    rgba = np.zeros((SIDE,SIDE,4),'u1')
                    rgba[mask,:3] = encode(pixels[mask])
                    rgba[mask,3] = 255
                    sheet.paste(Image.fromarray(rgba),(col*SIDE,row*SIDE))
        sheet.save(OUT/(split+".png"))


def pairs(train):
    rows,start,amounts = (TRAIN,0,AMOUNTS) if train else (TEST,len(TRAIN),[HELD,0])
    sheet = np.asarray(Image.open(OUT/("train.png" if train else "test.png")))
    texture = np.asarray(Image.open(OUT/"waves.png"))
    assert sheet.shape == (len(rows)*SIDE,(len(amounts)+1)*SIDE,4)
    for row in range(len(rows)):
        band = sheet[row*SIDE:(row+1)*SIDE]
        for j,amount in enumerate(amounts):
            mask,maps,_ = guide(start+row,amount,texture)
            target = band[:,(j+1)*SIDE:(j+2)*SIDE]
            assert np.array_equal(mask,band[:,:SIDE,3]>0) and np.array_equal(mask,target[:,:,3]>0)
            maps[:,:,0] = decode(band[:,:SIDE,0])
            yield maps[mask], decode(target[mask,:3])
