# /// script
# requires-python = ">=3.11"
# dependencies = ["mcp>=1.23,<2", "fastmcp>=2.14,<4"]
# ///
"""Developer-only interoperability test. No account, network client, or Hammer writes."""
import asyncio
import json
from pathlib import Path
from importlib.metadata import version

from fastmcp import Client
from fastmcp.client.transports import StdioTransport
from mcp import ClientSession, StdioServerParameters
from mcp.client.stdio import stdio_client

ROOT = Path(__file__).resolve().parents[1]
EXE = str(ROOT / "artifacts" / "CLI" / "Tower.Lab.exe")
PROMPT = "Build a 768 by 640 by 320 hall with four pillars, a doorway, interior windows and stairs to a gallery."
LOOP = "Build eight connected rooms in a loop with 160 by 144 doorways, windows and cool lighting."


async def main():
    params = StdioServerParameters(command=EXE, args=["mcp"], cwd=str(ROOT))
    async with stdio_client(params) as (read, write):
        async with ClientSession(read, write) as client:
            hello = await client.initialize()
            tools = await client.list_tools()
            assert {tool.name for tool in tools.tools} == {"plan_room", "submit_room", "inspect_build"}
            preview = await client.call_tool("plan_room", {"prompt": PROMPT})
            data = json.loads(preview.content[0].text)
            assert sum(batch["count"] for batch in data["batches"]) == 28
            assert data["requiresDesktopApproval"] and data["requestId"] is None
            building = await client.call_tool("plan_room", {"prompt": LOOP})
            plan = json.loads(building.content[0].text)
            assert plan["plan"]["Layout"] == "XXX/X-X/XXX"
            assert sum(batch["count"] for batch in plan["batches"]) == 144
            assert (await client.call_tool("plan_room", {"prompt": "layout X-/-X"})).isError
            refusal = await client.call_tool("inspect_build", {"id": "../outside"})
            assert refusal.isError
            print("MCP SDK", version("mcp"), hello.protocolVersion, "preview and refusal passed")
    async with Client(StdioTransport(command=EXE, args=["mcp"], cwd=str(ROOT))) as client:
        submitted = await client.call_tool("submit_room", {"prompt": LOOP})
        data = json.loads(submitted.content[0].text)
        assert data["requiresDesktopApproval"]
        assert data["plan"] == plan["plan"]
        stored = ROOT / ".local" / "inbox" / (data["requestId"] + ".json")
        assert json.loads(stored.read_text()) == data["plan"]
        print("FastMCP", version("fastmcp"), "queued for review", data["requestId"])


if __name__ == "__main__":
    asyncio.run(main())
