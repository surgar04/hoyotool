"use strict";

const bridge = window.chrome.webview;
const message = document.getElementById("message");

bridge.addEventListener("message", ({ data: options }) => {
    const legacy = options.version === 3;
    const loader = document.createElement("script");
    loader.src = legacy
        ? "https://static.geetest.com/static/js/gt.0.5.0.js"
        : "https://static.geetest.com/v4/gt4.js";

    const showError = () => {
        clearTimeout(loadTimeout);
        message.textContent = "验证组件加载失败，请关闭弹窗后重试。";
        bridge.postMessage("widget-error");
    };
    const loadTimeout = setTimeout(showError, 25000);
    const attach = (captcha) => {
        captcha.onReady(() => {
            clearTimeout(loadTimeout);
            message.textContent = "请点击下方控件，按提示完成验证。";
            bridge.postMessage("widget-ready");
        });
        captcha.onSuccess(() => {
            const answer = captcha.getValidate();
            if (!answer) {
                message.textContent = "未取得验证结果，请重新完成验证。";
                return;
            }
            const fields = legacy
                ? ["geetest_challenge", "geetest_validate", "geetest_seccode"]
                : ["lot_number", "pass_token", "gen_time", "captcha_output"];
            bridge.postMessage(Object.fromEntries(fields.map(field => [field, answer[field]])));
        });
        captcha.onError(showError);
        captcha.appendTo("#captcha");
    };

    loader.onerror = showError;
    loader.onload = () => {
        try {
            if (legacy) {
                window.initGeetest({
                    gt: options.captchaId, challenge: options.challenge, api_server: options.apiServer,
                    https: true, new_captcha: true, offline: false, product: "popup", lang: "zh-cn"
                }, attach);
            } else {
                window.initGeetest4({
                    captchaId: options.captchaId, riskType: options.riskType ?? undefined,
                    product: "popup", language: "zho", onError: showError
                }, attach);
            }
        } catch {
            showError();
        }
    };
    document.head.append(loader);
}, { once: true });

bridge.postMessage("page-ready");
