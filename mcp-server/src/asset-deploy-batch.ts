/**
 * cs2_deploy_assets: deploys the buildings of a list one after the other. The
 * list is a JSON file next to the exported folders, usually written by the
 * tool that exported them.
 */
import { readFile } from "node:fs/promises";
import path from "node:path";
import { z } from "zod";
import { deployAsset, DeployError, type Call, type DeployOptions } from "./asset-deploy.js";

export interface BatchEntry {
  name: string;
  /** Why this entry must not be deployed. */
  skip?: string;
  options: Omit<DeployOptions, "skipImport" | "dryRun" | "waitSeconds">;
}

export interface BatchOptions {
  only?: string[];
  skipImport?: string[];
  dryRun?: boolean;
  maxSeconds?: number;
}

/** `asset` holds the fields that cs2_deploy_asset takes. Entries with `skip` need not be complete. */
export function parseDeployList(text: string, file: string, asset: z.ZodRawShape): BatchEntry[] {
  const folder = z.string().min(1);
  const entry = z.union([
    z.object({ folder, skip: z.string().min(1) }).passthrough(),
    z.object({ ...asset, folder, note: z.string().optional() }).strict(),
  ]);
  let json: unknown;
  try {
    json = JSON.parse(text.replace(/^\uFEFF/, ""));
  } catch (error) {
    throw new DeployError(`${file} is not valid JSON: ${(error as Error).message}`);
  }
  const list = z.object({ root: z.string().optional(), assets: z.array(z.unknown()).min(1).max(500) }).safeParse(json);
  if (!list.success) throw new DeployError(`${file}: needs {"root"?: "...", "assets": [...]}`);

  // Relative paths survive moving the project to another folder or drive.
  const absolute = (value: string) => path.resolve(path.dirname(file), value);
  const root = list.data.root === undefined ? undefined : absolute(list.data.root);
  const problems: string[] = [];
  const entries: BatchEntry[] = [];
  list.data.assets.forEach((raw, index) => {
    const parsed = entry.safeParse(raw);
    if (!parsed.success) {
      const issues = parsed.error.issues.flatMap((issue) =>
        issue.code === "invalid_union" ? issue.unionErrors[issue.unionErrors.length - 1].issues : [issue]);
      const label = (raw as { folder?: unknown } | null)?.folder ?? `entry ${index + 1}`;
      problems.push(`${label}: ${issues.map((i) => `${i.path.join(".")} ${i.message}`.trim()).join(", ")}`);
      return;
    }
    const { note: _note, skip, ...options } = parsed.data as Record<string, any>;
    options.folder = absolute(options.folder);
    options.root = options.root === undefined ? root : absolute(options.root);
    if (options.icon !== undefined) options.icon = absolute(options.icon);
    const name = path.basename(options.folder);
    // The game names an asset after its folder, so a second one would replace the first.
    if (entries.some((other) => other.name.toLowerCase() === name.toLowerCase())) problems.push(`${name}: listed twice`);
    entries.push({ name, skip, options: options as BatchEntry["options"] });
  });
  if (problems.length) throw new DeployError(`${file}: nothing was changed\n${problems.join("\n")}`);
  return entries;
}

export async function readDeployList(file: string, asset: z.ZodRawShape): Promise<BatchEntry[]> {
  if (!path.isAbsolute(file)) throw new DeployError("list must be an absolute path");
  let text: string;
  try {
    text = await readFile(file, "utf8");
  } catch (error) {
    throw new DeployError(`cannot read the list: ${(error as Error).message}`);
  }
  return parseDeployList(text, file, asset);
}

export async function deployAssets(
  entries: BatchEntry[],
  options: BatchOptions,
  bridge: Call,
  sleep: (ms: number) => Promise<void> = (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
  now: () => number = Date.now,
) {
  const { dryRun = false } = options;
  const names = new Set(entries.map((entry) => entry.name));
  const unknown = [...(options.only ?? []), ...(options.skipImport ?? [])].filter((name) => !names.has(name));
  if (unknown.length) throw new DeployError(`not in the list: ${unknown.join(", ")}; nothing was changed`);

  const chosen = entries.filter((entry) => !options.only || options.only.includes(entry.name));
  const skipped = chosen.filter((entry) => entry.skip).map(({ name, skip }) => ({ name, reason: skip }));
  const todo = chosen.filter((entry) => !entry.skip);
  const setupOnly = new Set(options.skipImport);
  const deadline = now() + (options.maxSeconds ?? 45) * 1_000;
  const secondsLeft = () => Math.floor((deadline - now()) / 1_000);

  const done: Record<string, unknown>[] = [];
  const failed: { name: string; error: string }[] = [];
  let stopped: string | undefined;
  let running: string | undefined;

  // An import that an earlier call left behind has to end first, and its result counts for the asset it belongs to.
  if (!dryRun && setupOnly.size) {
    let job = (await bridge("/editor/import/status", {})) as Record<string, any>;
    while (job.state === "running" && secondsLeft() > 0) {
      await sleep(1_000);
      job = (await bridge("/editor/import/status", {})) as Record<string, any>;
    }
    if (job.state === "running") {
      running = job.assetName;
    } else if (setupOnly.has(job.assetName) && (job.state !== "completed" || job.errors?.length)) {
      failed.push({ name: job.assetName, error: `import failed: ${[job.error, ...(job.errors ?? [])].filter(Boolean).join("; ") || job.state}` });
    }
  }

  let next = 0;
  for (; next < todo.length && !running; next++) {
    const { name, options: asset } = todo[next];
    if (failed.some((failure) => failure.name === name)) continue;
    // At least one asset per call, or a short limit would never get anywhere.
    if (done.length + failed.length > 0 && secondsLeft() <= 0) break;
    try {
      const result = await deployAsset(
        { ...asset, dryRun, skipImport: setupOnly.has(name), waitSeconds: Math.max(5, secondsLeft()) }, bridge, sleep, now);
      if ("import" in result) {
        running = name;
        setupOnly.add(name);
        break;
      }
      done.push({
        name,
        steps: result.steps.map((step) => step.step),
        ...(result.warnings.length && { warnings: result.warnings }),
        ...(!result.complete && { note: result.note }),
        ...("unchecked" in result && result.unchecked && { unchecked: result.unchecked }),
      });
    } catch (error) {
      if (!(error instanceof DeployError)) {
        // Not about this asset: the game is closed, or no editor is open.
        stopped = (error as Error).message;
        break;
      }
      failed.push({ name, error: error.message });
    }
  }

  const remaining = todo.slice(next).map((entry) => entry.name).filter((name) => !failed.some((failure) => failure.name === name));
  const pendingSetup = remaining.filter((name) => setupOnly.has(name));
  return {
    dryRun,
    complete: remaining.length === 0 && failed.length === 0,
    done, failed, skipped, stopped, running,
    next: remaining.length ? { only: remaining, ...(pendingSetup.length && { skipImport: pendingSetup }) } : undefined,
    note: stopped ? "Stopped: this would fail for every asset. Fix it, then call again with the values in next."
      : remaining.length ? "Out of time, not finished. Call again with the same list and the values in next."
      : dryRun ? "dry run: nothing was changed"
      : "Check the assets in the editor with cs2_editor_place_asset and a screenshot.",
  };
}
