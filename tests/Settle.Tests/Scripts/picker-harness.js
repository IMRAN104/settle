// Runs the category picker's inline keydown handler (the onkeydown attribute rendered on its
// wrapper) against a minimal fake DOM and prints, as JSON, whether each key press had its
// default action cancelled, and whether the browser would then submit the expense form (Enter in
// a text field of a form submits it unless cancelled; Enter that ends an IME composition does not).
// Usage: node picker-harness.js '<scenario json>'
// Scenario: { handler: "<attribute source>", presses: [{ target: "combo" | "custom" | "other", expanded, key, composing }] }
"use strict";

const vm = require("vm");

const scenario = JSON.parse(process.argv[2]);

function target(kind, expanded) {
    const selectors = {
        ".picker-input": kind === "combo",
        ".picker-custom input": kind === "custom",
        input: true,
    };
    return {
        matches: selector => {
            if (!(selector in selectors)) throw new Error(`Unexpected selector ${selector}`);
            return selectors[selector];
        },
        getAttribute: name => (name === "aria-expanded" && kind === "combo" ? String(Boolean(expanded)) : null),
    };
}

// An inline handler runs as a function body with `event` in scope and no module behind it.
const handler = vm.runInNewContext(`(function (event) { ${scenario.handler} })`, {});

const result = scenario.presses.map(press => {
    let prevented = false;
    const event = {
        key: press.key,
        isComposing: Boolean(press.composing),
        target: target(press.target, press.expanded),
        preventDefault() { prevented = true; },
    };
    handler.call({}, event);
    return { prevented, submits: press.key === "Enter" && !prevented && !press.composing };
});
process.stdout.write(JSON.stringify(result));
