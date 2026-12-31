import test from "node:test";
import assert from "node:assert/strict";
import { openBridge as open } from "./open-bridge.mjs";

async function openBridge(t) {
  const bridge = await open();
  t.after(bridge.close);
  return bridge;
}

test("zoning tools validate and forward rectangle, square and overwrite options", async (t) => {
  const { client, requests } = await openBridge(t);
  const rectangle = await client.callTool({ name: "cs2_zone_area", arguments: {
    zone: "Residential Low", x1: 0, z1: 8, x2: 32, z2: 40, overwrite: false,
  } });
  assert.ok(!rectangle.isError, JSON.stringify(rectangle));
  assert.equal(requests[0].method, "POST");
  assert.equal(requests[0].url.searchParams.get("zone"), "Residential Low");
  assert.equal(requests[0].url.searchParams.get("x1"), "0");
  assert.equal(requests[0].url.searchParams.get("z2"), "40");
  assert.equal(requests[0].url.searchParams.get("overwrite"), "false");
  assert.ok(!requests[0].url.searchParams.has("x"));

  const partial = await client.callTool({ name: "cs2_zone_area", arguments: {
    zone: "Residential Low", x: 0, z: 0, x1: 8,
  } });
  assert.equal(partial.isError, true);
  assert.equal(requests.length, 1);

  const missing = await client.callTool({ name: "cs2_zone_area", arguments: { zone: "None" } });
  assert.equal(missing.isError, true);
  assert.equal(requests.length, 1);

  await client.callTool({ name: "cs2_zone_area", arguments: { zone: "None", x: 0, z: 0, radius: 32 } });
  assert.equal(requests[1].url.searchParams.get("radius"), "32");
  assert.equal(requests[1].url.searchParams.get("zone"), "None");
  const tools = await client.listTools();
  const zoning = tools.tools.find((tool) => tool.name === "cs2_zone_area");
  assert.match(zoning.description, /square/);
  assert.ok(!zoning.inputSchema.required.includes("x"));
});

test("PR 4 tools preserve POST mutations, GET diagnostics, encoding and dry runs", async (t) => {
  const { client, requests } = await openBridge(t);
  const call = async (name, args) => {
    const result = await client.callTool({ name, arguments: args });
    assert.ok(!result.isError, JSON.stringify(result));
    return requests.at(-1);
  };
  let request = await call("cs2_resource_tax", { resource: "Minerals", rate: -10 });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("rate"), "-10");
  const count = requests.length;
  const invalid = await client.callTool({ name: "cs2_resource_tax", arguments: { rate: -10 } });
  assert.equal(invalid.isError, true);
  assert.equal(requests.length, count);

  request = await call("cs2_create_route", { type: "airplane", cargo: true,
    stops: [{ index: 1, version: 2 }, { index: 3, version: 4 }], name: "Airport + Cargo" });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("name"), "Airport + Cargo");
  assert.equal(request.url.searchParams.get("stops"), "1:2;3:4");

  request = await call("cs2_connect_road", { prefab: "Small Road", x1: 0, z1: 0, x2: 80, z2: 0, dryRun: true });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("dryRun"), "true");

  request = await call("cs2_build_grid", { x0: 0, z0: 0, x1: 80, z1: 80, dx: 40, dz: 40,
    minor: "Small Road", force: true, dryRun: true });
  assert.equal(request.method, "POST");
  assert.equal(request.url.searchParams.get("dryRun"), "true");
  assert.equal(request.url.searchParams.get("force"), "true");
  assert.equal((await call("cs2_grid_status", {})).method, "GET");
  assert.equal((await call("cs2_tool_status", {})).method, "GET");
  assert.equal((await call("cs2_specialized_area", { list: true })).method, "GET");

  const tools = await client.listTools();
  for (const name of ["cs2_popups", "cs2_wait_simulation", "cs2_zone_area", "cs2_build_grid",
    "cs2_district_detail", "cs2_replace_net", "cs2_specialized_area", "cs2_create_route", "cs2_tool_status"]) {
    assert.ok(tools.tools.some((tool) => tool.name === name), `Missing tool: ${name}`);
  }
});

