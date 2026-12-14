"use strict";

(function () {
    const loading = document.getElementById("agent-loading");
    const main = document.querySelector("main");
    document.addEventListener("click", function (event) {
        const link = event.target instanceof Element ? event.target.closest("a") : null;
        if (event.defaultPrevented || event.button !== 0 || event.ctrlKey || event.metaKey
            || event.shiftKey || event.altKey || !link || link.target === "_blank") {
            return;
        }
        const url = new URL(link.href);
        if (url.hash && url.pathname === location.pathname && url.search === location.search) {
            return;
        }
        if (url.origin === location.origin && (url.pathname === "/agents" || url.pathname.startsWith("/agents/"))) {
            loading.hidden = false;
            main.setAttribute("aria-busy", "true");
        }
    });
    window.addEventListener("pageshow", function () {
        loading.hidden = true;
        main.removeAttribute("aria-busy");
    });
    const filter = document.getElementById("agent-filter");
    if (filter) {
        document.getElementById("agent-filter-apply").hidden = true;
        filter.addEventListener("change", function () {
            loading.hidden = false;
            main.setAttribute("aria-busy", "true");
            filter.submit();
        });
    }
})();
