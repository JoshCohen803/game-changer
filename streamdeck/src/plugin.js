import streamDeck, { SingletonAction } from "@elgato/streamdeck";
import keys from "./keys.js";
import gc from "./gc.js";
import svg from "./svg.js";

const log = streamDeck.logger;
const UUID = "com.joshcohen.gamechanger";

// ---------------------------------------------------------------- Pit timer

const HOLD_MS = 600;

function parseDuration(text) {
  const parts = String(text ?? "").trim().split(":").map((p) => Number(p.trim()));
  if (parts.length === 0 || parts.some((n) => !Number.isFinite(n) || n < 0)) return 5 * 60_000;
  const secs = parts.reduce((acc, n) => acc * 60 + n, 0);
  return Math.max(1, Math.min(secs, 24 * 3600)) * 1000;
}

function fmt(ms, round = Math.ceil) {
  const total = round(ms / 1000);
  const h = Math.floor(total / 3600);
  const m = Math.floor((total % 3600) / 60);
  const s = total % 60;
  return h > 0 ? `${h}:${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}` : `${m}:${String(s).padStart(2, "0")}`;
}

const timerDefaults = {
  duration: "5:00", label: "PIT", beeps: 3, gap: 1.0, overtime: true,
  alarm: "sound", file: "", device: "", volume: 80, start: 0, end: 0, // play a sound through GameChanger
  shortcut: "Ctrl+Alt+Shift+F12", // or press a keyboard shortcut
};

class PitTimer extends SingletonAction {
  manifestId = `${UUID}.pittimer`;
  /** @type {Map<string, any>} timer state by key, kept while the key is off-screen so the alarm still fires */
  timers = new Map();

  constructor() {
    super();
    setInterval(() => this.tick(), 200);
  }

  get(ev) {
    let t = this.timers.get(ev.action.id);
    if (!t) {
      t = { state: "idle", remaining: 0, endAt: 0, doneAt: 0, alarms: [], settings: { ...timerDefaults }, face: "" };
      this.timers.set(ev.action.id, t);
    }
    t.action = ev.action;
    return t;
  }

  applySettings(t, settings) {
    t.settings = { ...timerDefaults, ...settings };
    t.duration = parseDuration(t.settings.duration);
    if (t.state === "idle") t.remaining = t.duration;
  }

  onWillAppear(ev) {
    const t = this.get(ev);
    t.visible = true;
    this.applySettings(t, ev.payload.settings);
    t.face = "";
    this.draw(t);
  }

  onWillDisappear(ev) {
    const t = this.timers.get(ev.action.id);
    if (t) t.visible = false;
  }

  onDidReceiveSettings(ev) {
    const t = this.get(ev);
    this.applySettings(t, ev.payload.settings);
    t.face = "";
    this.draw(t);
  }

  onKeyDown(ev) {
    const t = this.get(ev);
    t.held = false;
    clearTimeout(t.holdTimer);
    t.holdTimer = setTimeout(() => {
      t.held = true;
      this.reset(t);
      t.action?.showOk().catch(() => {});
    }, HOLD_MS);
  }

  onKeyUp(ev) {
    const t = this.get(ev);
    clearTimeout(t.holdTimer);
    if (t.held) return;
    const now = Date.now();
    if (t.state === "idle") {
      t.state = "running";
      t.endAt = now + t.duration;
    } else if (t.state === "running") {
      t.state = "paused";
      t.remaining = Math.max(0, t.endAt - now);
    } else if (t.state === "paused") {
      t.state = "running";
      t.endAt = now + t.remaining;
    } else {
      this.reset(t);
      return;
    }
    if (t.settings.alarm === "shortcut") keys.warmUp(log);
    this.draw(t);
  }

  async onSendToPlugin(ev) {
    const t = this.get(ev);
    const cmd = ev.payload?.cmd;
    if (cmd === "test") this.alarm(t, 1);
    if (cmd === "testDelay") setTimeout(() => this.alarm(t, 1), 3000);
    if (cmd === "browse") {
      const reply = await gc.send("browse Choose the alarm sound", 180_000);
      if (reply.ok && reply.file) {
        t.settings = { ...t.settings, file: reply.file };
        await ev.action.setSettings(t.settings);
        streamDeck.ui.sendToPropertyInspector({ file: reply.file }).catch(() => {});
      } else if (!reply.ok) {
        streamDeck.ui.sendToPropertyInspector({ error: reply.error }).catch(() => {});
      }
    }
  }