test("asset import tools validate their options and reach the right routes", async (t) => {
  const { client, requests } = await openBridge(t);
  const call = async (name, args) => {
    const result = await client.callTool({ name, arguments: args });
    assert.ok(!result.isError, JSON.stringify(result));
    return requests.at(-1);
  };
  const folder = "D:/my assets/벤치 + A";
  let request = await call("cs2_check_import", { folder });
  assert.equal(request.method, "GET");
  assert.equal(request.url.pathname, "/editor/import/check");
  assert.equal(request.url.searchParams.get("folder"), folder);
  assert.ok(!request.url.searchParams.has("root"));

  request = await call("cs2_import_asset", { folder, root: "D:/my assets", kind: "prop" });
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/build/editor/import");
  assert.equal(request.url.searchParams.get("root"), "D:/my assets");
  assert.equal(request.url.searchParams.get("kind"), "prop");
  assert.ok(!request.url.searchParams.has("overwrite"));

  request = await call("cs2_import_asset", { folder, template: "Bench 01", overwrite: true });
  assert.equal(request.url.searchParams.get("template"), "Bench 01");
  assert.equal(request.url.searchParams.get("overwrite"), "true");

  const count = requests.length;
  for (const args of [{ folder }, { folder, kind: "prop", template: "Bench 01" }, { folder, kind: "vehicle" }]) {
    assert.equal((await client.callTool({ name: "cs2_import_asset", arguments: args })).isError, true);
  }
  assert.equal(requests.length, count);

  request = await call("cs2_import_status", {});
  assert.equal(request.method, "GET");
  assert.equal(request.url.pathname, "/editor/import/status");
});

test("asset properties read with GET and change with POST", async (t) => {
  const { client, requests } = await openBridge(t);
  const call = (name, args) => client.callTool({ name, arguments: args });
  assert.ok(!(await call("cs2_get_asset_properties", { prefab: "My Tower + Shop" })).isError);
  assert.equal(requests.at(-1).method, "GET");
  assert.equal(requests.at(-1).url.pathname, "/editor/asset");
  assert.equal(requests.at(-1).url.searchParams.get("prefab"), "My Tower + Shop");

  const changes = { households: 120, xp: 0, makes: [], zone: "EU Residential High", "UIObject.m_Icon": null };
  assert.ok(!(await call("cs2_set_asset_properties", { prefab: "Tower", assetId: "ab", changes, dryRun: true })).isError);
  let { method, url } = requests.at(-1);
  assert.equal(method, "POST");
  assert.equal(url.pathname, "/editor/asset/set");
  assert.equal(url.searchParams.get("assetId"), "ab");
  assert.equal(url.searchParams.get("dryRun"), "true");
  assert.deepEqual(JSON.parse(url.searchParams.get("changes")), changes);

  assert.ok(!(await call("cs2_set_asset_properties", { prefab: "Tower", makeSignature: true })).isError);
  ({ url } = requests.at(-1));
  assert.equal(url.searchParams.get("makeSignature"), "true");
  assert.ok(!url.searchParams.has("changes") && !url.searchParams.has("dryRun"));

  const count = requests.length;
  for (const args of [{ prefab: "Tower" }, { prefab: "Tower", changes: {} }, { changes }, { prefab: "Tower", changes: { a: { b: 1 } } }]) {
    assert.equal((await call("cs2_set_asset_properties", args)).isError, true);
  }
  assert.equal(requests.length, count);
});

test("editor time reads with GET and sets with POST", async (t) => {
  const { client, requests } = await openBridge(t);
  const call = (args) => client.callTool({ name: "cs2_editor_time", arguments: args });
  assert.ok(!(await call({})).isError);
  assert.equal(requests.at(-1).method, "GET");
  assert.equal(requests.at(-1).url.pathname, "/editor/time");
  for (const [args, key, value] of [[{ hour: 0 }, "hour", "0"], [{ hour: 18.5 }, "hour", "18.5"], [{ reset: true }, "reset", "true"]]) {
    assert.ok(!(await call(args)).isError);
    assert.equal(requests.at(-1).method, "POST");
    assert.equal(requests.at(-1).url.pathname, "/editor/time/set");
    assert.equal(requests.at(-1).url.searchParams.get(key), value);
  }
  const count = requests.length;
  for (const args of [{ hour: 24 }, { hour: -1 }, { hour: 8, reset: true }]) {
    assert.equal((await call(args)).isError, true);
  }
  assert.equal(requests.length, count);
});

