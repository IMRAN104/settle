// Runs wwwroot/site.js against a minimal fake DOM and prints what it did as JSON.
// Usage: node site-harness.js <path to site.js> '<scenario json>'
// Scenario: { stored, storage: "ok" | "throws" | "missing", systemDark, path, steps: [...] }
// Steps: "click", "os-dark", "os-light", "reload", "menu", "escape", "skip", "skip-modified".
// The page has <base href="/">, so a skip link click that is not cancelled navigates to "/#main".
"use strict";

const fs = require("fs");
const vm = require("vm");

const [sitePath, scenarioJson] = process.argv.slice(2);
const source = fs.readFileSync(sitePath, "utf8");
const scenario = JSON.parse(scenarioJson);

const saved = new Map();
if (scenario.stored !== undefined && scenario.stored !== null) saved.set("ie.theme", scenario.stored);

const system = {
    matches: Boolean(scenario.systemDark),
    listeners: [],
    addEventListener(type, listener) { if (type === "change") this.listeners.push(listener); },
    set(dark) {
        this.matches = dark;
        for (const listener of this.listeners) listener({ matches: dark });
    },
};

function element(attributes = {}) {
    return {
        attributes: { ...attributes },
        dataset: {},
        style: {},
        listeners: {},
        setAttribute(name, value) { this.attributes[name] = String(value); },
        getAttribute(name) { return name in this.attributes ? this.attributes[name] : null; },
        addEventListener(type, listener) { (this.listeners[type] ||= []).push(listener); },
        dispatch(type, event = {}) { for (const listener of this.listeners[type] || []) listener.call(this, event); },
        focus() { page.focused = this; },
    };
}

let page;

function load() {
    const toggle = element({ "aria-pressed": "false" });
    const menuButton = element({ "aria-controls": "primary-nav", "aria-expanded": "false" });
    const menu = element({ id: "primary-nav" });
    const skip = element({ href: "#main" });
    const main = element({ id: "main", tabindex: "-1" });
    const document = element();
    document.readyState = "loading";
    document.documentElement = element();
    document.querySelectorAll = selector => {
        if (document.readyState === "loading") return [];
        return selector === "[data-theme-toggle]" ? [toggle] : selector === "[data-skip-link]" ? [skip] : [];
    };
    document.querySelector = selector => (selector === "[data-menu-toggle]" ? menuButton : null);
    document.getElementById = id => (id === "primary-nav" ? menu : id === "main" ? main : null);

    const window = { matchMedia: () => system };
    if (scenario.storage === "throws") {
        Object.defineProperty(window, "localStorage", { get() { throw new Error("SecurityError"); } });
    } else if (scenario.storage !== "missing") {
        window.localStorage = {
            getItem: key => (saved.has(key) ? saved.get(key) : null),
            setItem: (key, value) => saved.set(key, String(value)),
        };
    }

    page = { document, toggle, menuButton, menu, skip, main, focused: null, location: scenario.path || "/" };
    system.listeners = [];
    vm.runInNewContext(source, { window, document });
    page.beforeReady = document.documentElement.dataset.theme;
    page.colorSchemeBeforeReady = document.documentElement.style.colorScheme ?? null;
    document.readyState = "interactive";
    document.dispatch("DOMContentLoaded");
}

// Clicks the skip link like a browser: listeners first, then the default navigation unless cancelled.
function activateSkip(modified) {
    const event = { button: 0, ctrlKey: modified, defaultPrevented: false, preventDefault() { this.defaultPrevented = true; } };
    page.skip.dispatch("click", event);
    if (!event.defaultPrevented && !modified) page.location = new URL(page.skip.getAttribute("href"), "http://localhost/").pathname + "#main";
    return { prevented: event.defaultPrevented, mainFocused: page.focused === page.main, location: page.location };
}

function snapshot() {
    return {
        theme: page.document.documentElement.dataset.theme ?? null,
        colorScheme: page.document.documentElement.style.colorScheme ?? null,
        pressed: page.toggle.getAttribute("aria-pressed"),
        stored: saved.has("ie.theme") ? saved.get("ie.theme") : null,
        menuOpen: page.menu.dataset.open ?? null,
        expanded: page.menuButton.getAttribute("aria-expanded"),
        menuFocused: page.focused === page.menuButton,
    };
}

load();
const result = { beforeReady: page.beforeReady, colorSchemeBeforeReady: page.colorSchemeBeforeReady, initial: snapshot(), steps: [], skips: [] };
for (const step of scenario.steps || []) {
    switch (step) {
        case "click": page.toggle.dispatch("click"); break;
        case "os-dark": system.set(true); break;
        case "os-light": system.set(false); break;
        case "reload": load(); break;
        case "menu": page.menuButton.dispatch("click"); break;
        case "escape": page.document.dispatch("keydown", { key: "Escape" }); break;
        case "skip": result.skips.push(activateSkip(false)); break;
        case "skip-modified": result.skips.push(activateSkip(true)); break;
        default: throw new Error(`Unknown step ${step}`);
    }
    result.steps.push(snapshot());
}
process.stdout.write(JSON.stringify(result));
