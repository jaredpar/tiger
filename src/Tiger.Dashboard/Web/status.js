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
    const form = document.querySelector(".log-filter");
    const levelsMenu = form.querySelector("details.levels");
    const levelsSummary = document.getElementById("log-levels-summary");
    const levelBoxes = Array.from(form.querySelectorAll("input[name=level]"));
    const search = document.getElementById("log-search");
    const capacity = Number(log.dataset.capacity);
    const allLevels = levelBoxes.map(function (box) { return box.value; });
    let levels = selectedLevels();
    let query = search.value.trim().toLowerCase();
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
        item.hidden = !matchesQuery(item, query);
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
        updateCounts();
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

    function selectedLevels() {
        return new Set(levelBoxes.filter(function (box) { return box.checked; }).map(function (box) { return box.value; }));
    }

    function levelOf(item) {
        return allLevels.find(function (level) { return item.classList.contains("level-" + level); });
    }

    // Same rule as the server: a case-insensitive substring of the service or the message.
    function matchesQuery(item, text) {
        if (!text) {
            return true;
        }

        return item.querySelector(".log-service").textContent.toLowerCase().includes(text)
            || item.querySelector(".log-message").textContent.toLowerCase().includes(text);
    }

    function isShown(item, levelSet, text) {
        return levelSet.has(levelOf(item)) && matchesQuery(item, text);
    }

    function updateEmpty() {
        let any = false;
        for (const item of log.children) {
            if (isShown(item, levels, query)) {
                any = true;
                break;
            }
        }

        empty.textContent = log.childElementCount === 0 ? empty.dataset.none : empty.dataset.filtered;
        empty.hidden = any;
    }

    function updateCounts() {
        const counts = {};
        for (const item of log.children) {
            const level = levelOf(item);
            counts[level] = (counts[level] || 0) + 1;
        }

        for (const count of form.querySelectorAll(".level-count")) {
            count.textContent = String(counts[count.dataset.level] || 0);
        }
    }

    function levelsText() {
        if (levels.size === allLevels.length) {
            return "All";
        }

        if (levels.size === 0) {
            return "None";
        }

        return allLevels.filter(function (level) { return levels.has(level); })
            .map(function (level) { return level.charAt(0).toUpperCase() + level.slice(1); })
            .join(", ");
    }

    // Mirrors the server's query format: no level parameter means all levels, and "none" (not a
    // level) keeps an empty selection across reloads.
    function syncUrl() {
        const params = new URLSearchParams();
        if (levels.size !== allLevels.length) {
            const selected = allLevels.filter(function (level) { return levels.has(level); });
            for (const level of selected.length > 0 ? selected : ["none"]) {
                params.append("level", level);
            }
        }

        const text = search.value.trim();
        if (text) {
            params.set("q", text);
        }

        const suffix = params.toString();
        history.replaceState(null, "", location.pathname + (suffix ? "?" + suffix : ""));
    }

    // Re-filters in place from the current controls. The log keeps every retained entry,
    // hide-{level} classes hide unselected levels and the hidden attribute hides search misses,
    // so nothing is refetched. While following, the view stays at the latest entry; while paused,
    // the first entry at the top of the view that remains visible under the new filter stays in
    // the same place.
    function applyFilter() {
        const newLevels = selectedLevels();
        const newQuery = search.value.trim().toLowerCase();
        let anchor = null;
        let offset = 0;
        if (!following) {
            for (const item of log.children) {
                if (item.offsetHeight > 0 && item.offsetTop + item.offsetHeight > log.scrollTop) {
                    anchor = item;
                    break;
                }
            }

            while (anchor && !isShown(anchor, newLevels, newQuery)) {
                anchor = anchor.nextElementSibling;
            }

            if (anchor) {
                offset = anchor.offsetTop - log.scrollTop;
            }
        }

        levels = newLevels;
        query = newQuery;
        for (const level of allLevels) {
            log.classList.toggle("hide-" + level, !levels.has(level));
        }

        for (const item of log.children) {
            item.hidden = !matchesQuery(item, query);
        }

        levelsSummary.textContent = levelsText();
        updateEmpty();
        syncUrl();
        if (anchor) {
            log.scrollTop = anchor.offsetTop - offset;
        }
        else {
            setFollowing(true);
            scrollToLatest();
        }
    }

    for (const box of levelBoxes) {
        box.addEventListener("change", applyFilter);
    }

    for (const preset of form.querySelectorAll("a[data-preset]")) {
        preset.addEventListener("click", function (event) {
            event.preventDefault();
            for (const box of levelBoxes) {
                box.checked = preset.dataset.preset === "all" || box.value === "warning" || box.value === "error";
            }

            applyFilter();
        });
    }

    let searchTimer = 0;
    search.addEventListener("input", function () {
        clearTimeout(searchTimer);
        searchTimer = setTimeout(applyFilter, 150);
    });
    form.addEventListener("submit", function (event) {
        event.preventDefault();
        clearTimeout(searchTimer);
        applyFilter();
    });

    // Close the Levels menu on Escape or a click outside it, like a native drop-down.
    document.addEventListener("click", function (event) {
        if (levelsMenu.open && !levelsMenu.contains(event.target)) {
            levelsMenu.open = false;
        }
    });
    levelsMenu.addEventListener("keydown", function (event) {
        if (event.key === "Escape" && levelsMenu.open) {
            levelsMenu.open = false;
            levelsMenu.querySelector("summary").focus();
        }
    });

    // Changes apply as they are made, so the no-script Apply button is not needed.
    document.getElementById("log-apply").hidden = true;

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
