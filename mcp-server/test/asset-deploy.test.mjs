import test from "node:test";
import assert from "node:assert/strict";
import { openBridge } from "./open-bridge.mjs";
import { deployAsset } from "../dist/asset-deploy.js";

const PLAN = { points: [{ x: 1, z: 2 }, { x: 1, z: 18.75 }], edge: "front", length: 16.8, warnings: [], map: ["E"] };
const OPTIONS = {
  folder: "D:/out/Tower", root: "D:/", kind: "apartment", lot: { width: 5, depth: 4 }, properties: { households: 109, xp: 500 },
  entrance: { x: 1, z: 2, facing: 45 }, icon: "D:/out/icon.png", texts: { "en-US": { name: "Tower" } },
};

/** A stand-in for the game's answers; `answers` replaces some of them, functions may throw. */
function game(answers = {}) {
  const calls = [];
  const replies = {
    "/editor/import/check": { ok: true, assetName: "Tower", existing: "none", errors: [] },
    "/editor/import/status": { state: "completed", seconds: 9, errors: [], warnings: [] },
    "/editor/asset/path/plan": PLAN,
    "/editor/asset": { components: [{ name: "BuildingPrefab" }] },
    ...answers,
  };
  let clock = 0;
  return {
    calls,
    run: (options) => deployAsset({ ...OPTIONS, ...options }, async (route, params) => {
      calls.push({ route, params });
      const reply = replies[route] ?? {};
      return typeof reply === "function" ? reply(params) : reply;
    }, async (ms) => { clock += ms; }, () => clock),
    changed: () => calls.filter((c) => (c.route.endsWith("/set") || c.route.startsWith("/build/")) && !c.params.dryRun).map((c) => c.route),
    params: (route) => calls.find((c) => c.route === route)?.params,
  };
}

test("a new building is imported, planned and set up in order", async () => {
  const g = game();
  const result = await g.run({});
  assert.equal(result.complete, true);
  assert.deepEqual(g.calls.map((c) => c.route), [
    "/editor/import/check", "/build/editor/import", "/editor/import/status", "/editor/asset/path/plan", "/editor/asset",
    "/editor/asset/set", "/editor/asset/text/set", "/editor/asset/icon/set", "/editor/asset/subobjects/set", "/editor/asset/subnets/set",
  ]);
  const set = g.params("/editor/asset/set");
  assert.equal(set.makeSignature, true);
  assert.equal(set.changes.zone, "Residential High");
  assert.equal(set.changes.xp, 500);
  assert.equal(set.changes["BuildingPrefab.m_LotDepth"], 4);
  assert.equal(g.params("/build/editor/import").overwrite, undefined);
  assert.deepEqual(g.params("/editor/asset/subobjects/set").add, [{ object: "Pedestrian Spawn Location", x: 1, z: 2, rotation: 45 }]);
  assert.deepEqual(g.params("/editor/asset/subnets/set").points, PLAN.points);
});

test("a known building is updated and not converted again", async () => {
  const g = game({
    "/editor/import/check": { ok: true, assetName: "Tower", existing: "sameSource" },
    "/editor/asset": { components: [{ name: "SignatureBuilding" }] },
  });
  await g.run({});
  assert.equal(g.params("/build/editor/import").overwrite, true);
  assert.equal(g.params("/editor/asset/set").makeSignature, false);
  g.calls.length = 0;
  await g.run({ skipImport: true, entrance: undefined, icon: undefined, texts: undefined });
  assert.deepEqual(g.changed(), ["/editor/asset/set"]);
});

const straight = (params) => ({ ...PLAN, points: [{ x: params.x, z: params.z }, { x: params.x, z: 20 }] });

test("two entrances that leave the lot at the same spot are refused before anything is set", async () => {
  const g = game({ "/editor/asset/path/plan": straight });
  const entrances = [{ x: 1, z: 2 }, { x: 1.5, z: 6 }];
  await assert.rejects(g.run({ entrance: undefined, entrances }), /entrances 1 and 2 .* same spot/);
  assert.equal(g.calls.some((c) => c.route === "/editor/asset/set"), false);
});

