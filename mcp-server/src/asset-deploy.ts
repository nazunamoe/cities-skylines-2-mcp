/**
 * cs2_deploy_asset: the steps from an exported asset folder to a finished
 * building in the editor, in the order in which they depend on each other.
 */

interface Kind {
  properties: Record<string, unknown>;
  requires: string[];
}

const signature = { spaceMultiplier: 3, xp: 300, stores: [] };

/** Settings per kind of building; names are the game's own. A caller's properties win. */
export const KINDS: Record<string, Kind> = {
  apartment: {
    properties: { ...signature, zone: "Residential High", uiGroup: "SignaturesResidential", sells: [], makes: [] },
    requires: ["households"],
  },
  mixed_use: {
    properties: { ...signature, zone: "EU Residential Mixed", uiGroup: "SignaturesResidential", makes: [] },
    requires: ["households", "sells"],
  },
  commercial: {
    properties: { ...signature, zone: "EU Commercial High", uiGroup: "SignaturesCommercial", households: 0, makes: [] },
    requires: ["sells"],
  },
  office: {
    properties: { ...signature, zone: "Office High", uiGroup: "SignaturesOffice", households: 0, sells: [] },
    requires: ["makes"],
  },
};

const SPAWN = "Pedestrian Spawn Location";
const PATH = "Invisible Pedestrian Path";

export interface Entrance {
  x: number;
  z: number;
  facing?: number;
  edge?: string;
}

export interface DeployOptions {
  folder: string;
  root?: string;
  kind: string;
  lot: { width: number; depth: number };
  properties?: Record<string, unknown>;
  /** One entrance, or all of them in `entrances`. */
  entrance?: Entrance;
  entrances?: Entrance[];
  icon?: string;
  texts?: Record<string, unknown>;
  skipImport?: boolean;
  dryRun?: boolean;
  waitSeconds?: number;
}

type Reply = Record<string, any>;
export type Call = (route: string, params: Record<string, unknown>) => Promise<unknown>;

/** Stops with the steps done so far, so that the caller knows what is already in the asset. */
export class DeployError extends Error {}

