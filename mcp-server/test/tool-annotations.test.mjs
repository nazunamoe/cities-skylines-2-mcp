import test from "node:test";
import assert from "node:assert/strict";
import { openBridge } from "./open-bridge.mjs";

const { client, requests, close } = await openBridge();
test.after(close);
const { tools } = await client.listTools();
const byName = new Map(tools.map((tool) => [tool.name, tool.annotations]));

test("every tool says whether it only reads, changes or destroys", () => {
  for (const [name, hints] of byName) {
    assert.equal(typeof hints?.readOnlyHint, "boolean", name);
    assert.equal(typeof hints.openWorldHint, "boolean", name);
    if (!hints.readOnlyHint) assert.equal(typeof hints.destructiveHint, "boolean", name);
  }
  for (const name of ["cs2_demolish", "cs2_load_save", "cs2_quit_game", "cs2_upload_assets", "cs2_set_mod_visibility", "cs2_set_mod_title"]) {
    assert.equal(byName.get(name).destructiveHint, true, name);
  }
});

test("tools marked as read-only send no request that changes the game", async () => {
  // Asks Paradox Mods in a background job of the game, which is started by POST; it changes nothing.
  const exceptions = new Set(["cs2_paradox_mods_info"]);
  const sample = (schema) => schema.enum?.[0] ?? { number: 1, integer: 1, boolean: true, array: [], object: {} }[schema.type] ?? "1";
  for (const tool of tools.filter((t) => t.annotations.readOnlyHint && !exceptions.has(t.name))) {
    const required = tool.inputSchema.required ?? [];
    const args = Object.fromEntries(required.map((key) => [key, sample(tool.inputSchema.properties[key])]));
    if (tool.name === "cs2_wait_simulation") args.maxSeconds = 1;
    const before = requests.length;
    await client.callTool({ name: tool.name, arguments: args });
    const sent = requests.slice(before);
    assert.ok(sent.length > 0, `${tool.name} sent nothing`);
    for (const { method, url } of sent) assert.equal(method, "GET", `${tool.name} ${url.pathname}`);
  }
});
