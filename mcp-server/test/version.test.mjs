import test from "node:test";
import assert from "node:assert/strict";
import { readFileSync } from "node:fs";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

const read = (path) => readFileSync(new URL(path, import.meta.url), "utf8");

test("the mod, the package and the running server report the same version", async (t) => {
  const { version } = JSON.parse(read("../package.json"));
  const mod = read("../../CS2MCP.Bridge/CS2MCP.Bridge.csproj").match(/<Version>([^<]+)<\/Version>/)?.[1];
  assert.equal(mod, version, "CS2MCP.Bridge.csproj and mcp-server/package.json differ");

  const client = new Client({ name: "version-test", version: "1.0.0" });
  t.after(() => client.close());
  await client.connect(new StdioClientTransport({
    command: process.execPath,
    args: [fileURLToPath(new URL("../dist/index.js", import.meta.url))],
    stderr: "pipe",
  }));
  assert.equal(client.getServerVersion().version, version);
});
