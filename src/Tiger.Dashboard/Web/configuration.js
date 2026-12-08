(() => {
    const dialog = document.querySelector("[data-config-dialog]");
    const focusKey = "tiger.config.opener";

    document.querySelectorAll("[data-config-open]").forEach(link => {
        link.addEventListener("click", () => {
            if (link.id) {
                sessionStorage.setItem(focusKey, link.id);
            }
        });
    });

    if (dialog?.hasAttribute("open")) {
        dialog.removeAttribute("open");
        dialog.showModal();
        dialog.querySelector(".config-validation")?.focus();
        dialog.addEventListener("cancel", event => {
            event.preventDefault();
            window.location.assign("/config");
        });
    } else {
        const opener = sessionStorage.getItem(focusKey);
        if (opener) {
            sessionStorage.removeItem(focusKey);
            document.getElementById(opener)?.focus();
        }
    }
})();