test("editor placement, props, saves and clean screenshots reach the right routes", async (t) => {
  const { client, requests } = await openBridge(t);
  const call = async (name, args) => {
    const result = await client.callTool({ name, arguments: args });
    assert.ok(!result.isError, JSON.stringify(result));
    return requests.at(-1);
  };
  let request = await call("cs2_editor_place_asset", { prefab: "My Bench + Lamp" });
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/build/editor/place");
  assert.equal(request.url.searchParams.get("prefab"), "My Bench + Lamp");
  assert.ok(!request.url.searchParams.has("x"));

  request = await call("cs2_editor_place_asset", { prefab: "Bench", x: 0, z: -8, y: 5, rotation: 90 });
  assert.equal(request.url.searchParams.get("x"), "0");
  assert.equal(request.url.searchParams.get("z"), "-8");
  assert.equal(request.url.searchParams.get("y"), "5");
  assert.equal(request.url.searchParams.get("rotation"), "90");

  const count = requests.length;
  const partial = await client.callTool({ name: "cs2_editor_place_asset", arguments: { prefab: "Bench", x: 0 } });
  assert.equal(partial.isError, true);
  assert.equal(requests.length, count);

  request = await call("cs2_find_prefabs", { category: "prop", query: "bench" });
  assert.equal(request.url.searchParams.get("category"), "prop");
  request = await call("cs2_list_objects", { category: "prop" });
  assert.equal(request.url.searchParams.get("category"), "prop");

  request = await call("cs2_list_mods", {});
  assert.equal(request.method, "GET");
  assert.equal(request.url.pathname, "/game/mods");

  assert.equal((await call("cs2_list_saves", {})).method, "GET");
  request = await call("cs2_load_save", { saveId: "abc" });
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/game/load");
  assert.equal(request.url.searchParams.get("saveId"), "abc");
  assert.equal(request.url.searchParams.has("allowCheats"), false);
  request = await call("cs2_load_save", { saveId: "abc", allowCheats: true });
  assert.equal(request.url.searchParams.get("allowCheats"), "true");

  request = await call("cs2_list_playsets", {});
  assert.equal(request.method, "GET");
  assert.equal(request.url.pathname, "/game/playsets");
  request = await call("cs2_activate_playset", { playset: "Initial playset (Copy)" });
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/game/playsets/set");
  assert.equal(request.url.searchParams.get("playset"), "Initial playset (Copy)");
  request = await call("cs2_add_mods_to_playset", { playset: "testing", modIds: ["1", "22"] });
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/game/playsets/add");
  assert.equal(request.url.searchParams.get("playset"), "testing");
  assert.equal(request.url.searchParams.get("modIds"), "1,22");

  request = await call("cs2_quit_game", {});
  assert.equal(request.method, "POST");
  assert.equal(request.url.pathname, "/game/quit");
  assert.ok(!request.url.searchParams.has("discardUnsaved"));
  request = await call("cs2_quit_game", { discardUnsaved: true });
  assert.equal(request.url.searchParams.get("discardUnsaved"), "true");

  request = await call("cs2_screenshot", { clean: true });
  assert.equal(request.url.searchParams.get("clean"), "true");
});

test("asset sub-objects read with GET and change with POST", async (t) => {
  const { client, requests } = await openBridge(t);
  await client.callTool({ name: "cs2_get_asset_subobjects", arguments: { prefab: "Tower", query: "Spawn" } });
  assert.equal(requests[0].method, "GET");
  assert.equal(requests[0].url.pathname, "/editor/asset/subobjects");

  const add = [{ object: "Pedestrian Spawn Location", x: -4.3, z: -4.3, rotation: 228 }];
  await client.callTool({ name: "cs2_set_asset_subobjects", arguments: { prefab: "Tower", add, dryRun: true } });
  assert.equal(requests[1].method, "POST");
  assert.equal(requests[1].url.pathname, "/editor/asset/subobjects/set");
  assert.deepEqual(JSON.parse(requests[1].url.searchParams.get("add")), add);
  assert.equal(requests[1].url.searchParams.get("dryRun"), "true");

  for (const args of [{ prefab: "Tower" }, { prefab: "Tower", add: [{ object: "X", x: 1 }] }]) {
    assert.equal((await client.callTool({ name: "cs2_set_asset_subobjects", arguments: args })).isError, true);
  }
  assert.equal(requests.length, 2);
});

