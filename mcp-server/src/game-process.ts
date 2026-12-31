/** Starts the game on this computer and checks whether it runs. */
import { execFile, spawn } from "node:child_process";
import { readFile } from "node:fs/promises";
import { win32 } from "node:path";
import { promisify } from "node:util";

const run = promisify(execFile);
const STEAM_APP_ID = "949230";
const GAME_EXE = "Cities2.exe";
const LAUNCHER_EXE = "Paradox Launcher.exe";

export type LaunchTarget = "editor" | "lastSave" | "mainMenu";

/** Everything outside this process, replaceable in tests. */
export interface GameHost {
  platform: string;
  exec(file: string, args: string[]): Promise<string>;
  readText(file: string): Promise<string>;
  start(file: string, args: string[], cwd: string, env: Record<string, string>): Promise<void>;
}

export const localHost: GameHost = {
  platform: process.platform,
  exec: async (file, args) => (await run(file, args, { windowsHide: true, timeout: 10_000 })).stdout,
  readText: (file) => readFile(file, "utf8"),
  start: (file, args, cwd, env) =>
    new Promise((resolve, reject) => {
      const child = spawn(file, args, { detached: true, stdio: "ignore", cwd, env: { ...process.env, ...env } });
      child.once("error", reject);
      child.once("spawn", () => {
        child.unref();
        resolve();
      });
    }),
};

export function isLocalBridge(bridgeUrl: string): boolean {
  return ["127.0.0.1", "localhost", "[::1]"].includes(new URL(bridgeUrl).hostname);
}

async function isRunning(host: GameHost, exe: string): Promise<boolean> {
  const list = await host.exec("tasklist.exe", ["/FI", `IMAGENAME eq ${exe}`, "/FO", "CSV", "/NH"]);
  return list.toLowerCase().includes(exe.toLowerCase());
}

export async function isGameRunning(host: GameHost = localHost): Promise<boolean> {
  return isRunning(host, GAME_EXE);
}

export function launchArguments(target: LaunchTarget): string[] {
  return { editor: ["-startEditor"], lastSave: ["-continuelastsave"], mainMenu: [] }[target];
}

async function registryValue(host: GameHost, key: string, name: string): Promise<string | undefined> {
  try {
    const output = await host.exec("reg.exe", ["query", key, "/v", name]);
    return new RegExp(`${name}\\s+REG_\\w+\\s+(.+)`).exec(output)?.[1].trim();
  } catch {
    return undefined; // reg.exe fails when the value does not exist
  }
}

/**
 * Asks Steam's own files first. The uninstall entry in the registry keeps the
 * old folder after the player moved the game to another Steam library.
 */
async function gameFolder(host: GameHost): Promise<string | undefined> {
  const text = (file: string) => host.readText(file).catch(() => "");
  const steam = await registryValue(host, "HKCU\\Software\\Valve\\Steam", "SteamPath");
  if (steam) {
    const libraries = await text(win32.join(steam, "steamapps", "libraryfolders.vdf"));
    for (const [, library] of libraries.matchAll(/"path"\s+"([^"]+)"/g)) {
      const apps = win32.join(library.replaceAll("\\\\", "\\"), "steamapps");
      const name = /"installdir"\s+"([^"]+)"/.exec(await text(win32.join(apps, `appmanifest_${STEAM_APP_ID}.acf`)))?.[1];
      if (name) return win32.join(apps, "common", name);
    }
  }
  return registryValue(host, `HKLM\\SOFTWARE\\Microsoft\\Windows\\CurrentVersion\\Uninstall\\Steam App ${STEAM_APP_ID}`, "InstallLocation");
}

/**
 * False when the game was running already; then nothing is started.
 *
 * Runs the game's exe itself: a start through Steam opens the Paradox launcher,
 * which keeps the options but waits for a click on Play. Steam must be running,
 * and SteamAppId tells its API not to restart the game through Steam.
 */
export async function launchGame(target: LaunchTarget, host: GameHost = localHost): Promise<boolean> {
  if (host.platform !== "win32") {
    throw new Error("Starting the game is only supported on Windows.");
  }
  if (await isGameRunning(host)) return false;
  if (await isRunning(host, LAUNCHER_EXE)) {
    // It locks the playset files, so the game could not sync its mods.
    throw new Error("The Paradox launcher is open; close it first.");
  }

  const user = await registryValue(host, "HKCU\\Software\\Valve\\Steam\\ActiveProcess", "ActiveUser");
  if (!user || Number(user) === 0) {
    throw new Error("Steam is not running or nobody is signed in; start Steam first.");
  }
  const folder = await gameFolder(host);
  if (!folder) throw new Error("The Steam version of Cities: Skylines II was not found on this computer.");
  await host.start(win32.join(folder, GAME_EXE), launchArguments(target), folder, {
    SteamAppId: STEAM_APP_ID,
    SteamGameId: STEAM_APP_ID,
  });
  return true;
}