  async onPropertyInspectorDidAppear() {
    const reply = await gc.send("devices");
    streamDeck.ui
      .sendToPropertyInspector({ devices: reply.ok ? reply.devices : [], offline: !reply.ok })
      .catch(() => {});
  }

  /** Plays the alarm once; false if it couldn't. */
  async ring(t) {
    const s = t.settings;
    if (s.alarm === "shortcut") return keys.sendShortcut(s.shortcut, log);
    const reply = await gc.send(
      "play " + JSON.stringify({ file: s.file, device: s.device, volume: (Number(s.volume) || 0) / 100, start: Number(s.start) || 0, end: Number(s.end) || 0 }),
    );
    if (!reply.ok) log.warn(`Alarm sound: ${reply.error}`);
    return reply.ok;
  }

  reset(t) {
    t.alarms.forEach(clearTimeout);
    t.alarms = [];
    t.state = "idle";
    t.remaining = t.duration;
    this.draw(t);
  }

  alarm(t, count) {
    if (t.settings.alarm === "shortcut") keys.warmUp(log);
    const gap = Math.max(0.2, Number(t.settings.gap) || 1) * 1000;
    for (let i = 0; i < count; i++) {
      t.alarms.push(
        setTimeout(() => {
          this.ring(t).then((ok) => ok || t.action?.showAlert().catch(() => {}));
        }, i * gap),
      );
    }
  }

  tick() {
    const now = Date.now();
    for (const t of this.timers.values()) {
      if (t.state === "running" && now >= t.endAt) {
        t.state = "done";
        t.doneAt = t.endAt;
        const beeps = Math.max(1, Math.min(10, Math.round(Number(t.settings.beeps) || 1)));
        this.alarm(t, beeps);
        log.info(`Pit timer done, alarm x${beeps}`);
      }
      if (t.state === "running" || t.state === "done") this.draw(t);
    }
  }

  draw(t) {
    if (!t.visible || !t.action) return;
    const now = Date.now();
    let time, progress;
    if (t.state === "running") {
      const left = Math.max(0, t.endAt - now);
      time = fmt(left);
      progress = left / t.duration;
    } else if (t.state === "paused") {
      time = fmt(t.remaining);
      progress = t.remaining / t.duration;
    } else if (t.state === "done") {
      const over = now - t.doneAt;
      time = t.settings.overtime ? "+" + fmt(over, Math.floor) : "0:00";
      progress = 0;
    } else {
      time = fmt(t.duration);
      progress = 1;
    }
    const flash = t.state === "done" && Math.floor((now - t.doneAt) / 500) % 2 === 0;
    const face = svg.timerKey({ label: String(t.settings.label || "").toUpperCase().slice(0, 10), time, progress, state: t.state, flash });
    if (face === t.face) return;
    t.face = face;
    t.action.setImage(face).catch(() => {});
  }
}

// ---------------------------------------------------------------- GameChanger controls

let status = { offline: true };
let lastPoll = 0;

async function poll(force = false) {
  if (!force && Date.now() - lastPoll < 800) return status;
  lastPoll = Date.now();
  const reply = await gc.send("status");
  status = reply.ok ? reply : { offline: true };
  return status;
}

function hms(sec) {
  const h = Math.floor(sec / 3600), m = Math.floor((sec % 3600) / 60), s = sec % 60;
  return `${h}:${String(m).padStart(2, "0")}:${String(s).padStart(2, "0")}`;
}

const OFFLINE = () => svg.iconKey({ icon: "offline", iconColor: "#6B7079", line1: "GameChanger", line2: "not running", line1Color: "#A9AFBA" });

/** Shared behavior: redraw visible keys from the app's status, run a command on press. */
class GcAction extends SingletonAction {
  faces = new Map();
  settings = new Map();

  setFace(action, face) {
    if (this.faces.get(action.id) === face) return;
    this.faces.set(action.id, face);
    action.setImage(face).catch(() => {});
  }

  face(_settings, _st) {
    return "";
  }

  async refresh() {
    const st = status;
    for (const a of this.actions) this.setFace(a, this.face(this.settings.get(a.id) ?? {}, st));
  }

  onWillAppear(ev) {
    this.faces.delete(ev.action.id);
    this.settings.set(ev.action.id, ev.payload.settings ?? {});
    this.setFace(ev.action, this.face(ev.payload.settings ?? {}, status));
    poll(true).then(() => refreshAll());
  }

  onDidReceiveSettings(ev) {
    this.settings.set(ev.action.id, ev.payload.settings ?? {});
    this.setFace(ev.action, this.face(ev.payload.settings ?? {}, status));
  }