export async function deployAsset(
  options: DeployOptions,
  bridge: Call,
  sleep: (ms: number) => Promise<void> = (ms) => new Promise((resolve) => setTimeout(resolve, ms)),
  now: () => number = Date.now,
) {
  const { folder, root, lot, dryRun = false } = options;
  if (options.entrance && options.entrances) throw new DeployError("give entrance or entrances, not both; nothing was changed");
  const entrances = options.entrances ?? (options.entrance ? [options.entrance] : []);
  const kind = KINDS[options.kind];
  if (!kind) throw new DeployError(`unknown kind '${options.kind}'`);
  const properties: Record<string, unknown> = { ...kind.properties, ...options.properties };
  const missing = kind.requires.filter((name) => properties[name] === undefined);
  if (missing.length) throw new DeployError(`${options.kind} needs in properties: ${missing.join(", ")}; nothing was changed`);

  const steps: Reply[] = [];
  const warnings: string[] = [];
  const step = async (name: string, route: string, params: Record<string, unknown>, describe: (reply: Reply) => Reply) => {
    let reply: Reply;
    try {
      reply = (await bridge(route, params)) as Reply;
    } catch (error) {
      const done = dryRun ? "dry run: nothing was changed" : `finished before: ${steps.map((s) => s.step).join(", ") || "nothing"}`;
      throw new DeployError(`${name} failed: ${(error as Error).message}\n(${done})`);
    }
    for (const warning of reply.warnings ?? []) warnings.push(`${name}: ${warning}`);
    steps.push({ step: name, ...describe(reply) });
    return reply;
  };
  // The game takes a changed asset over on its next frames.
  const settle = () => (dryRun ? Promise.resolve() : sleep(1_000));

  const check = (await bridge("/editor/import/check", { folder, root })) as Reply;
  const prefab: string = check.assetName;
  const known = check.existing === "sameSource";
  if (options.skipImport) {
    if (!known) throw new DeployError("skipImport: this folder was not imported yet (or with another root); nothing was changed");
  } else {
    if (!check.ok) {
      const errors = [...(check.errors ?? []), ...(check.existing === "nameTaken" ? [`another asset is already named '${prefab}'`] : [])];
      throw new DeployError(`cannot import: ${errors.join("; ")}; nothing was changed`);
    }
    if (dryRun) {
      steps.push({ step: "import", existing: check.existing, checked: true });
      if (!known) {
        return { prefab, dryRun, complete: false, steps, warnings,
          note: "The files can be imported. The other steps need the imported asset and could not be checked." };
      }
    } else {
      await step("import", "/build/editor/import", { folder, root, kind: "building", overwrite: known || undefined }, () => ({ existing: check.existing }));
      const deadline = now() + (options.waitSeconds ?? 45) * 1_000;
      let job: Reply;
      for (;;) {
        await sleep(1_000);
        job = (await bridge("/editor/import/status", {})) as Reply;
        if (job.state !== "running" || now() >= deadline) break;
      }
      if (job.state === "running") {
        return { prefab, dryRun, complete: false, steps, warnings, import: job,
          note: "The import still runs. Poll cs2_import_status; when it has completed, call this tool again with the same arguments and skipImport=true." };
      }
      if (job.state !== "completed") {
        throw new DeployError(`import failed: ${[job.error, ...(job.errors ?? [])].filter(Boolean).join("; ")}`);
      }
      steps[0].seconds = job.seconds;
      if (job.errors?.length) {
        // The game calls an import completed even when it could not write the model.
        throw new DeployError(`import finished with errors, so the model may be missing or still the old one: ${job.errors.join("; ")}\n` +
          "(Nothing else was changed. Import again, or go on with skipImport=true if the asset looks right.)");
      }
      for (const message of job.warnings ?? []) warnings.push(`import: ${message}`);
      await sleep(2_000);
    }
  }

  const asset = { prefab };
  // Before any setting is changed, since this is the step that most often needs another try.
  const ways: { x: number; z: number }[][] = [];
  let map: string[] | undefined;
  // One entrance keeps the plain step name.
  const nth = (name: string, index: number) => (entrances.length > 1 ? `${name} ${index + 1}` : name);
  for (const [index, entrance] of entrances.entries()) {
    const plan = await step(nth("plan path", index), "/editor/asset/path/plan",
      { ...asset, ...entrance, lotWidth: lot.width, lotDepth: lot.depth },
      (r) => ({ length: r.length, edge: r.edge, wallClearance: r.wallClearance, points: r.points }));
    // The game joins neither of two walkways that end on the same spot to the street.
    const end = plan.points.at(-1);
    const same = ways.findIndex((way) => Math.hypot(way.at(-1)!.x - end.x, way.at(-1)!.z - end.z) < 1);
    if (same >= 0) {
      throw new DeployError(`entrances ${same + 1} and ${index + 1} reach the edge of the lot at the same spot (${end.x}, ${end.z}), ` +
        "and then neither joins the street; give one of them another edge (left, right, back) or leave it out");
    }
    ways.push(plan.points);
    map = plan.map;
  }

  const current = (await bridge("/editor/asset", asset)) as Reply;
  const isSignature = (current.components ?? []).some((c: Reply) => c.name === "SignatureBuilding");
  await step("properties", "/editor/asset/set", {
    ...asset, dryRun, makeSignature: !isSignature,
    changes: { "BuildingPrefab.m_LotWidth": lot.width, "BuildingPrefab.m_LotDepth": lot.depth, ...properties },
  }, (r) => ({ changed: r.changed }));
  await settle();

  if (options.texts) {
    await step("texts", "/editor/asset/text/set", { ...asset, texts: options.texts, dryRun }, (r) => ({ locales: r.changedLocales }));
    await settle();
  }
  const unchecked: string[] = [];
  if (options.icon) {
    // An icon needs the menu entry that a signature building has.
    if (dryRun && !isSignature) unchecked.push("icon");
    else {
      await step("icon", "/editor/asset/icon/set", { ...asset, file: options.icon, dryRun }, (r) => ({ fields: r.fields }));
      await settle();
    }
  }
  if (entrances.length) {
    const spots = ways.map(([{ x, z }], index) => ({ object: SPAWN, x, z, rotation: entrances[index].facing ?? 0 }));
    await step("spawn point", "/editor/asset/subobjects/set", { ...asset, remove: SPAWN, dryRun, add: spots },
      (r) => ({ spots: spots.map(({ x, z }) => ({ x, z })), replaced: r.removed }));
    for (const [index, points] of ways.entries()) {
      await settle();
      // Only the first call clears the old paths, or each would remove the one before.
      await step(nth("path", index), "/editor/asset/subnets/set", { ...asset, net: PATH, remove: index ? undefined : PATH, points, dryRun },
        (r) => ({ segments: r.added?.length, replaced: r.removed }));
    }
  }
  return { prefab, dryRun, complete: true, steps, map, warnings,
    unchecked: unchecked.length ? unchecked : undefined,
    note: dryRun ? "dry run: nothing was changed" : "Saved. Place it with cs2_editor_place_asset and check it with a screenshot." };
}
