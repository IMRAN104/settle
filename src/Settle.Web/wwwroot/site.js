// Loaded synchronously in <head> before book.css, so the theme is on <html> before first paint.
// The header is static markup outside the interactive router, so the buttons are wired with plain DOM.
(function (window, document) {
    "use strict";

    var storageKey = "ie.theme";
    var root = document.documentElement;
    var system = window.matchMedia ? window.matchMedia("(prefers-color-scheme: dark)") : null;

    function valid(theme) {
        return theme === "dark" || theme === "light" ? theme : null;
    }

    // Storage can be missing or throw (privacy modes, blocked cookies); the OS preference still applies.
    function stored() {
        try {
            return valid(window.localStorage.getItem(storageKey));
        } catch (e) {
            return null;
        }
    }

    function store(theme) {
        try {
            window.localStorage.setItem(storageKey, theme);
        } catch (e) {
            // The choice still holds for this page.
        }
    }

    function systemTheme() {
        return system && system.matches ? "dark" : "light";
    }

    var chosen = stored();

    function syncToggles() {
        var dark = String(root.dataset.theme === "dark");
        var toggles = document.querySelectorAll("[data-theme-toggle]");
        for (var i = 0; i < toggles.length; i++) toggles[i].setAttribute("aria-pressed", dark);
    }

    function apply(theme) {
        root.dataset.theme = theme;
        // The <meta name="color-scheme"> allows both, so until book.css arrives the canvas would
        // follow the OS. Pinning it here keeps a manual choice from flashing the other color.
        if (root.style) root.style.colorScheme = theme;
        syncToggles();
    }

    apply(chosen || systemTheme());

    // Follow the OS until the visitor picks a theme here.
    function onSystemChange(event) {
        if (!chosen) apply(event.matches ? "dark" : "light");
    }
    if (system && system.addEventListener) system.addEventListener("change", onSystemChange);
    else if (system && system.addListener) system.addListener(onSystemChange);

    function wireThemeToggles() {
        var toggles = document.querySelectorAll("[data-theme-toggle]");
        for (var i = 0; i < toggles.length; i++) {
            toggles[i].addEventListener("click", function () {
                chosen = root.dataset.theme === "dark" ? "light" : "dark";
                apply(chosen);
                store(chosen);
            });
        }
        syncToggles();
    }

    function wireMenu() {
        var button = document.querySelector("[data-menu-toggle]");
        var menu = button && document.getElementById(button.getAttribute("aria-controls"));
        if (!menu) return;

        function setOpen(open) {
            menu.dataset.open = String(open);
            button.setAttribute("aria-expanded", String(open));
        }

        button.addEventListener("click", function () {
            setOpen(menu.dataset.open !== "true");
        });
        document.addEventListener("keydown", function (event) {
            if (event.key !== "Escape" || menu.dataset.open !== "true") return;
            setOpen(false);
            button.focus();
        });
    }

    // <base href="/"> makes href="#main" mean "/#main", so following it from a nested page
    // such as /groups/1/new would leave that page (and drop the form). Focus main in place instead.
    function wireSkipLinks() {
        var links = document.querySelectorAll("[data-skip-link]");
        for (var i = 0; i < links.length; i++) {
            links[i].addEventListener("click", function (event) {
                // Let modified or middle clicks open the link elsewhere as usual.
                if (event.button || event.ctrlKey || event.metaKey || event.shiftKey || event.altKey) return;
                var href = this.getAttribute("href") || "";
                var target = href.charAt(0) === "#" ? document.getElementById(href.slice(1)) : null;
                if (!target) return;
                event.preventDefault();
                target.focus();
            });
        }
    }

    function wire() {
        wireThemeToggles();
        wireMenu();
        wireSkipLinks();
    }

    if (document.readyState === "loading") document.addEventListener("DOMContentLoaded", wire);
    else wire();
})(window, document);
