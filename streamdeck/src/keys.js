// Sends keyboard shortcuts (e.g. Ctrl+Alt+Shift+F12) to Windows, so a Wave Link soundboard
// sound with that shortcut plays. Uses one long-lived PowerShell process so a shortcut goes out
// right away instead of waiting ~1 s for PowerShell to start.
const { spawn } = require("node:child_process");
const fs = require("node:fs");
const os = require("node:os");
const path = require("node:path");

const VK = { CTRL: 0x11, CONTROL: 0x11, ALT: 0x12, SHIFT: 0x10, WIN: 0x5b };
for (let i = 1; i <= 24; i++) VK["F" + i] = 0x6f + i;
for (let i = 0; i <= 9; i++) {
  VK[String(i)] = 0x30 + i;
  VK["NUM" + i] = 0x60 + i;
}
for (let c = 65; c <= 90; c++) VK[String.fromCharCode(c)] = c;
Object.assign(VK, {
  SPACE: 0x20, ENTER: 0x0d, TAB: 0x09, ESC: 0x1b, INSERT: 0x2d, DELETE: 0x2e, HOME: 0x24, END: 0x23,
  PAGEUP: 0x21, PAGEDOWN: 0x22, PAUSE: 0x13, SCROLLLOCK: 0x91,
  "NUM*": 0x6a, "NUM+": 0x6b, "NUM-": 0x6d, "NUM.": 0x6e, "NUM/": 0x6f,
});

const SCRIPT = `
$sig = '[DllImport("user32.dll")] public static extern void keybd_event(byte vk, byte scan, uint flags, UIntPtr extra);'
$k = Add-Type -MemberDefinition $sig -Name K -Namespace GC -PassThru
[Console]::Out.WriteLine('ready')
while (($line = [Console]::In.ReadLine()) -ne $null) {
  $codes = @($line.Split(',') | Where-Object { $_ } | ForEach-Object { [byte]$_ })
  if ($codes.Count -eq 0) { continue }
  foreach ($c in $codes) { $k::keybd_event($c, 0, 0, [UIntPtr]::Zero); Start-Sleep -Milliseconds 15 }
  Start-Sleep -Milliseconds 40
  [array]::Reverse($codes)
  foreach ($c in $codes) { $k::keybd_event($c, 0, 2, [UIntPtr]::Zero); Start-Sleep -Milliseconds 15 }
}
`;

/** Parses "Ctrl+Alt+Shift+F12" into virtual-key codes, modifiers first. Returns null if a part is unknown. */
function parseShortcut(text) {
  const parts = String(text || "").split("+").map((p) => p.trim().toUpperCase()).filter(Boolean);
  if (parts.length === 0) return null;
  const codes = [];
  for (const p of parts) {
    const code = VK[p.replace(/^NUMPAD/, "NUM")];
    if (code === undefined) return null;
    codes.push(code);
  }
  return codes;
}

let ps = null;

function ensure(log) {
  if (process.platform !== "win32") return null;
  if (ps && ps.exitCode === null) return ps;
  const file = path.join(os.tmpdir(), "gamechanger-streamdeck-keys.ps1");
  fs.writeFileSync(file, SCRIPT);
  ps = spawn("powershell.exe", ["-NoLogo", "-NoProfile", "-NonInteractive", "-ExecutionPolicy", "Bypass", "-File", file], {
    windowsHide: true,
    stdio: ["pipe", "pipe", "pipe"],
  });
  ps.on("error", (e) => log?.error(`PowerShell failed to start: ${e.message}`));
  ps.stderr.on("data", (d) => log?.warn(`keys: ${String(d).trim()}`));
  ps.stdout.on("data", () => {});
  return ps;
}

/** Starts PowerShell early so the first alarm isn't late. */
function warmUp(log) {
  ensure(log);
}

/** Presses the shortcut once. Returns false if it couldn't be parsed. */
function sendShortcut(text, log) {
  const codes = parseShortcut(text);
  if (!codes) {
    log?.warn(`Unknown shortcut "${text}"`);
    return false;
  }
  const p = ensure(log);
  if (!p) return false;
  p.stdin.write(codes.join(",") + "\r\n");
  return true;
}

module.exports = { parseShortcut, sendShortcut, warmUp };
