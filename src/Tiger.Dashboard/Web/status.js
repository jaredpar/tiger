// Status page (OPS-1) live tail. Polls /status/entries every 5 seconds and appends new entries to
// the log region only, so the severity filter, follow/pause state and scroll position are kept.
// All log text is set with textContent, never parsed as HTML.
"use strict";

(function () {
    const pollMs = 5000;
    const log = document.getElementById("log");
    if (!log) {
        return;
    }

    const live = document.getElementById("log-live");
    const disconnected = document.getElementById("log-disconnected");
    const notice = document.getElementById("log-notice");
    const paused = document.getElementById("log-paused");
    const latest = document.getElementById("log-latest");
    const empty = document.getElementById("log-empty");
    const capacity = Number(log.dataset.capacity);
    let problemsOnly = log.classList.contains("log-problems");
    let logId = log.dataset.logId;
    let after = Number(log.dataset.after);
    let following = true;

    function isAtBottom() {
        return log.scrollHeight - log.scrollTop - log.clientHeight < 4;
    }

    function setFollowing(value) {
        following = value;
        paused.hidden = value;
    }

    function scrollToLatest() {
        log.scrollTop = log.scrollHeight;
    }

    function showNotice(text) {
        notice.textContent = text;
        notice.hidden = false;
    }

    function span(className, text) {
        const element = document.createElement("span");
        element.className = className;
        element.textContent = text;
        return element;
    }

    function render(entry) {
        const item = document.createElement("li");
        item.className = "log-entry level-" + entry.level;
        item.dataset.seq = String(entry.sequence);
        const time = document.createElement("time");
        time.dateTime = entry.timestamp;
        time.textContent = entry.time;
        const label = entry.level.charAt(0).toUpperCase() + entry.level.slice(1);
        item.append(time, " ", span("log-level", label), " ", span("log-service", entry.service), " ", span("log-message", entry.message));
        return item;
    }

    // Keeps the DOM to the server's bounded history: entries evicted there (sequence below
    // oldest) are removed here, and never more than capacity entries are kept.
    function trim(oldest) {
        while (log.firstElementChild && (Number(log.firstElementChild.dataset.seq) < oldest || log.childElementCount > capacity)) {
            log.firstElementChild.remove();
        }
    }

    // Returns true when the client must resynchronize immediately.
    function apply(data) {
        if (data.logId !== logId) {
            log.replaceChildren();
            logId = data.logId;
            after = 0;
            showNotice("Tiger serve restarted, so earlier entries are gone. Showing the log of the new process.");
            return true;
        }

        if (data.oldest > after + 1) {
            showNotice((data.oldest - after - 1) + " entries were dropped from the " + capacity + "-entry history before this page received them.");
        }

        for (const entry of data.entries) {
            if (entry.sequence <= after) {
                continue;
            }

            after = entry.sequence;
            log.append(render(entry));
        }

        after = Math.max(after, data.latest);
        const heightBefore = log.scrollHeight;
        trim(data.oldest);
        updateEmpty();
        if (following) {
            scrollToLatest();
        }
        else {
            // Removing evicted entries above the view must not move what the user is reading.
            log.scrollTop -= heightBefore - log.scrollHeight;
        }

        return false;
    }

    async function poll() {
        let resync = false;
        try {
            const response = await fetch("/status/entries?after=" + after, { cache: "no-store", headers: { Accept: "application/json" } });
            if (!response.ok) {
                throw new Error("HTTP " + response.status);
            }

            const data = await response.json();
            disconnected.hidden = true;
            resync = apply(data);
        }
        catch (error) {
            disconnected.hidden = false;
        }

        setTimeout(poll, resync ? 0 : pollMs);
    }

    function isProblem(item) {
        return item.classList.contains("level-warning") || item.classList.contains("level-error");
    }

    function updateEmpty() {
        let any = false;
        for (const item of log.children) {
            if (!problemsOnly || isProblem(item)) {
                any = true;
                break;
            }
        }

        empty.textContent = problemsOnly ? empty.dataset.problems : empty.dataset.all;
        empty.hidden = any;
    }

    // Switches the severity filter in place. The log keeps every retained entry and the
    // log-problems class hides Info and Success, so nothing is refetched. While following, the
    // view stays at the latest entry; while paused, the first entry at the top of the view that
    // remains visible under the new filter stays in the same place.
    function setFilter(value) {
        if (value === problemsOnly) {
            return;
        }

        let anchor = null;
        let offset = 0;
        if (!following) {
            for (const item of log.children) {
                if (item.offsetHeight > 0 && item.offsetTop + item.offsetHeight > log.scrollTop) {
                    anchor = item;
                    break;
                }
            }

            while (anchor && value && !isProblem(anchor)) {
                anchor = anchor.nextElementSibling;
            }

            if (anchor) {
                offset = anchor.offsetTop - log.scrollTop;
            }
        }

        problemsOnly = value;
        log.classList.toggle("log-problems", value);
        log.dataset.filter = value ? "problems" : "all";
        updateEmpty();
        if (anchor) {
            log.scrollTop = anchor.offsetTop - offset;
        }
        else {
            setFollowing(true);
            scrollToLatest();
        }
    }

    for (const link of document.querySelectorAll(".log-filter a[data-filter]")) {
        link.addEventListener("click", function (event) {
            event.preventDefault();
            setFilter(link.dataset.filter === "problems");
            for (const other of document.querySelectorAll(".log-filter a[data-filter]")) {
                if (other === link) {
                    other.setAttribute("aria-current", "page");
                }
                else {
                    other.removeAttribute("aria-current");
                }
            }

            history.replaceState(null, "", link.href);
        });
    }

    log.addEventListener("scroll", function () {
        setFollowing(isAtBottom());
    });
    latest.addEventListener("click", function () {
        setFollowing(true);
        scrollToLatest();
    });

    live.hidden = false;
    scrollToLatest();
    setTimeout(poll, pollMs);
})();
