"use strict";

// The three interfaces are separate folders, so nothing stops their content policy from drifting apart
// one edit at a time - and the quiet direction of that drift is the looser one, because a page that needs
// an inline style fails visibly while a page that quietly allows one never says anything. This test keeps
// them the same string and refuses the constructs the shared string does not allow, so the day somebody
// reaches for 'unsafe-inline' they meet this first and have to decide for all three at once.

const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { join } = require("node:path");
const { test } = require("node:test");

const apps = ["OpenCalendarCompanion", "OpenPeopleCompanion", "OpenFilesCompanion"];
const page = (app) => readFileSync(join(__dirname, "..", "src", app, "wwwroot", "index.html"), "utf8");
const script = (app) => readFileSync(join(__dirname, "..", "src", app, "wwwroot", "app.js"), "utf8");
const policy = (html) => /<meta http-equiv="Content-Security-Policy" content="([^"]+)"/.exec(html)?.[1];

// Nothing from anywhere but this app's own files. Inline styles are not needed for it: the UIs write
// styles through the CSSOM (el.style.setProperty), which no content policy governs, and never through a
// style attribute, which it does.
const shared = "default-src 'none'; script-src 'self'; style-src 'self'; img-src data:; base-uri 'none'; form-action 'none'";

test("all three interfaces serve the same content policy", () => {
  for (const app of apps) assert.equal(policy(page(app)), shared, `${app} serves a different policy`);
});

test("the policy refuses the network, inline code and forms", () => {
  const directives = Object.fromEntries(shared.split("; ").map((d) => [d.slice(0, d.indexOf(" ")), d.slice(d.indexOf(" ") + 1)]));
  assert.equal(directives["default-src"], "'none'"); // fetch, frames, workers, fonts: nothing is allowed by default
  assert.equal(directives["script-src"], "'self'"); // no 'unsafe-inline', no 'unsafe-eval'
  assert.equal(directives["style-src"], "'self'");
  assert.equal(directives["base-uri"], "'none'"); // a stray <base> would repoint every relative URL
  assert.equal(directives["form-action"], "'none'");
});

// A page may still ask for what the policy forbids and only fail at run time, so the shapes that would
// fail are refused here instead. Together these say the strict policy is not one held up by a comment.
test("no page uses a construct its own policy refuses", () => {
  for (const app of apps) {
    const html = page(app);
    assert.doesNotMatch(html, /\sstyle\s*=\s*["']/i, `${app} uses a style attribute, which style-src 'self' blocks`);
    assert.doesNotMatch(html, /<script(?![^>]*\bsrc=)[^>]*>/i, `${app} uses an inline script, which script-src 'self' blocks`);
    assert.doesNotMatch(html, /<base\b/i, `${app} uses a base element, which base-uri 'none' blocks`);
    const css = readFileSync(join(__dirname, "..", "src", app, "wwwroot", "app.css"), "utf8");
    assert.doesNotMatch(css, /@import/i, `${app}'s stylesheet imports another, which style-src 'self' does not cover`);
    assert.doesNotMatch(css, /url\(\s*(?!data:)[^)]/i, `${app}'s stylesheet loads a resource the policy does not name`);
  }
});

// The assumption behind style-src 'self': styles are set through the CSSOM, which CSP does not govern,
// and never by writing a style attribute - which it does.
test("styles are written through the CSSOM, never as an attribute", () => {
  for (const app of apps) {
    assert.doesNotMatch(script(app), /setAttribute\(\s*["']style["']/, `${app} writes a style attribute`);
    assert.doesNotMatch(script(app), /\.style\s*=/, `${app} replaces a style attribute wholesale`);
    assert.doesNotMatch(script(app), /\bcssText\b/, `${app} writes cssText`);
  }
});
