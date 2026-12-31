import test from "node:test";
import assert from "node:assert/strict";
import { mkdtempSync, rmSync, writeFileSync } from "node:fs";
import os from "node:os";
import path from "node:path";
import { openBridge } from "./open-bridge.mjs";
import { deployAssets } from "../dist/asset-deploy-batch.js";

const entry = (name, more = {}) => ({
  name, options: { folder: `C:/out/${name}`, kind: "apartment", lot: { width: 5, depth: 4 }, properties: { households: 90 } }, ...more,
});

/** A stand-in for the game; every import takes `seconds`. */
function game({ seconds = 5, bad = [], replies = {} } = {}) {
  const calls = [];
  let clock = 0;
  let job = { state: "none" };
  const bridge = async (route, params) => {
    calls.push({ route, params });
    const name = params.folder?.split("/").pop();
    if (replies[route]) return replies[route](params);
    if (route === "/editor/import/check") return { ok: !bad.includes(name), assetName: name, existing: calls.some((c) => c.route === "/build/editor/import" && c.params.folder === params.folder) ? "sameSource" : "none", errors: bad.includes(name) ? ["no model"] : [] };
    if (route === "/build/editor/import") job = { state: "running", assetName: name, end: clock + seconds * 1000 };
    if (route === "/editor/import/status") {
      if (job.state === "running" && clock >= job.end) job = { state: "completed", assetName: job.assetName, seconds, errors: [] };
      return job;
    }
    return { components: [] };
  };
  return {
    calls,
    run: (entries, options = {}) => deployAssets(entries, options, bridge, async (ms) => { clock += ms; }, () => clock),
    imported: () => calls.filter((c) => c.route === "/build/editor/import").map((c) => c.params.folder.split("/").pop()),
    setUp: () => calls.filter((c) => c.route === "/editor/asset/set").map((c) => c.params.prefab),
  };
}

test("one bad asset does not stop the others, and skipped ones stay untouched", async () => {
  const g = game({ bad: ["B"] });
  const result = await g.run([entry("A"), entry("B"), entry("C"), entry("D", { skip: "households unknown" })], { maxSeconds: 600 });
  assert.deepEqual(result.done.map((d) => d.name), ["A", "C"]);
  assert.match(result.failed[0].error, /no model/);
  assert.deepEqual(result.skipped, [{ name: "D", reason: "households unknown" }]);
  assert.equal(result.complete, false);
  assert.equal(result.next, undefined);
  assert.deepEqual(g.imported(), ["A", "C"]);
});

test("following 'next' deploys every asset exactly once, whatever the time limit", async () => {
  for (const seconds of [2, 9, 30]) {
    const g = game({ seconds });
    const entries = ["A", "B", "C", "D"].map((name) => entry(name));
    const done = [];
    let next = {};
    for (let calls = 0; next; calls++) {
      assert.ok(calls < 40, "does not end");
      const result = await g.run(entries, { maxSeconds: 12, ...next });
      assert.deepEqual(result.failed, []);
      done.push(...result.done.map((d) => d.name));
      next = result.next;
    }
    assert.deepEqual(done, ["A", "B", "C", "D"], `${seconds} s`);
    assert.deepEqual(g.imported(), ["A", "B", "C", "D"]);
    assert.deepEqual(g.setUp(), ["A", "B", "C", "D"]);
  }
});

test("an import that failed after the call returned is reported and not set up", async () => {
  const g = game({ replies: { "/editor/import/status": () => ({ state: "completed", assetName: "A", errors: ["file in use"] }) } });
  const result = await g.run([entry("A")], { skipImport: ["A"] });
  assert.match(result.failed[0].error, /file in use/);
  assert.deepEqual(g.setUp(), []);
});

test("without the game it stops at once instead of failing for each asset", async () => {
  const g = game({ replies: { "/editor/import/check": () => { throw new Error("bridge unreachable"); } } });
  const result = await g.run([entry("A"), entry("B")]);
  assert.equal(result.stopped, "bridge unreachable");
  assert.deepEqual(result.next, { only: ["A", "B"] });
  assert.equal(g.calls.length, 1);
});

test("a dry run checks all and changes nothing", async () => {
  const g = game();
  const result = await g.run([entry("A"), entry("B")], { dryRun: true });
  assert.equal(result.complete, true);
  assert.equal(result.done.length, 2);
  assert.deepEqual(g.imported(), []);
  await assert.rejects(g.run([entry("A")], { only: ["X"] }), /not in the list: X/);
});

test("the list file: relative paths, and mistakes are named before anything happens", async (t) => {
  const { client, requests, close } = await openBridge(() => ({ ok: true, assetName: "Tower", existing: "none" }));
  t.after(close);
  const dir = mkdtempSync(path.join(os.tmpdir(), "cs2-list-"));
  t.after(() => rmSync(dir, { recursive: true }));
  const list = path.join(dir, "deploy.json");
  const call = (content) => {
    writeFileSync(list, "\uFEFF" + JSON.stringify(content));
    return client.callTool({ name: "cs2_deploy_assets", arguments: { list, dryRun: true } });
  };
  const tower = { folder: "Tower", kind: "apartment", lot: { width: 5, depth: 4 }, properties: { households: 9 } };
  const good = await call({ root: "..", assets: [tower, { folder: "Gate", skip: "prop" }] });
  assert.ok(!good.isError, good.content[0].text);
  const sent = requests[0].url.searchParams;
  assert.equal(path.resolve(sent.get("folder")), path.join(dir, "Tower"));
  assert.equal(path.resolve(sent.get("root")), path.dirname(dir));

  const before = requests.length;
  const bad = await call({ assets: [tower, tower, { ...tower, folder: "B", lot: undefined }, { ...tower, folder: "C", houseHolds: 1 }] });
  assert.equal(bad.isError, true);
  assert.match(bad.content[0].text, /Tower: listed twice/);
  assert.match(bad.content[0].text, /B: lot Required/);
  assert.match(bad.content[0].text, /C: .*houseHolds/);
  assert.equal(requests.length, before);
});
