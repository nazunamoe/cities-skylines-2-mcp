import test from "node:test";
import assert from "node:assert/strict";
import { isLocalBridge, launchGame } from "../dist/game-process.js";

function fakeHost({ platform = "win32", tasks = "INFO: No tasks are running", registry = "\r\n    SteamExe    REG_SZ    c:/program files (x86)/steam/steam.exe\r\n" } = {}) {
  const started = [];
  return {
    started,
    platform,
    exec: async (file) => {
      const output = file === "tasklist.exe" ? tasks : registry;
      if (output === null) throw new Error("exit code 1");
      return output;
    },
    start: async (file, args) => void started.push([file, ...args]),
  };
}

test("the game starts through Steam with the option for each target", async () => {
  for (const [target, options] of [["editor", ["-startEditor"]], ["lastSave", ["-continuelastsave"]], ["mainMenu", []]]) {
    const host = fakeHost();
    assert.equal(await launchGame(target, host), true);
    assert.deepEqual(host.started, [["c:/program files (x86)/steam/steam.exe", "-applaunch", "949230", ...options]]);
  }
});

test("nothing starts when the game runs, Steam is missing or the system is not Windows", async () => {
  let host = fakeHost({ tasks: '"Cities2.exe","1234","Console","1","9,000,000 K"' });
  assert.equal(await launchGame("editor", host), false);
  assert.equal(host.started.length, 0);
  for (const options of [{ registry: null }, { registry: "" }, { platform: "linux" }]) {
    host = fakeHost(options);
    await assert.rejects(launchGame("editor", host));
    assert.equal(host.started.length, 0);
  }
});

test("only a loopback bridge counts as local", () => {
  assert.ok(isLocalBridge("http://127.0.0.1:8642") && isLocalBridge("http://localhost:1"));
  assert.ok(!isLocalBridge("http://192.168.0.5:8642"));
});
