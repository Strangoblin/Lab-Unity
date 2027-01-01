"""Optional Edge replay and isolated feature controls after p181.py --export."""
from playwright.sync_api import sync_playwright
import p181 as p
import numpy as np
import json


def verify(browser):
    page=browser.new_page(viewport={"width":1440,"height":900})
    errors=[]
    page.on("pageerror",lambda error:errors.append(str(error)))
    page.goto((p.OUT/"compare.html").as_uri())
    assert not errors,errors
    manifest=json.loads((p.OUT/"manifest.json").read_text(encoding="utf8"))
    peak=0
    for row in manifest["poses"]:
        n=row["id"]
        page.evaluate("""n=>{
          if(id!==data.poses[n].scene)setScene(data.poses[n].scene);
          choose(n);return $("art").decode()
        }""",n)
        path=p.OUT/"data"/("%02d.npz"%n)
        assert p.checksum(path)==row["sha256"]
        with np.load(path) as a:
            ix=np.random.default_rng(n).choice(len(a["teacher"]),4096,replace=False)
            def sample(side):
                return np.asarray(page.evaluate("""([ix,side])=>
                    ix.map(i=>Array.from(cache[side].subarray(i*3,i*3+3)))""",[ix.tolist(),side]))
            peak=max(peak,float(abs(sample("right")-a["teacher"][ix]).max()))
            assert abs(sample("left")-a["before"][ix]).max()<3e-5
            if n in [0,9,12]:
                for key in p.LAYERS:
                    page.locator("#compare").select_option(key)
                    expected=a["teacher"][ix]-a["effect_"+key][ix]
                    assert abs(sample("left")-expected).max()<3e-5
                page.locator("#compare").select_option("coarse")
                assert not np.array_equal(sample("left"),sample("right"))
                page.locator("#compare").select_option("prior")
    assert peak<3e-5
    print("20 paired views, maximum sampled RGB difference",peak,flush=True)
    for frame,choice,crop,gray,name in [
        (0,"prior",1,False,"rock"),(15,"prior",None,True,"bridge"),
        (12,"coarse",0,False,"metal"),(6,"flat",None,False,"backlight")]:
        page.evaluate("""n=>{setScene(data.poses[n].scene);choose(n);return $("art").decode()}""",frame)
        page.locator("#compare").select_option(choice)
        if crop is not None:
            page.locator("#focus button").nth(crop).click()
        if gray:
            page.locator("#gray").click()
        page.locator("#gallery").screenshot(path=p.OUT/(name+".jpg"),quality=94)
        page.locator("#reset").click()
    page.locator("#scenes button").last.click()
    page.locator("#focus button").first.click()
    page.locator("#gray").click()
    assert page.evaluate('new Set([...document.querySelectorAll(".crop>*")].map(e=>e.style.transform)).size===1 && !!point')
    page.locator("#blind").click()
    assert page.locator("#features").is_hidden()
    page.locator("#note").fill("check")
    page.locator("#write").click()
    with page.expect_download() as item:
        page.locator("#download").click()
    note=json.loads(item.value.path().read_text(encoding="utf8"))[0]
    assert note["ref"]==12 and note["blind"] and note["gray"] and note["point"]
    page.locator("#blind").click()
    assert page.evaluate("cache.names")==note["order"]
    page.locator("#reset").click()
    for btn in page.locator("#features button").all():
        btn.click()
    assert page.evaluate("cache.right.every((v,i)=>v===cache.f.forward[i])")
    page.locator("#reset").click()
    for width in (1440,390):
        page.set_viewport_size({"width":width,"height":860})
        assert page.evaluate("document.documentElement.scrollWidth")<=width
    assert not errors,errors
    print("Controls, review export and layout passed")


if __name__=="__main__":
    with sync_playwright() as pw:
        browser=pw.chromium.launch(channel="msedge",headless=True)
        verify(browser)
        browser.close()
