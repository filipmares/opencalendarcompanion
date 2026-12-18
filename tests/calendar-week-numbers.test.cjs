const { test } = require("node:test");
const assert = require("node:assert/strict");
const fs = require("node:fs");
const path = require("node:path");
const vm = require("node:vm");

const source = fs.readFileSync(path.join(__dirname, "..", "src", "OpenCalendarCompanion", "wwwroot", "app.js"), "utf8");
function section(start, end) {
  const first = source.indexOf(start), last = source.indexOf(end, first);
  assert.ok(first >= 0 && last > first, `Missing UI section: ${start}`);
  return source.slice(first, last);
}

function ui(saved = new Map()) {
  const elements = new Map();
  const element = () => ({
    hidden: true,
    children: [],
    attributes: {},
    style: {},
    setAttribute(name, value) { this.attributes[name] = value; },
    replaceChildren(...children) { this.children = children; },
    getBoundingClientRect() { return { left: 0, right: 400, bottom: 30, width: 244, height: 200 }; },
    querySelector() { return { focus() {} }; },
  });
  const document = {
    getElementById(id) {
      if (!elements.has(id)) elements.set(id, element());
      return elements.get(id);
    },
  };
  const localStorage = {
    getItem: (key) => saved.has(key) ? saved.get(key) : null,
    setItem: (key, value) => saved.set(key, String(value)),
  };
  const context = vm.createContext({
    Date, Intl, document, localStorage, innerWidth: 420, innerHeight: 720,
    DEFAULT_COLOR: "#0078D4", calendarColor: () => null,
    h: (tag, props, ...children) => ({
      tag, props: props || {}, children: children.flat(Infinity).filter((c) => c != null && c !== false),
      append(...items) { this.children.push(...items.flat(Infinity).filter((c) => c != null && c !== false)); },
    }),
    icon: () => ({}), eventsOn: () => [], refresh: () => {}, send: () => {},
    toggleAllDay: () => {}, toggleFocusTime: () => {}, toggleKeepOpen: () => {},
    toggleCalendar: () => {}, setOpener: () => {}, setDock: () => {}, setDockCompact: () => {}, setTheme: () => {},
    eventOpener: () => "web", hideTooltip: () => {}, renderClock: () => {}, needsPeek: () => false,
  });
  const run = (code) => vm.runInContext(code, context);
  context.render = () => { run("renderWeek()"); if (run("state.settingsOpen")) run("renderSettings()"); };
  context.ensure = () => { context.ensureCalls = (context.ensureCalls || 0) + 1; };
  context.select = (date) => { run("state").selected = date; };
  run(section("// ---------- dates ----------", "// ---------- colors ----------") +
    section("// ---------- state ----------", "function parseEvent(") +
    section("function setWeekStartsMonday(", "function eventsOn(") +
    section("function renderWeek()", "function statusClasses(") +
    section("// ---------- month picker ----------", "// ---------- actions ----------") +
    section("// ---------- settings summaries & in-app Settings view ----------", "function toast(") +
    section("function positionMenu(", "function eventMenu(") +
    section('$("more").onclick = ', "\nlet searchTimer;"));
  const state = run("state");
  state.selected = new Date(2026, 11, 3);
  const findSetting = (key) => {
    const walk = (node) => {
      if (node?.props?.["data-setting"] === key) return node;
      for (const child of node?.children || []) {
        const found = typeof child === "object" && walk(child);
        if (found) return found;
      }
    };
    return walk(elements.get("settingsView"));
  };
  const displaySettings = () => {
    if (!state.settingsOpen) run("showSettings(true)");
    const trigger = findSetting("exp-display");
    if (trigger.props["aria-expanded"] !== "true") trigger.props.onclick();
    return {
      sun: findSetting("week-sun"),
      mon: findSetting("week-mon"),
      iso: findSetting("iso-weeks"),
      weekends: findSetting("weekends"),
    };
  };
  return { context, elements, displaySettings, findSetting, run, saved, state };
}

