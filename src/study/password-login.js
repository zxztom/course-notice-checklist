// This runs only on the ordinary Chaoxing inbox password form. All special
// verification and consent flows stay with the user.
(function (credentials) {
    if (window.top !== window || location.origin !== "https://passport2.chaoxing.com" || location.pathname !== "/login") {
        return "manual";
    }
    if (document.readyState !== "complete") return "wait";

    const account = document.getElementById("phone");
    const password = document.getElementById("pwd");
    const button = document.getElementById("loginBtn");
    const target = document.getElementById("refer");
    const form = account instanceof HTMLInputElement && account.form;
    const visible = element => !!element && Array.from(element.getClientRects()).some(rect => rect.width > 0 && rect.height > 0) &&
        getComputedStyle(element).visibility === "visible";
    if (!form || !(password instanceof HTMLInputElement) || !(button instanceof HTMLButtonElement) ||
        password.form !== form || button.form !== form || !(target instanceof HTMLInputElement) || target.form !== form ||
        account.type !== "text" || password.type !== "password" || button.type !== "button" ||
        new URL(form.action).origin !== location.origin || !/^loginByPhoneAndPwd\(\);?$/.test(button.getAttribute("onclick") || "") ||
        ![account,password,button].every(element => visible(element) && !element.matches(":disabled")) ||
        account.readOnly || password.readOnly || account.value || password.value) return "manual";

    let callback;
    try {
        callback = new URL(/^https?%3a/i.test(target.value) ? decodeURIComponent(target.value) : target.value);
    } catch {
        return "manual";
    }
    if (!['https:', 'http:'].includes(callback.protocol) || callback.host !== "notice.chaoxing.com" ||
        callback.username || callback.password || callback.pathname !== "/pc/notice/myNotice" || callback.search || callback.hash) {
        return "manual";
    }

    const enabledFlag = id => {
        const field = document.getElementById(id);
        return field && !["", "0", "false"].includes(field.value.trim().toLowerCase());
    };
    if (enabledFlag("needVcode") || enabledFlag("doubleFactorLogin") ||
        Array.from(document.querySelectorAll("#captcha, [role='dialog'], dialog[open], [aria-modal='true'], #passportAgreement input[type='checkbox'], #validateCode, input[autocomplete='one-time-code']")).some(visible) ||
        Array.from(form.querySelectorAll("input, select, textarea")).some(element => element !== account && element !== password && visible(element))) {
        return "manual";
    }
    if (credentials === null) return "ready";
    if ((account.maxLength > 0 && credentials.account.length > account.maxLength) ||
        (password.maxLength > 0 && credentials.password.length > password.maxLength)) return "manual";

    const set = Object.getOwnPropertyDescriptor(HTMLInputElement.prototype, "value").set;
    for (const [element, value] of [[account, credentials.account], [password, credentials.password]]) {
        set.call(element,value);
        element.dispatchEvent(new Event("input", {bubbles:true}));
        element.dispatchEvent(new Event("change", {bubbles:true}));
    }
    button.click();
    return "submitted";
})
