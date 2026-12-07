"use strict";

const assert = require("node:assert/strict");
const { readFileSync } = require("node:fs");
const { join } = require("node:path");
const { test } = require("node:test");
const { createContext, runInContext } = require("node:vm");

const root = join(__dirname, "..", "src", "OpenCalendarCompanion", "wwwroot");
const source = readFileSync(join(root, "app.js"), "utf8");
const html = readFileSync(join(root, "index.html"), "utf8");
const now = new Date(2026, 11, 4, 8).getTime();

// Only the DOM surface used by the calendar; rendering and event handlers run unchanged.
class Element {
  constructor(tagName = "div") {
    this.tagName = tagName.toUpperCase();
    this.children = [];
    this.attributes = {};
    this.listeners = {};
    this.className = "";
    this.hidden = false;
    this.scrollTop = 0;
    this.clientWidth = 400;
    this.style = { setProperty() {} };
    this.classList = { add: (value) => { this.className += " " + value; } };
  }
  append(...children) { this.children.push(...children); }
  replaceChildren(...children) { this.children = children; }
  set textContent(value) { this.children = [String(value)]; }
  get textContent() { return this.children.map((c) => typeof c === "string" ? c : c.textContent).join(""); }
  setAttribute(name, value) { this.attributes[name] = value; }
  addEventListener(name, fn) { this.listeners[name] = fn; }
  getBoundingClientRect() { return { left: 0, right: 400, bottom: 30, width: 220, height: 160 }; }
  querySelector(tag) { return this.children.find((c) => c.tagName === tag.toUpperCase()); }
  focus() {}
  click() {
    const event = { target: this, currentTarget: this };
    this.onclick?.(event);
    this.listeners.click?.(event);
  }
}