test("ISO weeks handle year boundaries and daylight saving in multiple time zones", () => {
  const oldTimezone = process.env.TZ;
  try {
    for (const zone of ["UTC", "Europe/Stockholm", "America/New_York"]) {
      process.env.TZ = zone;
      const { run, state } = ui();
      state.weekStartsMonday = true;
      for (const [date, year, number, monday] of [
        ["2020-12-31", 2020, 53, "2020-12-28"],
        ["2021-01-01", 2020, 53, "2020-12-28"],
        ["2021-01-03", 2020, 53, "2020-12-28"],
        ["2021-01-04", 2021, 1, "2021-01-04"],
        ["2024-02-29", 2024, 9, "2024-02-26"],
        ["2024-12-30", 2025, 1, "2024-12-30"],
        ["2026-03-29", 2026, 13, "2026-03-23"],
        ["2026-03-30", 2026, 14, "2026-03-30"],
        ["2026-10-25", 2026, 43, "2026-10-19"],
        ["2026-10-26", 2026, 44, "2026-10-26"],
        ["2026-12-03", 2026, 49, "2026-11-30"],
        ["2027-01-01", 2026, 53, "2026-12-28"],
        ["2027-01-03", 2026, 53, "2026-12-28"],
        ["2027-01-04", 2027, 1, "2027-01-04"],
      ]) {
        const result = run(`isoWeek(new Date("${date}T12:00:00"))`);
        assert.equal(result.year, year, `${zone} ${date} ISO year`);
        assert.equal(result.number, number, `${zone} ${date} ISO week`);
        assert.equal(run(`localIso(weekStart(new Date("${date}T12:00:00"))).slice(0, 10)`), monday);
      }
    }
  } finally {
    if (oldTimezone === undefined) delete process.env.TZ;
    else process.env.TZ = oldTimezone;
  }
});

test("Display & week settings persist and ISO numbers appear only under Monday", () => {
  const app = ui();
  app.run("renderWeek()");
  assert.equal(app.state.weekStartsMonday, false);
  assert.equal(app.state.showWeekNumbers, false);
  assert.equal(app.elements.get("weekNumber").hidden, true);
  assert.deepEqual(app.elements.get("days").children.map((day) => day.children[1].children[0]),
    ["29", "30", "1", "2", "3", "4", "5"]);

  let controls = app.displaySettings();
  assert.equal(controls.sun.props["aria-pressed"], "true");
  assert.equal(controls.iso, undefined);
  controls.mon.props.onclick();
  assert.equal(app.state.weekStartsMonday, true);
  assert.equal(app.context.ensureCalls, 1);
  assert.equal(app.saved.get("weekStartsMonday"), "true");

  controls = app.displaySettings();
  assert.equal(controls.mon.props["aria-pressed"], "true");
  assert.ok(controls.iso, "ISO week numbers control should appear when Monday is selected");
  controls.iso.props.onclick();
  assert.equal(app.state.showWeekNumbers, true);
  assert.equal(app.elements.get("weekNumber").hidden, false);
  assert.equal(app.saved.get("showWeekNumbers"), "true");

  const reloaded = ui(app.saved);
  assert.equal(reloaded.state.weekStartsMonday, true);
  assert.equal(reloaded.state.showWeekNumbers, true);
  const enabled = reloaded.displaySettings().iso;
  assert.equal(enabled.props["aria-checked"], "true");
  enabled.props.onclick();
  assert.equal(reloaded.state.showWeekNumbers, false);
  assert.equal(reloaded.elements.get("weekNumber").hidden, true);
  assert.equal(reloaded.saved.get("showWeekNumbers"), "false");
  reloaded.displaySettings().iso.props.onclick();
  reloaded.displaySettings().sun.props.onclick();
  assert.equal(reloaded.state.showWeekNumbers, false);
  assert.equal(reloaded.elements.get("weekNumber").hidden, true);
  assert.equal(reloaded.saved.get("showWeekNumbers"), "false");
  assert.equal(reloaded.displaySettings().iso, undefined);

  const afterSunday = ui(app.saved);
  assert.equal(afterSunday.state.weekStartsMonday, false);
  assert.equal(afterSunday.state.showWeekNumbers, false);
  afterSunday.displaySettings().mon.props.onclick();
  assert.equal(afterSunday.state.showWeekNumbers, false);
  assert.equal(ui(app.saved).state.showWeekNumbers, false);
  const inconsistent = ui(new Map([["weekStartsMonday", "false"], ["showWeekNumbers", "true"]]));
  assert.equal(inconsistent.state.showWeekNumbers, false);
});

