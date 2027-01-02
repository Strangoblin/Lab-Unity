"""Exercise published P2 offline galleries with Edge. Usage: python -B p2_browser.py P20 P21 P22"""
from pathlib import Path
import sys

from playwright.sync_api import sync_playwright


RESULTS = Path(__file__).resolve().parent / "results"


def verify(browser, path):
    errors = []
    page = browser.new_page(viewport={"width": 1440, "height": 920})
    ui = page.locator
    page.on("pageerror", lambda err: errors.append(str(err)))
    page.on("console", lambda msg: errors.append(msg.text) if msg.type == "error" else None)
    page.set_default_timeout(6000)
    page.goto(path.as_uri())

    def settled():
        page.wait_for_selector('body[data-ready="true"]')
        assert ui("#status").get_attribute("data-error") == "false"
        assert not errors, errors

    def choose(selector, value):
        ui(selector).select_option(str(value))
        settled()

    def click(selector):
        ui(selector).click()
        settled()

    def layout():
        for width in (1440, 390, 320):
            page.set_viewport_size({"width": width, "height": 920})
            assert page.evaluate("document.documentElement.scrollWidth") <= width, width
        page.set_viewport_size({"width": 1440, "height": 920})

    settled()
    data = page.evaluate("data")
    frames, methods = data["frames"], data["methods"]
    assert page.title() == data["title"] and len(frames) > 1
    assert page.evaluate("cards.map(c=>c.pick.value)") == data["defaults"]
    assert ui("#frame option").count() == len(frames)
    count = page.evaluate("""async () => {
        const paths=[...new Set(frames.flatMap(f=>Object.values(f.images)).filter(Boolean))];
        for(let i=0;i<paths.length;i+=8){
            await Promise.all(paths.slice(i,i+8).map(async path=>{
                const img=new Image();
                img.src=path;
                await img.decode();
                if(!img.naturalWidth || img.naturalWidth!==img.naturalHeight)
                    throw Error("Invalid image dimensions "+path);
            }));
        }
        return paths.length;
    }""")
    layout()
    click("#prev")
    assert int(ui("#frame").input_value()) == len(frames) - 1
    click("#next")
    assert ui("#frame").input_value() == "0"
    choose("#group", frames[-1]["group"])
    assert ui("#frame option").count() == sum(f["group"] == frames[-1]["group"] for f in frames)
    choose("#group", "")

    base, student = data["base"], data["student"]
    layers = data.get("layers", [])
    # Use the same column for both endpoints to include layout and compositing.
    index = next(i for i, f in enumerate(frames) if f["images"].get(student) and f["images"].get(base))
    choose("#frame", index)
    a, b, c = (f"article:nth-child({i}) select" for i in range(1, 4))
    choose(a, base)
    choose(b, base)
    choose(c, student)
    crop = ui("article:nth-child(2) .crop")
    # Edge rounds the clip outwards, which otherwise includes the selector's
    # bottom border on fractional CSS pixels. Compare the interior directly.
    box = crop.bounding_box()
    clip = dict(x=int(box["x"]) + 1, y=int(box["y"]) + 1,
                width=int(box["width"]) - 2, height=int(box["height"]) - 2)
    original = page.screenshot(clip=clip)
    choose(b, student)
    ui("#strength").press("Home")
    assert original == page.screenshot(clip=clip), "zero strength must show the original forward image"
    ui("#strength").fill("50")
    assert page.evaluate("cards.map(c=>c.stack.querySelector('.effect').style.opacity)") == ["1", "0.5", "0.5"]
    ui("#strength").press("End")
    assert ui("#percent").inner_text() == "100%"
    for layer in layers:
        i = next((i for i, f in enumerate(frames) if f["images"].get(layer["key"]) and f["images"].get(student)), None)
        if i is None:
            continue
        choose("#frame", i)
        choose("#layer", layer["key"])
        ui("#amount").press("Home")
        assert page.evaluate("""() => {
            const effect=cards[1].stack.querySelector('.effect');
            return effect.lastChild.style.opacity==='0' &&
                effect.firstChild.getAttribute('src')===frame.images[$('layer').value];
        }""")
        ui("#amount").press("End")
    choose("#frame", index)
    crop.click()
    assert page.evaluate("zoom===3 && new Set(cards.map(c=>c.stack.style.transform)).size===1")
    before = page.evaluate("x")
    rect = crop.bounding_box()
    page.mouse.move(rect["x"] + 100, rect["y"] + 100)
    page.mouse.down()
    page.mouse.move(rect["x"] + 140, rect["y"] + 130, steps=3)
    page.mouse.up()
    assert page.evaluate("x") > before and page.evaluate("new Set(cards.map(c=>c.stack.style.transform)).size===1")
    click("#fit")
    ui("#scale").fill("2.5")
    assert page.evaluate("zoom===2.5")
    click("#wipe")
    layout()
    for pair in ("01", "12", "02"):
        choose("#pair", pair)
        assert ui("#slider .paint").count() == 2
        assert ui("article:visible").count() == 2
    ui("#split").fill("25")
    assert page.evaluate("document.querySelectorAll('.paint')[1].style.clipPath.includes('25%')")
    box = ui("#slider .crop").bounding_box()
    page.mouse.move(box["x"] + box["width"] / 4, box["y"] + box["height"] / 2)
    page.mouse.down()
    page.mouse.move(box["x"] + box["width"] * .75, box["y"] + box["height"] / 2, steps=4)
    page.mouse.up()
    assert abs(int(ui("#split").input_value()) - 75) <= 1
    missing = next(((i, m["key"]) for i, f in enumerate(frames) for m in methods if not f["images"].get(m["key"])), None)
    if missing:
        choose("#frame", missing[0])
        choose(a, missing[1])
        assert ui("#slider .absent").is_visible() and ui("#split").is_disabled()
        click("#triptych")
        assert ui("article:nth-child(1) .absent").is_visible()
        choose(a, next(m["key"] for m in methods if frames[missing[0]]["images"].get(m["key"])))
        assert ui("article:nth-child(1) .image").is_visible()
    click("#reset")
    orbit = data.get("orbit")
    if sum(f["group"] == orbit for f in frames) >= 2:
        ui("#play").click()
        assert ui("#group").input_value() == orbit
        start = ui("#frame").input_value()
        page.wait_for_function("initial => document.querySelector('#frame').value !== initial", arg=start)
        click("#play")
        assert ui("#play").get_attribute("aria-pressed") == "false"
        click("#reset")
    else:
        assert ui("#play").is_hidden()
    assert page.evaluate("""zoom===1 && !playing && $('frame').value==='0' && $('strength').value==='100'
        && $('pair').hidden && cards.every((c,i)=>c.pick.value===defaults[i])""")
    assert not errors, errors
    page.close()
    print(f"{path.parent.name}: Edge passed, {len(frames)} frames, {count} unique images, "
          f"{len(methods)} methods, {len(layers)} layer controls.")


if __name__ == "__main__":
    with sync_playwright() as driver:
        edge = driver.chromium.launch(channel="msedge", headless=True)
        try:
            for arg in sys.argv[1:] or ["P20", "P21", "P22"]:
                target = Path(arg).resolve() if arg.lower().endswith(".html") else RESULTS / arg / "compare.html"
                verify(edge, target)
        finally:
            edge.close()
