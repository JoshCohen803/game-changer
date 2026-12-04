// Minimal Stream Deck property inspector glue: fields with data-setting="name" are saved as settings.
// Pages can define window.onPluginMessage(payload) and window.onSettings(settings).
let ws, uuid, actionUUID, settings = {};

function save() {
  document.querySelectorAll("[data-setting]").forEach((el) => {
    const key = el.dataset.setting;
    settings[key] = el.type === "checkbox" ? el.checked : el.type === "number" ? (el.value === "" ? "" : Number(el.value)) : el.value;
  });
  ws?.send(JSON.stringify({ event: "setSettings", context: uuid, payload: settings }));
}

function fill() {
  document.querySelectorAll("[data-setting]").forEach((el) => {
    const v = settings[el.dataset.setting];
    if (v === undefined) return;
    if (el.type === "checkbox") el.checked = !!v;
    else el.value = v;
  });
  window.onSettings?.(settings);
}

function sendToPlugin(payload) {
  ws?.send(JSON.stringify({ event: "sendToPlugin", action: actionUUID, context: uuid, payload }));
}

window.connectElgatoStreamDeckSocket = (port, piUUID, registerEvent, _info, actionInfo) => {
  uuid = piUUID;
  const action = JSON.parse(actionInfo);
  actionUUID = action.action;
  settings = action.payload?.settings ?? {};
  ws = new WebSocket("ws://127.0.0.1:" + port);
  ws.onopen = () => {
    ws.send(JSON.stringify({ event: registerEvent, uuid }));
    fill();
  };
  ws.onmessage = (e) => {
    const msg = JSON.parse(e.data);
    if (msg.event === "sendToPropertyInspector") window.onPluginMessage?.(msg.payload);
    if (msg.event === "didReceiveSettings") {
      settings = msg.payload?.settings ?? {};
      fill();
    }
  };
};

document.addEventListener("DOMContentLoaded", () => {
  document.querySelectorAll("[data-setting]").forEach((el) => {
    el.addEventListener(el.type === "text" || el.type === "number" ? "input" : "change", save);
  });
});
