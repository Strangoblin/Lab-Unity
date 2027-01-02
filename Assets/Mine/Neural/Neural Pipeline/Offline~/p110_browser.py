"""Exercise the packaged P1.10 replay in Edge against the published P1.9 frame."""
from pathlib import Path

from playwright.sync_api import sync_playwright


RESULTS = Path(__file__).resolve().parent / "results"


def settled(page):
    # Clear queued UI events, including the 224 px preview used during drags.
    page.evaluate("() => new Promise(done => requestAnimationFrame(() => requestAnimationFrame(() => done(true))))")
    page.wait_for_function("cache?.f?.cam.w === 512 && !!cache.left && !!cache.middle")


def pair(page):
    """Digest entire foreground buffers in linear space, independent of PNG encoding."""
    settled(page)
    return page.evaluate("""() => Promise.all([cache.left, cache.middle].map(async a => {
      if (!cache.f.n || a.length !== cache.f.n*3 || !a.every(Number.isFinite))
        throw Error("Invalid RGB frame");
      return Array.from(new Uint8Array(await crypto.subtle.digest("SHA-256",a)))
    }))""")


def verify(browser):
    page = browser.new_page(viewport={"width":1440,"height":920})
    ui = page.locator
    errors = []
    page.on("pageerror",lambda err: errors.append(str(err)))
    page.on("console",lambda msg: errors.append(msg.text) if msg.type=="error" else None)

    # Use the original viewer itself, not the P1.10 implementation of the old paths.
    page.goto((RESULTS/"P19/compare.html").as_uri())
    ui('#scenes button[value="2"]').click()
    assert ui("#pose").input_value()=="12"
    baseline = pair(page)
    page.goto((RESULTS/"P110/compare.html").as_uri())
    current = pair(page)
    assert page.evaluate("cache.ref===12 && cache.order.join()==='student,teacher,art' && cache.t===1")
    assert all(a!=b for a,b in zip(current,baseline)), "No change with the new highlight style"
    assert ui("#art").is_visible()
    page.evaluate("document.getElementById('art').decode()")

    ui("#playback").click()
    page.wait_for_function("Number(document.getElementById('scrub').value)>1")
    ui("#motion").click()
    assert ui("#inspector").is_visible()
    for part in range(4):
        ui("#detail").select_option(index=part)
        ui("#scrub").press("Home")
        before=page.evaluate("Array.from(document.querySelectorAll('#clips canvas'),c=>c.toDataURL())")
        ui("#scrub").press("End")
        after=page.evaluate("Array.from(document.querySelectorAll('#clips canvas'),c=>c.toDataURL())")
        assert all(a!=b for a,b in zip(before,after)),part
        ui("#prev").click()
        assert ui("#meter").inner_text()=="99%"
        ui("#next").click()
        ui("#contrast").select_option("linear")
        assert page.evaluate("""() => {
          const panels=document.querySelectorAll('#clips canvas');
          return panels[0].toDataURL()===panels[2].toDataURL()
        }""")
        ui("#contrast").select_option("three")
    ui("#dismiss").click()
    assert pair(page)==current

    def stop(pct):
        ui(f'#stops button[value="{pct}"]').click()
        result = pair(page)
        assert int(ui("#styleMix").input_value())==pct
        assert page.evaluate("cache.t")==pct/100
        return result

    assert stop(0)==baseline, "Zero style must recover both published P1.9 outputs"
    samples = [baseline,stop(25),stop(50),stop(75),stop(100)]
    assert samples[-1]==current
    for side in zip(*samples):
        assert len({bytes(row) for row in side})==5, "Style control not applied"
    ui("#styleMix").press("ArrowLeft")
    settled(page)
    assert page.evaluate("cache.t===0.99")
    stop(75)
    ui("#model").select_option("frozen")
    ui("#compare").select_option("old")
    assert pair(page)==baseline
    ui("#model").select_option("shared")
    ui("#compare").select_option("linear")
    shared = pair(page)
    assert all(a!=b for a,b in zip(shared,baseline))
    assert shared[1]!=samples[3][1], "Teacher path unexpectedly equal to endpoint blending"

    ui("#reset").click()
    assert pair(page)==current
    ui("#seed").select_option("1")
    reseeded = pair(page)
    assert reseeded[0]!=current[0] and reseeded[1]==current[1]
    ui("#glow").click()
    isolated = pair(page)
    assert ui("#glow").get_attribute("aria-pressed")=="true" and ui("#art").is_visible()
    assert all(a!=b for a,b in zip(isolated,reseeded))
    assert page.evaluate("""() => ['left','middle'].every((id,i) => {
      const a=cache[id], expected=cache.views.get(cache.order[i]).glow;
      const ctx=document.getElementById(id).getContext("2d");
      return a.some(v=>v>0) && a.every((v,j)=>v===expected[j])
         && ctx.getImageData(0,0,1,1).data.join()==="0,0,0,255"
    })""")
    ui("#glow").click()
    assert pair(page)==reseeded
    ui("#reset").click()
    assert pair(page)==current

    for key in ("#step","#az","#el"):
        if key=="#step":
            ui(key).click()
        else:
            ui(key).press("ArrowRight")
        assert pair(page)!=current
        assert ui("#art").is_hidden() and ui("#reference").input_value()=="old"
        ui("#align").click()
        assert pair(page)==current and ui("#art").is_visible()
    ui(".crop").last.click()
    assert page.evaluate("""() => {
      const t=Array.from(document.querySelectorAll(".crop>*"),el=>el.style.transform);
      return new Set(t).size===1 && t[0].includes("scale(2.5)")
    }""")
    ui("#whole").click()

    for scene in (0,1,3):
        ui(f'#scenes button[value="{scene}"]').click()
        pair(page)
        assert page.evaluate("cache.scene.id")==scene
        assert ui("#art").is_visible()==(scene<3)
    assert ui("#reference").input_value()=="old"
    ui("#pose").select_option(index=1)
    settled(page)
    assert page.evaluate("cache.ref")==int(ui("#pose").input_value())
    ui("#reference").select_option("forward")
    settled(page)
    assert page.evaluate("cache.right.every((x,i)=>x===cache.f.forward[i])")

    ui("#saveTarget").select_option("middle")
    with page.expect_download() as item:
        ui("#save").click()
    png = item.value.path().read_bytes()
    assert png.startswith(b"\x89PNG\r\n\x1a\n")
    assert int.from_bytes(png[16:20],"big")==int.from_bytes(png[20:24],"big")==512
    for width in (1440,390):
        page.set_viewport_size({"width":width,"height":860})
        assert page.evaluate("document.documentElement.scrollWidth")<=width
    assert not errors, errors
    print("P1.10 Edge passed: P1.9 rollback, 4 animated regions, style sweep, isolated light, four scenes, PNG and layout.")


if __name__=="__main__":
    with sync_playwright() as driver:
        browser = driver.chromium.launch(channel="msedge",headless=True)
        try:
            verify(browser)
        finally:
            browser.close()
