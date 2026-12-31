import test from "node:test";
import assert from "node:assert/strict";
import { isLocalBridge, launchGame } from "../dist/game-process.js";

const FOLDER = "C:\\Steam Library\\steamapps\\common\\Cities Skylines II";

function fakeHost({ platform = "win32", tasks = "INFO: No tasks are running", launcher = "", user = "0xf316e55", folder = FOLDER, files = {} } = {}) {
  const started = [];
  return {
    started,
    platform,
    exec: async (file, args) => {
      if (file === "tasklist.exe") return args[1].includes("Launcher") ? launcher : tasks;
      const value = { ActiveUser: user, SteamPath: "c:/program files (x86)/steam" }[args.at(-1)] ?? (args.at(-1) === "ActiveUser" ? null : folder);
      if (value === null) throw new Error("exit code 1");
      return `\r\n${args[1]}\r\n    ${args.at(-1)}    REG_SZ    ${value}\r\n\r\n`;
    },
    readText: async (file) => {
      if (!(file.toLowerCase() in files)) throw new Error("ENOENT");
      return files[file.toLowerCase()];
    },
    start: async (...call) => void started.push(call),
  };
}

test("the game's exe starts without the launcher, with the option for each target", async () => {
  for (const [target, options] of [["editor", ["-startEditor"]], ["lastSave", ["-continuelastsave"]], ["mainMenu", []]]) {
    const host = fakeHost();
    assert.equal(await launchGame(target, host), true);
    assert.deepEqual(host.started, [
      [`${FOLDER}\\Cities2.exe`, options, FOLDER, { SteamAppId: "949230", SteamGameId: "949230" }],
    ]);
  }
});

test("a game moved to another Steam library is found although the registry names the old folder", async () => {
  const host = fakeHost({
    files: {
      "c:\\program files (x86)\\steam\\steamapps\\libraryfolders.vdf":
        '"libraryfolders" { "0" { "path"\t\t"C:\\\\Program Files (x86)\\\\Steam" } "1" { "path"\t\t"E:\\\\Games" } }',
      "e:\\games\\steamapps\\appmanifest_949230.acf": '"AppState" { "installdir"\t\t"Cities Skylines II" }',
    },
  });
  await launchGame("editor", host);
  assert.equal(host.started[0][0], "E:\\Games\\steamapps\\common\\Cities Skylines II\\Cities2.exe");
});

test("nothing starts when the game runs, the launcher is open, Steam is not signed in, the game is missing or the system is not Windows", async () => {
  let host = fakeHost({ tasks: '"Cities2.exe","1234","Console","1","9,000,000 K"' });
  assert.equal(await launchGame("editor", host), false);
  assert.equal(host.started.length, 0);
  for (const options of [{ launcher: '"Paradox Launcher.exe","2636"' }, { user: null }, { user: "0x0" }, { folder: null }, { platform: "linux" }]) {
    host = fakeHost(options);
    await assert.rejects(launchGame("editor", host));
    assert.equal(host.started.length, 0);
  }
});

test("only a loopback bridge counts as local", () => {
  assert.ok(isLocalBridge("http://127.0.0.1:8642") && isLocalBridge("http://localhost:1"));
  assert.ok(!isLocalBridge("http://192.168.0.5:8642"));
});
