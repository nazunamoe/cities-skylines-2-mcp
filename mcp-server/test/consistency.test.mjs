import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync, readdirSync } from "node:fs";
import { openBridge } from "./open-bridge.mjs";

const root = new URL("../../", import.meta.url);
const read = (path) => readFileSync(new URL(path, root), "utf8").replaceAll("\r\n", "\n");

test("every README lists all tools, no others, and their number", async (t) => {
  const { client, close } = await openBridge();
  t.after(close);
  const tools = (await client.listTools()).tools.map((tool) => tool.name).sort();
  const readmes = readdirSync(root).filter((name) => /^README.*\.md$/.test(name));
  assert.equal(readmes.length, 5);
  for (const name of readmes) {
    const text = read(name);
    assert.deepEqual([...new Set(text.match(/cs2_[a-z_]+/g))].sort(), tools, name);
    const count = text.match(/^## .*[(（](\d+)/m)?.[1];
    assert.equal(Number(count), tools.length, `tool count in ${name}`);
  }
});

test("the server and the mod agree on which routes change the game", () => {
  const server = read("mcp-server/src/index.ts").match(/function isMutatingPath[\s\S]*?\n}/)[0];
  const mod = read("CS2MCP.Bridge/HttpBridgeServer.cs").match(/bool IsMutatingPath[\s\S]*?\n {8}}/)[0];
  const routes = (code) => [...new Set(code.match(/"\/[^"]+"/g))].sort();
  assert.ok(routes(mod).length > 10);
  assert.deepEqual(routes(server), routes(mod));
});

test("every route the server uses exists in the mod", () => {
  const used = new Set(
    [...read("mcp-server/src/index.ts").matchAll(/["`](\/(?:[a-z-]+\/)*[a-z-]+)(?=["`?])/g)].map((match) => match[1]),
  );
  const mod = readdirSync(new URL("CS2MCP.Bridge/", root))
    .filter((name) => name.endsWith(".cs"))
    .map((name) => read(`CS2MCP.Bridge/${name}`))
    .join("\n");
  assert.ok(used.size > 80);
  for (const route of used) assert.ok(mod.includes(`"${route}"`), `${route} is not handled by the mod`);
});
