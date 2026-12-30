import http from "node:http";
import { fileURLToPath } from "node:url";
import { Client } from "@modelcontextprotocol/sdk/client/index.js";
import { StdioClientTransport } from "@modelcontextprotocol/sdk/client/stdio.js";

/** The built MCP server, connected to a stand-in for the game that records every request. */
export async function openBridge(reply = () => ({ zoned: true })) {
  const requests = [];
  const server = http.createServer(async (request, response) => {
    const url = new URL(request.url, "http://localhost");
    let body = "";
    for await (const chunk of request.setEncoding("utf8")) body += chunk;
    // Like the mod: long parameters come as a form.
    if (request.headers["content-type"] === "application/x-www-form-urlencoded") {
      for (const [key, value] of new URLSearchParams(body)) url.searchParams.set(key, value);
    }
    requests.push({ method: request.method, url });
    const answer = reply(url);
    response.writeHead(answer.error ? 400 : 200, { "Content-Type": "application/json" });
    response.end(JSON.stringify(answer));
  });
  await new Promise((resolve, reject) => {
    server.once("error", reject);
    server.listen(0, "127.0.0.1", resolve);
  });
  const client = new Client({ name: "regression-tests", version: "1.0.0" });
  await client.connect(new StdioClientTransport({
    command: process.execPath,
    args: [fileURLToPath(new URL("../dist/index.js", import.meta.url))],
    env: { ...process.env, CS2_BRIDGE_URL: `http://127.0.0.1:${server.address().port}` },
    stderr: "pipe",
  }));
  const close = async () => {
    await client.close();
    await new Promise((resolve) => server.close(resolve));
  };
  return { client, requests, close };
}
