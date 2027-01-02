"""Check the P2.0 pilot replay against published P1.10 outputs in Edge."""
import base64

from playwright.sync_api import sync_playwright

from p110_browser import RESULTS, pair, settled


STUDENTS = ("full", "coords", "labels", "plain", "geometry")


def verify(browser):
    page = browser.new_page(viewport={"width": 1440, "height": 920})
    ui = page.locator
    errors = []
    page.on("pageerror", lambda err: errors.append(str(err)))
    page.on("console", lambda msg: errors.append(msg.text) if msg.type == "error" else None)

    def stop(pct):
        ui(f'#stops button[value="{pct}"]').click()
        result = pair(page)
        assert int(ui("#styleMix").input_value()) == pct
        assert page.evaluate("cache.t") == pct / 100
        return result

    def route(i, keys):
        ui(f'#routes button[value="{i}"]').click()
        result = pair(page)
        assert page.evaluate("cache.order") == keys.split(), i
        return result

    # Compare full linear RGB buffers before display quantization. At zero the
    # P1.10 student and teacher are the P1.9 M base and the unmodified teacher.
    page.goto((RESULTS / "P110/compare.html").as_uri())
    settled(page)
    assert page.evaluate("cache.ref===12 && cache.order.join()==='student,teacher,art'")
    published = {pct: stop(pct) for pct in (0, 25, 75)}
    page.goto((RESULTS / "P111/compare.html").as_uri())
    default = pair(page)
    assert page.evaluate("cache.ref===12 && cache.t===.75 && cache.order.join()==='full,target,oracle'")
    assert default[1] == published[75][1]
    assert page.evaluate("""async () => Array.from(new Uint8Array(
        await crypto.subtle.digest('SHA-256', cache.right)))""") == published[75][0]

    ui("#model").select_option("oracle")
    for pct in (25, 75):
        assert stop(pct) == published[pct], pct
        assert "留出" in ui("#sample").inner_text()

    base, old = published[0]
    stop(0)
    for name in STUDENTS:
        ui("#model").select_option(name)
        assert pair(page) == [base, old], name
    ui("#glow").click()
    settled(page)
    assert page.evaluate("[cache.left,cache.middle,cache.right].every(a=>a.every(v=>v===0))")
    ui("#glow").click()
    stop(75)
    observed = {}
    for name in STUDENTS:
        ui("#model").select_option(name)
        left, middle = pair(page)
        assert left != base and middle == published[75][1], name
        observed[name] = bytes(left)
    assert len(set(observed.values())) == len(STUDENTS)
    # Recreate an unrelated small frame with teacher and P1.10 student disabled.
    # In particular the plain, labels and geometry branches must not need chart110.
    assert page.evaluate("""() => {
        const fail=()=>{throw Error('Unexpected access to P1.10 stroke code')};
        const old=[render110,chart110,pigment110];
        const valid=a=>a.every(Number.isFinite) && a.some(v=>v>0);
        try {
            render110=pigment110=fail;
            for(const key of ['plain','labels','geometry','coords','full']){
                chart110=['coords','full'].includes(key)?old[1]:fail;
                const scene=buildGeometry(3), f=enriched(scene,data.poses[65].pose,96,96);
                const needed={weights:data.weights,net:data.net};
                const out=render111(f,scene,needed,0,.75,key);
                if(!valid(out.y)||!valid(out.delta))return false;
            }
            return true;
        } finally { [render110,chart110,pigment110]=old }
    }""")
    assert route(0, "full target oracle") == default
    assert route(1, "off target full") == [old, default[1]]
    for i, keys in enumerate(("coords full target", "labels full target", "plain geometry target"), 2):
        a, b = route(i, keys)
        assert [bytes(a), bytes(b)] == [observed[k] for k in keys.split()[:2]]
    assert route(0, "full target oracle") == default

    ui("#glow").click()
    isolated = pair(page)
    assert ui("#glow").get_attribute("aria-pressed") == "true"
    assert all(a != b for a, b in zip(isolated, default))
    assert page.evaluate("""() => ['left','middle','right'].every((id,i) => {
        const a=cache[id], d=cache.views.get(cache.order[i]).delta;
        const ctx=document.getElementById(id).getContext('2d');
        return a.length===cache.f.n*3 && a.some(v=>v>0)
            && a.every((v,j)=>Number.isFinite(v) && v>=0 && v===d[j])
            && ctx.getImageData(0,0,1,1).data.join()==='0,0,0,255';
    })""")
    ui("#glow").click()
    assert pair(page) == default
    samples = [stop(pct) for pct in (0, 25, 50, 75, 100)]
    for side in zip(*samples):
        assert len({bytes(a) for a in side}) == 5
    ui("#styleMix").press("ArrowLeft")
    settled(page)
    assert page.evaluate("cache.t===.99")
    stop(75)
    ui("#seed").select_option("1")
    reseeded = pair(page)
    assert reseeded[0] != default[0] and reseeded[1] == default[1]
    ui("#reset").click()
    assert pair(page) == default

    route(5, "full target art")
    assert ui("#art").is_visible()
    page.evaluate("document.getElementById('art').decode()")
    for key in ("#step", "#az", "#el"):
        if key == "#step":
            ui(key).click()
        else:
            ui(key).press("ArrowRight")
        assert pair(page) != default
        assert ui("#art").is_hidden() and ui("#reference").input_value() == "off"
        ui("#align").click()
        assert pair(page) == default and ui("#art").is_visible()
    ui(".crop").last.click()
    assert page.evaluate("""() => {
        const transforms=Array.from(document.querySelectorAll('.crop>*'),el=>el.style.transform);
        return new Set(transforms).size===1 && transforms[0].includes("scale(2.5)")
    }""")
    ui("#whole").click()
    for scene in (0, 1, 3):
        ui(f'#scenes button[value="{scene}"]').click()
        pair(page)
        assert page.evaluate("cache.scene.id") == scene
        assert ui("#art").is_visible() == (scene < 3)
    assert ui("#reference").input_value() == "off"
    ui("#pose").select_option(index=1)
    settled(page)
    assert page.evaluate("cache.ref") == int(ui("#pose").input_value())
    ui("#saveTarget").select_option("middle")
    with page.expect_download() as item:
        ui("#save").click()
    png = item.value.path().read_bytes()
    assert png.startswith(b"\x89PNG\r\n\x1a\n")
    assert int.from_bytes(png[16:20], "big") == int.from_bytes(png[20:24], "big") == 512
    expected = page.evaluate("document.getElementById('middle').toDataURL().split(',')[1]")
    assert png == base64.b64decode(expected)
    for width in (1440, 390):
        page.set_viewport_size({"width": width, "height": 860})
        assert page.evaluate("document.documentElement.scrollWidth") <= width
    assert not errors, errors
    print("P2.0 pilot Edge passed: P1.10 references, five students, differences, controls, PNG and layout.")


if __name__ == "__main__":
    with sync_playwright() as driver:
        browser = driver.chromium.launch(channel="msedge", headless=True)
        try:
            verify(browser)
        finally:
            browser.close()