test("week strip uses the selected date's ISO week and Monday-first dates", () => {
  const app = ui(new Map([["weekStartsMonday", "true"], ["showWeekNumbers", "true"]]));
  app.run("renderWeek()");
  const label = app.elements.get("weekNumber");
  assert.equal(label.textContent, "Week 49");
  const days = app.elements.get("days").children;
  assert.deepEqual(days.map((day) => day.children[1].children[0]), ["30", "1", "2", "3", "4", "5", "6"]);
  days[6].props.onclick();
  app.run("renderWeek()");
  assert.equal(label.textContent, "Week 49");
  app.run("state.selected = new Date(2027, 0, 1); renderWeek()");
  assert.equal(label.textContent, "Week 53");
  assert.equal(label.title, "ISO week 53, 2026");
  app.run("state.selected = addDays(state.selected, 7); renderWeek()");
  assert.equal(label.textContent, "Week 1");
});

test("month picker only adds week numbers for Monday-first weeks", () => {
  const app = ui();
  app.run("pickerMonth = new Date(2027, 0, 1); renderPicker()");
  const picker = app.elements.get("monthPicker");
  picker.hidden = false;
  let grid = picker.children[1];
  assert.equal(grid.props.class, "mp-grid");
  assert.equal(grid.children.length, 7 + 6 * 7);
  assert.equal(grid.children[7].children[0], "27");

  app.displaySettings().mon.props.onclick();
  picker.hidden = false;
  app.run("renderPicker()");
  grid = picker.children[1];
  assert.equal(grid.props.class, "mp-grid");
  assert.equal(grid.children[7].children[0], "28");
  app.displaySettings().iso.props.onclick();
  grid = picker.children[1];
  assert.equal(grid.props.class, "mp-grid with-week-numbers");
  assert.equal(grid.children.length, 8 + 6 * 8);
  assert.equal(grid.children[0].children[0], "Wk");
  assert.deepEqual(grid.children.filter((cell) => cell.props.class?.includes("mp-week-number")).map((cell) => cell.children[0]),
    ["53", "1", "2", "3", "4", "5"]);
  for (let row = 0; row < 6; row++) {
    for (let day = 0; day < 7; day++) {
      const cell = grid.children[8 + row * 8 + 1 + day];
      assert.equal(cell.tag, "button");
      cell.props.onclick();
      assert.equal(app.state.selected.getDay(), (day + 1) % 7);
    }
  }
  picker.children[0].children[2].props.onclick();
  assert.equal(picker.children[1].children[8].children[0], "5");

  app.displaySettings().sun.props.onclick();
  grid = picker.children[1];
  assert.equal(grid.props.class, "mp-grid");
  assert.equal(grid.children.length, 7 + 6 * 7);
});

test("hiding weekends shows a five-day strip and arrow keys skip Saturday and Sunday", () => {
  const app = ui();
  app.displaySettings().weekends.props.onclick();
  assert.equal(app.state.showWeekends, false);
  assert.equal(app.saved.get("showWeekends"), "false");
  assert.deepEqual(app.elements.get("days").children.map((day) => day.children[1].children[0]),
    ["30", "1", "2", "3", "4"]);
  assert.equal(app.elements.get("days").style.gridTemplateColumns, "repeat(5, 1fr)");
  assert.equal(app.run("localIso(stepDay(new Date(2026, 11, 4), 1)).slice(0, 10)"), "2026-12-07");
  assert.equal(app.run("localIso(stepDay(new Date(2026, 11, 7), -1)).slice(0, 10)"), "2026-12-04");
  assert.equal(ui(app.saved).state.showWeekends, false);
});
