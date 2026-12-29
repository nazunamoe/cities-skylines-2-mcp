/** Starts the game on this computer through Steam and checks whether it runs. */
import { execFile, spawn } from "node:child_process";
import { promisify } from "node:util";

const run = promisify(execFile);
const STEAM_APP_ID = "949230";
const GAME_EXE = "Cities2.exe";

export type LaunchTarget = "editor" | "lastSave" | "mainMenu";

/** Everything outside this process, replaceable in tests. */
export interface GameHost {
  platform: string;
  exec(file: string, args: string[]): Promise<string>;
  start(file: string, args: string[]): Promise<void>;
}

export const localHost: GameHost = {
  platform: process.platform,
  exec: async (file, args) => (await run(file, args, { windowsHide: true, timeout: 10_000 })).stdout,
  start: (file, args) =>
    new Promise((resolve, reject) => {
      const child = spawn(file, args, { detached: true, stdio: "ignore" });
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

export async function isGameRunning(host: GameHost = localHost): Promise<boolean> {
  const list = await host.exec("tasklist.exe", ["/FI", `IMAGENAME eq ${GAME_EXE}`, "/FO", "CSV", "/NH"]);
  return list.toLowerCase().includes(GAME_EXE.toLowerCase());
}

export function launchArguments(target: LaunchTarget): string[] {
  const options = { editor: ["-startEditor"], lastSave: ["-continuelastsave"], mainMenu: [] };
  return ["-applaunch", STEAM_APP_ID, ...options[target]];
}

/** False when the game was running already; then nothing is started. */
export async function launchGame(target: LaunchTarget, host: GameHost = localHost): Promise<boolean> {
  if (host.platform !== "win32") {
    throw new Error("Starting the game is only supported on Windows.");
  }
  if (await isGameRunning(host)) return false;

  let registry: string;
  try {
    registry = await host.exec("reg.exe", ["query", "HKCU\\Software\\Valve\\Steam", "/v", "SteamExe"]);
  } catch {
    throw new Error("Steam was not found on this computer.");
  }
  const steam = /SteamExe\s+REG_SZ\s+(.+)/.exec(registry)?.[1].trim();
  if (!steam) throw new Error("Steam was not found on this computer.");
  await host.start(steam, launchArguments(target));
  return true;
}