function calendar(storage = new Map(), saveError = null) {
  const elements = new Map([...html.matchAll(/id="([^"]+)"/g)].map((m) => [m[1], new Element()]));
  elements.get("menu").hidden = true;
  const messages = [], errors = [], timers = new Map(), documentListeners = {}, windowListeners = {};
  let onMessage, timerId = 0;
  const context = createContext({
    document: {
      getElementById: (id) => elements.get(id),
      createElement: (tag) => new Element(tag),
      createElementNS: (_, tag) => new Element(tag),
      documentElement: new Element("html"),
      addEventListener: (name, fn) => { documentListeners[name] = fn; },
    },
    window: { chrome: { webview: {
      postMessage: (message) => messages.push(message),
      addEventListener: (_, fn) => { onMessage = fn; },
    } } },
    location: { search: "" },
    localStorage: {
      getItem: (key) => storage.get(key) ?? null,
      setItem: (key, value) => {
        if (saveError) throw saveError;
        storage.set(key, value);
      },
    },
    Date: class extends Date {
      constructor(...args) { super(...(args.length ? args : [now])); }
      static now() { return now; }
    },
    DOMException, URLSearchParams,
    console: { error: (...args) => errors.push(args) },
    matchMedia: () => ({ matches: false, addEventListener() {} }),
    getComputedStyle: () => ({ getPropertyValue: () => "64" }),
    addEventListener: (name, fn) => { windowListeners[name] = fn; },
    setInterval() {},
    setTimeout: (fn, delay) => { timers.set(++timerId, { fn, delay }); return timerId; },
    clearTimeout: (id) => timers.delete(id),
    innerWidth: 430, innerHeight: 700,
  });
  runInContext(source, context, { filename: "app.js" });
  const get = (id) => elements.get(id);
  const choose = (menu, label) => {
    get(menu).click();
    const button = get("menu").children.find((c) => c.textContent === label);
    assert.ok(button, `Expected menu item: ${label}`);
    button.click();
  };
  return {
    get, choose, messages, errors, storage, documentListeners, windowListeners,
    receive: (data) => onMessage({ data }),
    read: (expression) => runInContext(expression, context),
    reply: async (events, request = messages.filter((m) => m.type === "load").at(-1)) => {
      onMessage({ data: { type: "data", id: request.id, events, categories: {} } });
      await Promise.resolve();
    },
    fail: async (message, request = messages.filter((m) => m.type === "load").at(-1)) => {
      onMessage({ data: { type: "error", id: request.id, message } });
      await Promise.resolve();
    },
    emit: (data) => onMessage({ data }),
    flushTimers: (delay) => {
      for (const [id, timer] of [...timers]) {
        if (timer.delay === delay) { timers.delete(id); timer.fn(); }
      }
    },
    search: (query) => {
      get("search").value = query;
      get("search").listeners.input({ target: get("search") });
      for (const [id, timer] of timers) {
        if (timer.delay === 150) { timers.delete(id); timer.fn(); }
      }
    },
  };
}

function event(subject, start, end, isAllDay = false) {
  return { id: subject, subject, start, end, isAllDay, showAs: "Busy", response: "Accepted" };
}

const allDay = event("Holiday", "2026-12-04T00:00:00", "2026-12-05T00:00:00", true);
const multiDay = event("Conference", "2026-12-03T00:00:00", "2026-12-07T00:00:00", true);
const timed = event("Team meeting", "2026-12-04T09:00:00", "2026-12-04T10:00:00");
const longTimed = event("Long shift", "2026-12-03T09:00:00", "2026-12-05T11:00:00");
const events = [allDay, multiDay, timed, longTimed];
const countClass = (element, name) => element.children.filter((c) => c.className?.split(" ").includes(name)).length;

test("More options immediately hides and restores all-day events without changing timed events or refetching", async () => {
  const app = calendar();
  await app.reply(events);
  assert.equal(app.get("allDay").textContent, "HolidayConferenceLong shift");
  assert.match(app.get("scroller").textContent, /Team meeting/);
  const upNext = app.get("upNext").textContent;
  assert.match(upNext, /Team meeting/);
  const cachedEvents = app.read("state.events");
  const loads = app.messages.length;
  app.get("scroller").scrollTop = 300;

  app.choose("more", "Show all-day events");
  assert.equal(app.get("allDay").textContent, "Long shift");
  assert.match(app.get("scroller").textContent, /Team meeting/);
  assert.equal(app.get("upNext").textContent, upNext);
  assert.equal(app.get("scroller").scrollTop, 300);
  assert.equal(app.storage.get("showAllDay"), "false");

  const restarted = calendar(app.storage);
  await restarted.reply(events);
  assert.equal(restarted.get("allDay").textContent, "Long shift");
  app.choose("more", "Show all-day events");
  assert.equal(app.get("allDay").textContent, "HolidayConferenceLong shift");
  assert.equal(app.storage.get("showAllDay"), "true");
  assert.equal(app.read("state.events"), cachedEvents);
  assert.equal(app.messages.length, loads);
  const shownAgain = calendar(app.storage);
  await shownAgain.reply(events);
  assert.equal(shownAgain.get("allDay").textContent, "HolidayConferenceLong shift");
});

test("all-day-only calendars update busy dots and Agenda empty state, then restore multi-day events", async () => {
  const app = calendar();
  await app.reply([allDay, multiDay]);
  assert.equal(countClass(app.get("days"), "busy"), 3);
  app.choose("more", "Show all-day events");
  assert.equal(app.get("allDay").children.length, 0);
  assert.equal(countClass(app.get("days"), "busy"), 0);
  app.choose("viewBtn", "Agenda");
  assert.equal(app.get("scroller").textContent, "Nothing scheduled yet");

  app.choose("more", "Show all-day events");
  assert.equal(countClass(app.get("days"), "busy"), 3);
  assert.equal(countClass(app.get("scroller").children[0], "ag-day"), 3);
  assert.match(app.get("scroller").textContent, /Holiday/);
  assert.match(app.get("scroller").textContent, /Conference/);
  app.choose("more", "Show all-day events");
  assert.equal(app.get("scroller").textContent, "Nothing scheduled yet");

  app.choose("more", "Refresh");
  await app.reply(events);
  assert.match(app.get("scroller").textContent, /Team meeting/);
  assert.match(app.get("scroller").textContent, /Long shift/);
  assert.doesNotMatch(app.get("scroller").textContent, /Holiday|Conference/);
  assert.equal(countClass(app.get("days"), "busy"), 3);
});

test("a failed preference save reports the error and leaves visibility unchanged", async () => {
  const app = calendar(new Map(), new DOMException("Storage unavailable", "QuotaExceededError"));
  await app.reply(events);
  app.choose("more", "Show all-day events");
  assert.equal(app.read("state.showAllDay"), true);
  assert.equal(app.get("allDay").textContent, "HolidayConferenceLong shift");
  assert.equal(app.storage.has("showAllDay"), false);
  assert.equal(app.get("toast").hidden, false);
  assert.equal(app.get("toast").textContent, "Couldn't save all-day event visibility.");
  assert.equal(app.errors.length, 1);
});

test("Keep open is remembered and tells the window on startup", () => {
  const app = calendar();
  app.choose("more", "Keep open");
  assert.equal(app.storage.get("keepOpen"), "true");
  assert.equal(app.messages.at(-1).type, "keepOpen");
  assert.equal(app.messages.at(-1).on, true);
  const restarted = calendar(app.storage);
  assert.ok(restarted.messages.some((m) => m.type === "keepOpen" && m.on === true));
});

test("sidebar button and menu follow the host dock state", () => {
  const app = calendar();
  app.get("dock").click();
  assert.equal(app.messages.at(-1).type, "dock");
  assert.equal(app.messages.at(-1).side, "right");
  assert.equal(app.messages.at(-1).autoHide, false);

  app.receive({ type: "dock", side: "left", autoHide: true });
  assert.equal(app.get("dock").attributes["aria-pressed"], "true");
  assert.equal(app.get("dock").attributes["aria-label"], "Undock");
  app.choose("more", "Undock");
  assert.equal(app.messages.at(-1).type, "dock");
  assert.equal(app.messages.at(-1).side, "");
  assert.equal(app.messages.at(-1).autoHide, true);
});

test("Teams is offered only when installed, and a saved Teams choice falls back to the web", () => {
  const app = calendar(new Map([["appointmentOpener", "teams"]]));
  app.get("more").click();
  assert.ok(!app.get("menu").children.some((c) => c.textContent === "Open events in Teams"));
  app.get("more").click();
  app.get("newEvent").click();
  assert.equal(app.messages.at(-1).opener, "web");
  app.read("state.teamsAvailable = true");
  app.choose("more", "Open events in Teams");
  app.get("newEvent").click();
  assert.equal(app.messages.at(-1).opener, "teams");
});

test("search honors toggles while loading and uses the complete cached results when shown again", async () => {
  const app = calendar();
  await app.reply(events);
  app.search("holiday");
  const searchRequest = app.messages.at(-1);
  app.choose("more", "Show all-day events");
  await app.reply(events, searchRequest);
  assert.equal(app.get("scroller").textContent, 'No events match "holiday"');
  const cachedSearch = app.read("state.search.events");
  const loads = app.messages.length;

  app.choose("more", "Show all-day events");
  assert.match(app.get("scroller").textContent, /Holiday/);
  app.choose("more", "Show all-day events");
  assert.equal(app.get("scroller").textContent, 'No events match "holiday"');
  app.search("team");
  assert.match(app.get("scroller").textContent, /Team meeting/);
  app.search("long");
  assert.match(app.get("scroller").textContent, /Long shift/);
  assert.equal(app.read("state.search.events"), cachedSearch);
  assert.equal(app.messages.length, loads);
});

test("slow startup status pill shows only before first load and skips duplicate shown loads", async () => {
  const app = calendar();
  assert.equal(app.messages.filter((m) => m.type === "load").length, 1);

  // Popup shown during cold start should not fire a duplicate load.
  app.emit({ type: "shown" });
  assert.equal(app.messages.filter((m) => m.type === "load").length, 1);

  app.flushTimers(1500);
  const status = app.get("status");
  assert.equal(status.hidden, false);
  assert.equal(status.className, "status");
  assert.equal(countClass(status, "status-spinner"), 1);
  assert.match(status.textContent, /Signing in to Microsoft 365…/);

  // Empty calendar still marks initial load complete so slow refreshes do not re-show sign-in status.
  await app.reply([]);
  assert.equal(status.hidden, true);
  app.choose("more", "Refresh");
  app.flushTimers(1500);
  assert.equal(status.hidden, true);
});

test("load failure shows an error pill with a Try again button that clears stale error on retry", async () => {
  const app = calendar();
  await app.fail("");

  const status = app.get("status");
  assert.equal(status.hidden, false);
  assert.equal(status.className, "status is-error");
  assert.equal(countClass(status, "status-spinner"), 0);
  assert.equal(status.textContent, "Couldn't load your calendar. Try again");
  const retry = status.querySelector("button");
  assert.ok(retry, "Expected Try again button");
  assert.equal(retry.attributes.type, "button");
  assert.equal(retry.textContent, "Try again");

  const beforeRetry = app.messages.length;
  retry.click();
  assert.equal(app.messages.length, beforeRetry + 1);
  assert.equal(status.hidden, true);
  assert.equal(status.className, "status");

  // Reopening after a settled failed load retries once state.loading is cleared.
  await app.fail("HTTP 503");
  const beforeShown = app.messages.length;
  app.emit({ type: "shown" });
  assert.equal(app.messages.length, beforeShown + 1);
  assert.equal(status.hidden, true);

  await app.reply(events);
  assert.equal(status.hidden, true);
});


test("dragging the header asks the host to move the window even before Keep open is on", () => {
  const app = calendar();
  const down = app.get("top").listeners.mousedown;
  const before = app.messages.length;
  down({ button: 2, target: { closest: () => null } });
  down({ button: 0, target: { closest: () => ({}) } });
  assert.equal(app.messages.length, before);
  down({ button: 0, target: { closest: () => null } });
  assert.equal(app.messages.at(-1).type, "drag");
});

test("a completed native drag checks Keep open without repeating the host request", () => {
  const app = calendar();
  const before = app.messages.length;
  app.receive({ type: "keepOpenChanged", on: true });
  assert.equal(app.storage.get("keepOpen"), "true");
  assert.equal(app.messages.length, before);
  app.get("more").click();
  const item = app.get("menu").children.find((c) => c.textContent === "Keep open");
  assert.equal(item.attributes["aria-checked"], "true");
});

test("menus close when the title bar is pressed, the window loses focus, or the button is clicked again", () => {
  const app = calendar();
  const menu = app.get("menu");
  menu.contains = (target) => target === menu;
  app.get("more").click();
  app.documentListeners.mousedown({ target: { closest: () => null } });
  assert.equal(menu.hidden, true);
  app.get("viewBtn").click();
  app.windowListeners.blur();
  assert.equal(menu.hidden, true);
  app.get("more").click();
  app.get("more").click();
  assert.equal(menu.hidden, true);
});
