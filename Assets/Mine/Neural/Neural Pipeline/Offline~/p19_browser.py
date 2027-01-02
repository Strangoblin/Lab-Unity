"""Optional Edge regression for the self-contained P1.9 viewer."""
import json
from pathlib import Path

import p19_views as views
import numpy as np
from playwright.sync_api import sync_playwright


PAGE = Path(__file__).resolve().parent / "results/P19/compare.html"


def settled(page):
    # Sliders and orbiting may schedule a reduced-resolution frame first.
    page.evaluate("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(() => done(true))))")
    page.wait_for_function("cache?.f?.cam.w === 512 && !!cache.left && !!cache.middle")


def check_pair(page):
    settled(page)
    assert page.evaluate("""() => {
      const {f, left, middle} = cache;
      const teacher = compose19(f, prepare19(f, scene), {}).y;
      const student = student19(f, scene, data.weights, 'all', data.best, 0, {});
      const same = (a,b) => a.length === f.n*3 && a.every((v,i) => Number.isFinite(v) && v === b[i]);
      return f.n > 0 && same(left,student) && same(middle,teacher);
    }"""), "Default viewer controls do not reproduce the frozen pair"


def check_offline(page,row):
    # Compare the displayed frame to a separate Node capture, including point order
    # and the quantization used by the canvas lookup table.
    key=views.BEST
    f=views.eval_frame(row,[("all",key,0)],verify=True)
    ix=np.random.default_rng(row["id"]).choice(len(f.index),4096,replace=False)
    actual=page.evaluate("""ix => {
      const rgb = name => $(name).getContext("2d").getImageData(0,0,512,512).data;
      const a=rgb("left"),b=rgb("middle");
      return ix.map(i => {
        const p=cache.f.index[i],k=i*3;
        return [p,...cache.left.subarray(k,k+3),...cache.middle.subarray(k,k+3),
                ...a.subarray(p*4,p*4+3),...b.subarray(p*4,p*4+3)]
      })
    }""",ix.tolist())
    actual=np.asarray(actual)
    expected=np.column_stack([getattr(f,"all_"+key+"_0")[ix],f.teacher[ix]])
    assert np.array_equal(actual[:,0],f.index[ix])
    assert abs(actual[:,1:7]-expected).max()<3e-5
    assert abs(actual[:,7:]-views.encode(expected)).max()<=1