  async onPropertyInspectorDidAppear() {
    const st = await poll(true);
    streamDeck.ui.sendToPropertyInspector({ scenes: st.scenes ?? [], clips: st.clips ?? [], offline: !!st.offline }).catch(() => {});
  }

  command(_settings) {
    return "status";
  }

  async onKeyDown(ev) {
    const reply = await gc.send(this.command(ev.payload.settings ?? {}));
    if (reply.ok) ev.action.showOk().catch(() => {});
    else {
      log.warn(`GameChanger: ${reply.error}`);
      ev.action.showAlert().catch(() => {});
    }
    await poll(true);
    refreshAll();
  }
}

class ClipAction extends GcAction {
  manifestId = `${UUID}.clip`;
  command(s) {
    return `clip ${Number(s.seconds) || ""}`.trim();
  }
  face(s, st) {
    const secs = Number(s.seconds) || st.clips?.[0] || 30;
    const len = secs >= 60 && secs % 60 === 0 ? `${secs / 60} min` : `${secs}s`;
    const rec = st.recording;
    return svg.iconKey({ icon: "clip", iconColor: rec ? "#FFFFFF" : "#6B7079", line1: "Clip", line2: len, line1Color: rec ? "#FFFFFF" : "#A9AFBA" });
  }
}

class MarkerAction extends GcAction {
  manifestId = `${UUID}.marker`;
  command(s) {
    return `marker ${String(s.label ?? "").trim()}`.trim();
  }
  face(s, st) {
    const rec = st.recording;
    return svg.iconKey({ icon: "marker", iconColor: rec ? "#F5C542" : "#6B7079", line1: "Marker", line2: String(s.label ?? "").slice(0, 12), line1Color: rec ? "#FFFFFF" : "#A9AFBA" });
  }
}

class RecordAction extends GcAction {
  manifestId = `${UUID}.record`;
  command() {
    return "record toggle";
  }
  face(_s, st) {
    if (st.offline) return OFFLINE();
    if (st.recording)
      return svg.iconKey({ icon: "stop", iconColor: "#FFFFFF", bg: "#7A1715", line1: hms(st.seconds ?? 0), line2: String(st.name ?? "REC").slice(0, 14), line2Color: "#FFC9C6" });
    return svg.iconKey({ icon: "record", iconColor: "#FF4D4D", line1: "Record", line2: "" });
  }
}

class SceneAction extends GcAction {
  manifestId = `${UUID}.scene`;
  command(s) {
    return `scene ${s.scene || "next"}`;
  }
  face(s, st) {
    if (st.offline) return OFFLINE();
    if (!s.scene) return svg.iconKey({ icon: "scene", iconColor: "#4CC2FF", line1: "Next scene", line2: String(st.scene ?? "").slice(0, 14) });
    const active = st.scene === s.scene;
    return svg.iconKey({
      icon: "scene",
      iconColor: active ? "#FFFFFF" : "#4CC2FF",
      bg: active ? "#0F5B8A" : "#1E2026",
      line1: String(s.scene).slice(0, 12),
      line2: active ? "Active" : "",
      line2Color: "#CDE9FF",
    });
  }
}

class PttAction extends GcAction {
  manifestId = `${UUID}.ptt`;
  command() {
    return "ptt toggle";
  }
  face(_s, st) {
    if (st.offline) return OFFLINE();
    if (!st.ptt) return svg.iconKey({ icon: "mic", iconColor: "#6B7079", line1: "PTT off", line2: "always rec", line1Color: "#A9AFBA" });
    const muted = (st.pttMuted ?? []).length > 0;
    const live = st.recording && !muted && (st.pttTracks ?? []).length > 0;
    return svg.iconKey({
      icon: "mic",
      iconColor: live ? "#FFFFFF" : "#6CCB5F",
      bg: live ? "#1F6B35" : "#123A22",
      line1: "PTT on",
      line2: !st.recording ? "" : live ? "talking" : "muted",
      line2Color: "#B7E4B0",
    });
  }
}

const gcActions = [new ClipAction(), new MarkerAction(), new RecordAction(), new SceneAction(), new PttAction()];
function refreshAll() {
  for (const a of gcActions) a.refresh().catch(() => {});
}

setInterval(async () => {
  if (!gcActions.some((a) => a.actions.toArray().length > 0)) return;
  await poll();
  refreshAll();
}, 1000);

streamDeck.actions.registerAction(new PitTimer());
for (const a of gcActions) streamDeck.actions.registerAction(a);
streamDeck.connect();
