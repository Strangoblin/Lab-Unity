"""Optional Edge regression after p18_views.py --export. Requires Playwright."""
from playwright.sync_api import sync_playwright
import p18 as p
import numpy as np
from p11_cards import encode


def verify(pw):
    browser=pw.chromium.launch(channel='msedge',headless=True)
    page=browser.new_page(viewport={"width":1440,"height":900})
    errors=[]
    page.on('pageerror',lambda e: errors.append(str(e)))
    page.goto((p.OUT/'compare.html').as_uri())
    page.wait_for_timeout(500)
    print(errors,page.locator('#status').text_content(),flush=True)
    assert not errors
    peak=0
    for ref in range(20):
        n=page.evaluate("""n=>{if(id!==data.poses[n].scene)setScene(data.poses[n].scene);choose(n);render();return cache.f.n}""",ref)
        with np.load(p.OUT/'data'/('%02d.npz'%ref)) as a:
            assert n==len(a['teacher'])
            ix=np.random.default_rng(99).choice(n,4096,replace=False)
            pred=a['teacher'][ix]
            out=page.evaluate("""ix=>ix.map(i=>Array.from(cache.y.subarray(i*3,i*3+3)))""",ix.tolist())
            err=abs(pred-np.asarray(out)).max()
            peak=max(peak,err)
            assert err<3e-5,(ref,err)
            assert abs(encode(pred).astype(float)-encode(np.asarray(out))).max()<=1
            if ref in (0,9,12):
                for k in p.LAYERS:
                    out=page.evaluate("""([ix,k])=>{const v=compose18(cache.f,cache.t,{[k]:0}).y;return ix.map(i=>Array.from(v.subarray(i*3,i*3+3)))}""",[ix.tolist(),k])
                    assert abs(pred-a['effect_'+k][ix]-np.asarray(out)).max()<3e-5
    print('Matched 20 frames max',peak,flush=True)
    page.locator('#review').click()
    assert page.evaluate('reviewing && $("az").disabled && !$("art").hidden')
    for frame,part,gray,label in [(0,1,False,"coast"),(9,0,True,"canopy"),
                                  (15,None,True,"garden"),(12,0,False,"scope")]:
        page.evaluate("""n=>{setScene(data.poses[n].scene);choose(n);render()}""",frame)
        page.evaluate("$('art').decode()")
        if page.evaluate('$("pictures").classList.contains("gray")')!=gray:
            page.locator('#gray').click()
        if part is not None:
            page.locator('#regions button').nth(part).click()
        assert page.evaluate('$("art").style.transform===$("middle").style.transform')
        if part is not None:
            assert page.evaluate('$("middle").style.transform.includes("scale(2.5)")')
        page.locator("#pictures").screenshot(path=p.OUT/("review_"+label+".jpg"),quality=94)
    page.locator('#whole').click()
    page.locator('#middle').click()
    assert page.evaluate('$("middle").style.transform.includes("scale(2.5)")')
    page.set_viewport_size({"width":390,"height":840})
    assert page.evaluate("document.documentElement.scrollWidth")<=390
    page.set_viewport_size({"width":1440,"height":900})
    page.locator("#review").click()
    assert page.evaluate('!reviewing && !$("az").disabled && $("middle").style.transform==="none"')
    page.evaluate('setScene(0);choose(19);render()')
    page.locator('#palette').click()
    page.locator('#step').click()
    page.wait_for_timeout(500)
    assert page.evaluate('rotated && yaw===60')
    page.locator('#reset').click()
    page.locator('#off').click()
    page.wait_for_timeout(500)
    assert page.evaluate('$("left").toDataURL()===$("middle").toDataURL()')
    page.locator('#reset').click()
    page.locator('#scenes button').last.click()
    page.wait_for_timeout(500)
    assert page.evaluate('cache.f.n>50000&&id===2&&cache.y.some(v=>v>.7)')
    for mode in ['off','effect','delta','stage','normal','mat','ink','brush']:
        page.locator('#mode').select_option(mode)
        page.wait_for_timeout(150)
        assert page.evaluate('!$("right").hidden && $("art").hidden')
    page.locator('#az').focus()
    page.keyboard.press('ArrowRight')
    page.wait_for_timeout(650)
    assert page.evaluate('read("az")===-45&&cache.f.cam.w===512')
    with page.expect_download() as item:
        page.locator('#save').click()
    print('Downloaded',item.value.suggested_filename)
    for width in [1440,390]:
        page.set_viewport_size({"width":width,"height":840})
        assert page.evaluate("document.documentElement.scrollWidth")<=width
    assert not errors,errors
    browser.close()


if __name__=="__main__":
    with sync_playwright() as driver:
        verify(driver)
