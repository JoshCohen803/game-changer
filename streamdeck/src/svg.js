// Draws key faces as SVG (144x144), so they stay sharp and can show live text.
const esc = (s) => String(s).replace(/[&<>"]/g, (c) => ({ "&": "&amp;", "<": "&lt;", ">": "&gt;", '"': "&quot;" })[c]);

const url = (svg) => "data:image/svg+xml;charset=utf8," + encodeURIComponent(svg);

const ICONS = {
  record: (c) => `<circle cx="72" cy="52" r="22" fill="${c}"/>`,
  stop: (c) => `<rect x="52" y="32" width="40" height="40" rx="6" fill="${c}"/>`,
  clip: (c) =>
    `<rect x="40" y="30" width="64" height="44" rx="7" fill="none" stroke="${c}" stroke-width="6"/>` +
    `<path d="M64 41 L82 52 L64 63 Z" fill="${c}"/>`,
  marker: (c) => `<path d="M52 28 V80" stroke="${c}" stroke-width="6" stroke-linecap="round"/><path d="M55 30 H94 L84 44 L94 58 H55 Z" fill="${c}"/>`,
  scene: (c) =>
    `<rect x="42" y="28" width="26" height="22" rx="4" fill="${c}"/><rect x="76" y="28" width="26" height="22" rx="4" fill="${c}" opacity=".55"/>` +
    `<rect x="42" y="56" width="26" height="22" rx="4" fill="${c}" opacity=".55"/><rect x="76" y="56" width="26" height="22" rx="4" fill="${c}" opacity=".55"/>`,
  mic: (c) =>
    `<rect x="60" y="24" width="24" height="40" rx="12" fill="${c}"/>` +
    `<path d="M50 52 a22 22 0 0 0 44 0" fill="none" stroke="${c}" stroke-width="6" stroke-linecap="round"/>` +
    `<path d="M72 74 V84" stroke="${c}" stroke-width="6" stroke-linecap="round"/>`,
  offline: (c) => `<circle cx="72" cy="52" r="22" fill="none" stroke="${c}" stroke-width="6"/><path d="M56 68 L88 36" stroke="${c}" stroke-width="6"/>`,
};

/** A key with an icon and up to two lines of text. */
function iconKey({ icon, iconColor = "#FFFFFF", bg = "#1E2026", line1 = "", line2 = "", line1Color = "#FFFFFF", line2Color = "#A9AFBA" }) {
  return url(
    `<svg xmlns="http://www.w3.org/2000/svg" width="144" height="144" viewBox="0 0 144 144">` +
      `<rect width="144" height="144" fill="${bg}"/>` +
      (ICONS[icon] ? ICONS[icon](iconColor) : "") +
      `<text x="72" y="108" text-anchor="middle" font-family="Segoe UI, Arial" font-weight="700" font-size="${String(line1).length > 9 ? 17 : 21}" fill="${line1Color}">${esc(line1)}</text>` +
      `<text x="72" y="132" text-anchor="middle" font-family="Segoe UI, Arial" font-weight="600" font-size="17" fill="${line2Color}">${esc(line2)}</text>` +
      `</svg>`,
  );
}

/** The pit timer face: a label, the big time, and a progress bar. */
function timerKey({ label, time, progress, state, flash }) {
  const colors = {
    idle: { bg: "#1E2026", fg: "#FFFFFF", bar: "#4CC2FF", sub: "#A9AFBA" },
    running: { bg: "#123A22", fg: "#FFFFFF", bar: "#6CCB5F", sub: "#B7E4B0" },
    paused: { bg: "#3D3210", fg: "#FFE08A", bar: "#F5C542", sub: "#F5D88A" },
    done: flash ? { bg: "#E0342F", fg: "#FFFFFF", bar: "#FFFFFF", sub: "#FFFFFF" } : { bg: "#5A1412", fg: "#FF8A85", bar: "#FF4D4D", sub: "#FFB3B0" },
  }[state];
  const sub = { idle: label, running: label, paused: "PAUSED", done: "TIME!" }[state];
  const size = time.length > 6 ? 32 : time.length > 4 ? 40 : 46;
  const w = Math.max(0, Math.min(1, progress)) * 116;
  return url(
    `<svg xmlns="http://www.w3.org/2000/svg" width="144" height="144" viewBox="0 0 144 144">` +
      `<rect width="144" height="144" fill="${colors.bg}"/>` +
      `<text x="72" y="40" text-anchor="middle" font-family="Segoe UI, Arial" font-weight="700" font-size="20" letter-spacing="1" fill="${colors.sub}">${esc(sub)}</text>` +
      `<text x="72" y="92" text-anchor="middle" font-family="Consolas, Segoe UI, Arial" font-weight="700" font-size="${size}" fill="${colors.fg}">${esc(time)}</text>` +
      `<rect x="14" y="114" width="116" height="10" rx="5" fill="#000000" opacity=".35"/>` +
      `<rect x="14" y="114" width="${w.toFixed(1)}" height="10" rx="5" fill="${colors.bar}"/>` +
      `</svg>`,
  );
}

module.exports = { iconKey, timerKey };