test("every entrance gets a spawn point and a path, and the old ones go only once", async () => {
  const g = game({ "/editor/asset/path/plan": straight });
  const entrances = [{ x: 1, z: 2, facing: 180, edge: "nearest" }, { x: 5, z: 6 }, { x: 7, z: 8 }];
  await g.run({ entrance: undefined, entrances });
  assert.deepEqual(g.calls.filter((c) => c.route.endsWith("/path/plan")).map((c) => c.params.edge), ["nearest", undefined, undefined]);
  const spots = g.calls.filter((c) => c.route === "/editor/asset/subobjects/set");
  assert.equal(spots.length, 1);
  assert.deepEqual(spots[0].params.add.map((s) => s.rotation), [180, 0, 0]);
  const nets = g.calls.filter((c) => c.route === "/editor/asset/subnets/set");
  assert.deepEqual(nets.map((c) => c.params.remove), ["Invisible Pedestrian Path", undefined, undefined]);
  await assert.rejects(g.run({ entrances }), /not both/);
});

test("a dry run changes nothing", async () => {
  const fresh = game();
  assert.equal((await fresh.run({ dryRun: true })).complete, false);
  assert.deepEqual(fresh.calls.map((c) => c.route), ["/editor/import/check"]);
  const known = game({ "/editor/import/check": { ok: true, assetName: "Tower", existing: "sameSource" } });
  const result = await known.run({ dryRun: true });
  assert.equal(result.complete, true);
  assert.deepEqual(result.unchecked, ["icon"]);
  assert.deepEqual(known.changed(), []);
});

test("bad input, name clashes and failures stop it and say what is done", async () => {
  let g = game();
  await assert.rejects(g.run({ properties: {} }), /households/);
  assert.equal(g.calls.length, 0);
  g = game({ "/editor/import/check": { ok: false, assetName: "Tower", existing: "nameTaken", errors: [] } });
  await assert.rejects(g.run({}), /already named 'Tower'/);
  await assert.rejects(g.run({ skipImport: true }), /not imported yet/);
  assert.deepEqual(g.changed(), []);
  g = game({ "/editor/import/status": { state: "failed", error: "bad mesh", errors: [] } });
  await assert.rejects(g.run({}), /bad mesh/);
  g = game({ "/editor/import/status": { state: "completed", errors: ["file in use"] } });
  await assert.rejects(g.run({}), /still the old one: file in use/);
  assert.deepEqual(g.changed(), ["/build/editor/import"]);
  g = game({ "/editor/asset/path/plan": () => { throw new Error("inside a wall"); } });
  await assert.rejects(g.run({}), /plan path failed: inside a wall\n\(finished before: import\)/);
  assert.deepEqual(g.changed(), ["/build/editor/import"]);
});

test("a long import is handed back instead of running into the client's time limit", async () => {
  const g = game({ "/editor/import/status": { state: "running" } });
  const result = await g.run({ waitSeconds: 5 });
  assert.equal(result.complete, false);
  assert.match(result.note, /skipImport=true/);
  assert.deepEqual(g.changed(), ["/build/editor/import"]);
});

test("the tool sends its parameters as the bridge expects them", async (t) => {
  const { client, requests, close } = await openBridge((url) => ({
    "/editor/import/check": { ok: true, assetName: "Tower", existing: "sameSource" },
    "/editor/asset/path/plan": PLAN,
    "/editor/asset": { components: [] },
  })[url.pathname] ?? {});
  t.after(close);
  const result = await client.callTool({ name: "cs2_deploy_asset", arguments: { ...OPTIONS, dryRun: true } });
  assert.ok(!result.isError, JSON.stringify(result));
  const plan = requests.find((r) => r.url.pathname === "/editor/asset/path/plan");
  assert.equal(plan.method, "GET");
  assert.equal(plan.url.searchParams.get("lotDepth"), "4");
  const net = requests.find((r) => r.url.pathname === "/editor/asset/subnets/set");
  assert.equal(net.method, "POST");
  assert.equal(net.url.searchParams.get("dryRun"), "true");
  assert.deepEqual(JSON.parse(net.url.searchParams.get("points")), PLAN.points);
});
