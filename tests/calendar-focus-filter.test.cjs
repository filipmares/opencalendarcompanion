const test = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const source = fs.readFileSync(path.join(__dirname, "..", "src", "OpenCalendarCompanion", "wwwroot", "app.js"), "utf8");
const start = source.indexOf("// Viva Insights books");
const end = source.indexOf("\nfunction eventsOn(");
assert.ok(start >= 0 && end > start, "focus filter source not found");

function load(state) {
  const context = { state };
  vm.createContext(context);
  vm.runInContext(source.slice(start, end), context);
  return context;
}

const viva = (subject, extra) => ({ subject, isOrganizer: true,
  preview: "Microsoft Viva Insights scheduled this event according to your focus plan and work week settings.", ...extra });

test("hides Viva Insights blocks you organize when focus time is off, in any language", () => {
  const { isEventVisible } = load({ showAllDay: true, showFocusTime: false });
  assert.equal(isEventVisible(viva("Focus time")), false);
  assert.equal(isEventVisible(viva("Take a break")), false);
  assert.equal(isEventVisible(viva("Learning time")), false);
  assert.equal(isEventVisible(viva("Fokuszeit", { preview: "Microsoft Viva Insights hat Ihre Fokuszeit geplant." })), false);
});

test("keeps your own meetings and meetings organized by others", () => {
  const { isEventVisible } = load({ showAllDay: true, showFocusTime: false });
  assert.equal(isEventVisible({ subject: "Focus time", isOrganizer: true, preview: "Heads-down time for the roadmap." }), true);
  assert.equal(isEventVisible(viva("Focus time", { isOrganizer: false })), true);
  assert.equal(isEventVisible(viva("Viva Insights demo", { joinUrl: "https://teams.microsoft.com/l/meetup-join/x" })), true);
});

test("shows Viva Insights blocks when focus time is on", () => {
  const { isEventVisible } = load({ showAllDay: false, showFocusTime: true });
  assert.equal(isEventVisible(viva("Focus time")), true);
  assert.equal(isEventVisible(viva("Focus time", { isAllDay: true })), false);
});
