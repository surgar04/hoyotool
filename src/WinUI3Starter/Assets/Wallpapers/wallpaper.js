const view = window.chrome.webview;
const host = document.getElementById("wallpaper");
let wallpaper;
let active = false;
let ready = false;
let failed = false;
let resizeTimer;

const targetScale = () => Math.min(1, 1920 / Math.max(1, innerWidth, innerHeight));

function fail(error) {
    if (failed) return;
    failed = true;
    if (error) console.warn("Wallpaper rendering failed", error);
    try {
        wallpaper?.destroy({ releasePkgCache: true });
    } finally {
        view.postMessage("failed");
    }
}

function updatePlayback() {
    if (!ready || failed) return;
    if (active && !document.hidden) wallpaper.resume();
    else wallpaper.pause();
}

async function load(options) {
    try {
        const { createScene, httpSource } = await import("./engine/webwallgl.mjs");
        const source = httpSource(options.baseUrl);
        wallpaper = createScene(host, {
            fit: "cover", fps: options.fps, renderDpr: targetScale(), videoTexScale: 0,
            autoplay: false, volume: options.muted ? 0 : 1,
            autoQuality: true, scripts: options.sceneScripts,
            localAssets: options.localAssets ? "fonts" : "off", webSandbox: "strict",
            media: null
        });
        wallpaper.on("error", fail);
        const timeout = setTimeout(fail, 45000);
        try {
            await wallpaper.load(source);
            if (failed) return;
            wallpaper.setVolume(options.muted ? 0 : 1);
            ready = true;
            updatePlayback();
            view.postMessage("ready");
        } finally {
            clearTimeout(timeout);
        }
    } catch (error) {
        fail(error);
    }
}

view.addEventListener("message", ({ data: message }) => {
    if (message.type === "load" && !wallpaper) {
        active = message.active;
        void load(message);
    } else if (message.type === "active") {
        active = message.active;
        updatePlayback();
    } else if (message.type === "pointer" && ready && active) {
        wallpaper.pushPointer(message.x, message.y, 0, 0);
    } else if (message.type === "pointerleave" && ready) {
        wallpaper.pointerLeave();
    }
});
document.addEventListener("visibilitychange", updatePlayback);
window.addEventListener("resize", () => {
    if (!ready || failed) return;
    clearTimeout(resizeTimer);
    resizeTimer = setTimeout(() => wallpaper.setRenderDpr(targetScale()), 180);
});
view.postMessage("boot");