test("asset paths, icons, packages and uploads", async (t) => {
  const { client, requests } = await openBridge(t);
  const call = (name, args) => client.callTool({ name, arguments: args });
  const points = [{ x: 4, z: 4 }, { x: 5, z: 20 }];
  await call("cs2_get_asset_paths", { prefab: "Tower" });
  await call("cs2_set_asset_path", { prefab: "Tower", net: "Invisible Pedestrian Path", points, dryRun: true });
  await call("cs2_set_asset_icon", { prefab: "Tower", file: "D:/a.png" });
  await call("cs2_build_asset_package", { prefabs: ["Tower"] });
  const upload = { prefabs: ["Tower"], title: "T", shortDescription: "S", longDescription: "단지", preview: "D:/a.png" };
  await call("cs2_upload_assets", upload);
  await call("cs2_publish_status", {});
  await call("cs2_set_mod_visibility", { modId: "1", visibility: "private" });
  await call("cs2_upload_assets", { ...upload, modId: "1", version: "2", changelog: "c" });
  assert.equal("visibility" in JSON.parse(requests[7].url.searchParams.get("options")), false);
  assert.deepEqual(requests.map((r) => `${r.method} ${r.url.pathname}`), [
    "GET /editor/asset/subnets",
    "POST /editor/asset/subnets/set",
    "POST /editor/asset/icon/set",
    "POST /build/editor/package",
    "POST /build/editor/upload",
    "GET /editor/publish/status",
    "POST /build/editor/upload/visibility",
    "POST /build/editor/upload",
  ]);
  assert.deepEqual(JSON.parse(requests[1].url.searchParams.get("points")), points);
  const options = JSON.parse(requests[4].url.searchParams.get("options"));
  assert.equal(options.visibility, "private");
  assert.equal(options.longDescription, "단지");

  for (const [name, args] of [
    ["cs2_set_asset_path", { prefab: "Tower", points }],
    ["cs2_upload_assets", { ...upload, modId: "1" }],
    ["cs2_upload_assets", { ...upload, visibility: "everyone" }],
  ]) {
    assert.equal((await call(name, args)).isError, true);
  }
  assert.equal(requests.length, 8);
});

test("a new city needs a map and never discards an open one unasked", async (t) => {
  const { client, requests } = await openBridge(t);
  await client.callTool({ name: "cs2_list_maps", arguments: {} });
  assert.deepEqual(requests.map((r) => `${r.method} ${r.url.pathname}`), ["GET /game/maps", "GET /game/themes"]);
  const missing = await client.callTool({ name: "cs2_new_game", arguments: { cityName: "Test" } });
  assert.equal(missing.isError, true);
  await client.callTool({ name: "cs2_new_game", arguments: { mapId: "Game/1", cityName: "시험 도시", theme: "European" } });
  assert.equal(requests.length, 3);
  const { method, url } = requests[2];
  assert.equal(`${method} ${url.pathname}`, "POST /game/new");
  assert.equal(url.searchParams.get("cityName"), "시험 도시");
  assert.equal(url.searchParams.get("theme"), "European");
  assert.ok(!url.searchParams.has("discardUnsaved"));
});

test("asset texts keep their characters, also when too long for the request line", async (t) => {
  const { client, requests } = await openBridge(t);
  const set = (texts) => client.callTool({ name: "cs2_set_asset_text", arguments: { prefab: "Tower", texts } });
  const short = { "ko-KR": { name: "전포 타워 & 111+" } };
  const long = { "ko-KR": { description: "한국 아파트 = 100%\n".repeat(200) } };
  await set(short);
  await set(long);
  assert.deepEqual(requests.map((r) => `${r.method} ${r.url.pathname}`), Array(2).fill("POST /editor/asset/text/set"));
  assert.deepEqual(JSON.parse(requests[0].url.searchParams.get("texts")), short);
  assert.deepEqual(JSON.parse(requests[1].url.searchParams.get("texts")), long);
  assert.equal((await set({ "ko-KR": { name: "x".repeat(101) } })).isError, true);
  assert.equal(requests.length, 2);
});