def verify(browser):
    page = browser.new_page(viewport={"width":1440,"height":900})
    errors = []
    page.on("pageerror",lambda e: errors.append(str(e)))
    page.on("console",lambda msg: errors.append(msg.text) if msg.type=="error" else None)
    page.goto(PAGE.as_uri())
    assert not errors,errors
    ui = page.locator
    defaults = page.evaluate("data.best")
    poses = views.p.poses()+json.loads((PAGE.parent/"frozen.json").read_text(encoding="utf8"))["hold"]
    for scene in range(4):
        ui(f'#scenes button[value="{scene}"]').click()
        check_pair(page)
        assert page.evaluate("scene.id") == scene
        check_offline(page,poses[int(ui("#pose").input_value())])
        if scene == 3:
            assert ui("#art").is_hidden()
            assert ui('#reference option[value="prior"]').count() == 0
            assert page.evaluate("cache.right.every((v,i) => v === cache.f.forward[i])")
        else:
            assert ui("#art").is_visible()
            page.evaluate("document.getElementById('art').decode()")

    ui('#scenes button[value="0"]').click()
    ui("#pose").select_option("1")
    check_pair(page)
    ui("#pose").select_option("0")
    check_pair(page)
    ui("#reference").select_option("prior")
    settled(page)
    assert page.evaluate("""() => {
      const y = compose181(cache.f,prepare181(cache.f,scene),{}).y;
      return cache.right.every((v,i) => v===y[i])
    }""")
    ui("#reference").select_option("art")
    settled(page)
    initial = page.evaluate("cache.tag")
    for control in ("#step","#az","#palette"):
        if control == "#az":
            ui(control).press("ArrowRight")
        else:
            ui(control).click()
        settled(page)
        assert page.evaluate("cache.tag") != initial,control
        assert ui("#art").is_hidden(),control
        assert page.evaluate("cache.right.every((v,i) => v === cache.f.forward[i])")
        ui("#reset").click()
        check_pair(page)
        assert page.evaluate("cache.tag") == initial
        assert ui("#art").is_visible()

    ui("#line").select_option("cape")
    ui("#seed").select_option("1")
    for key in ("A","F"):
        ui("#model").select_option(key)
        settled(page)
        assert page.evaluate("""key => {
          const y = student19(cache.f,scene,data.weights,'cape',key,1,{});
          return cache.left.every((v,i) => Number.isFinite(v) && v===y[i])
        }""",key),key
    ui("#reset").click()
    check_pair(page)

    ui("#adjust").click()
    ui("#gain-tone").press("ArrowLeft")
    settled(page)
    assert page.evaluate("gains.tone===.99 && Object.values(gains).slice(1).every(v=>v===1)")
    for i in range(2):
        ui(f'#held button[value="{i}"]').click()
        settled(page)
        assert page.evaluate("""i => {
          const {f,left,middle} = cache;
          const g = Object.fromEntries(Object.keys(layers181).map((k,j)=>[k,data.held[i][j]]));
          const expected = student19(f,scene,wt,'all','M',0,g);
          const teacher = compose19(f,prepare19(f,scene),g).y;
          return Object.keys(g).every(k=>gains[k]===g[k])
            && left.every((v,j)=>v===expected[j] && middle[j]===teacher[j])
        }""",i)
    ui("#adjust").click()
    ui("#reset").click()
    ui("#model").select_option("learned")
    ui("#compare").select_option("finish")
    settled(page)
    assert page.evaluate("""() => {
      const {f,left,middle} = cache;
      const learned = student19(f,scene,wt,'all','M',0,{paint:0,gleam:0,edge:0,grade:0});
      const finish = compose19(f,prepare19(f,scene),{tone:0,air:0,surface:0}).y;
      return left.every((v,i)=>v===learned[i] && middle[i]===finish[i])
    }""")
    ui("#reset").click()
    check_pair(page)

    bypass = """[cache.left,cache.middle].every(a => a.every((v,i) => v === cache.f.forward[i]))"""
    ui("#mix").press("Home")
    settled(page)
    assert page.evaluate(bypass)
    ui("#reset").click()
    buttons = ui("#features button").all()
    assert len(buttons) == 7
    for button in buttons:
        button.click()
        settled(page)
        assert button.get_attribute("aria-pressed") == "false"
    assert page.evaluate(bypass)
    ui("#reset").click()
    check_pair(page)

    ui(".crop").last.click()
    ui("#gray").click()
    assert page.evaluate('document.getElementById("gallery").classList.contains("gray")')
    assert page.evaluate("""() => {
      const transforms = [...document.querySelectorAll('.crop>*')].map(e => e.style.transform);
      return new Set(transforms).size === 1 && transforms[0].includes("scale(2.5)")
    }""")
    ui("#blind").click()
    settled(page)
    assert ui("#model").is_hidden() and ui("#compare").is_hidden()
    ui("#note").fill("Review export check")
    ui("#write").click()
    with page.expect_download() as download:
        ui("#download").click()
    note = json.loads(download.value.path().read_text(encoding="utf8"))[0]
    assert note["blind"] and note["gray"] and note["point"] and note["ref"]==0
    assert sorted(note["order"][:2]) == sorted([defaults,"teacher"])
    assert note["note"]=="Review export check"
    ui("#blind").click()
    settled(page)
    assert note["order"] == page.evaluate("cache.order")
    assert note["order"][:2] == [ui("#model").input_value(),ui("#compare").input_value()]
    ui("#whole").click()
    ui("#reset").click()
    check_pair(page)
    with page.expect_download() as download:
        ui("#save").click()
    png = download.value.path().read_bytes()
    assert png.startswith(b"\x89PNG\r\n\x1a\n")
    assert int.from_bytes(png[16:20],"big") == int.from_bytes(png[20:24],"big") == 512
    for width in (1440,390):
        page.set_viewport_size({"width":width,"height":860})
        assert page.evaluate("document.documentElement.scrollWidth") <= width
    assert not errors,errors
    print("P1.9 Edge replay passed: four scenes, controls, references, review export, PNG and layout.")


if __name__ == "__main__":
    with sync_playwright() as driver:
        browser = driver.chromium.launch(channel="msedge",headless=True)
        try:
            verify(browser)
        finally:
            browser.close()
