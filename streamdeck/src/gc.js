// Talks to the running GameChanger app over its local control pipe.
// One line out, one JSON line back. See src/GameChanger/Core/ControlServer.cs.
const net = require("node:net");

const PIPE = "\\\\.\\pipe\\GameChanger.Control";

/** Sends a command; resolves with the reply object, or { ok:false, offline:true } if GameChanger isn't running. */
function send(command, timeoutMs = 2500) {
  return new Promise((resolve) => {
    let buf = "";
    let done = false;
    const finish = (value) => {
      if (done) return;
      done = true;
      clearTimeout(timer);
      sock.destroy();
      resolve(value);
    };
    const sock = net.connect(PIPE);
    const timer = setTimeout(() => finish({ ok: false, offline: true, error: "GameChanger didn't answer" }), timeoutMs);
    sock.setEncoding("utf8");
    sock.on("connect", () => sock.write(command + "\n"));
    sock.on("data", (d) => {
      buf += d;
      const nl = buf.indexOf("\n");
      if (nl < 0) return;
      try {
        finish(JSON.parse(buf.slice(0, nl)));
      } catch {
        finish({ ok: false, error: "Bad reply" });
      }
    });
    sock.on("error", () => finish({ ok: false, offline: true, error: "GameChanger isn't running" }));
    sock.on("close", () => finish({ ok: false, offline: true, error: "GameChanger closed the connection" }));
  });
}

module.exports = { send };
