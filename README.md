# BOREALIS <img src="src/Tower.Desktop/Borealis.svg" alt="" width="32" height="32"/>
**MAP INTERFACE** · Windows x64 · Experimental preview

[![Download Build 11](src/Tower.Desktop/Download.svg)](https://github.com/vindexxie/Borealis-Mapping-Interface/releases/download/v11.0.0-preview.2/Borealis-Map-Interface-11-Windows-x64.zip)

Extract the whole ZIP, then open `artifacts/Borealis11/Borealis.exe`. Requires the [.NET 10 Desktop Runtime](https://dotnet.microsoft.com/en-us/download/dotnet/10.0) for Windows x64.

## Screenshots

| Ranger station in Borealis | Starting a new map |
| :---: | :---: |
| ![Borealis chat with a 3D preview of the ranger station and walk results](docs/screenshots/borealis-ranger-station.png) | ![Borealis welcome screen with an empty map grid](docs/screenshots/borealis-new-chat.png) |
| **Ranger station in Garry’s Mod** | **Hilltop sculptures in Garry’s Mod** |
| ![A striped lookout tower and illuminated doorway across a grassy rise](docs/screenshots/ranger-station.jpg) | ![Angular sculptures and a bench on a tiled terrace beside a grassy hill](docs/screenshots/hilltop-sculptures.jpg) |

## About

Borealis Map Interface (formerly Project Tower) is an open-source, AI-powered mapping assistant for Valve’s Hammer Editor, initially targeting Garry’s Mod.

The project aims to make Source Engine mapping more accessible by allowing users to design, construct, modify and troubleshoot maps through natural language, regardless of their technical experience.

From helping experienced mappers with individual tasks to constructing entire playable environments from a simple description, Borealis is being developed to work alongside its users throughout the creative process.

The long-term vision is to enable AI to independently plan, build, inspect, compile, playtest and refine maps while preserving creative control and existing human work.

Borealis is currently in active development. Its capabilities are experimental, and many of its intended features remain under development.

## What’s in Build 11

- Start a map in chat, review the 3D view or floor plan, and revise individual objects.
- Shape terrain, place props, set the sky and lay out a route with turns.
- Compile locally and check a route in single-player Garry’s Mod. Bring the results back into the conversation when you choose.

## Getting started

1. Install the x64 .NET 10 Desktop Runtime on Windows 10 build 19041 or newer. For AI chat, install Codex CLI and make codex.exe available on PATH.
2. Extract the entire ZIP into a writable folder. Open **artifacts → Borealis11 → Borealis.exe**. The build is unsigned.
3. Under **Settings & accounts**, connect ChatGPT. An API key is optional and billed separately. Each online request can share the brief, recent conversation, draft, tool results and test summaries. Usage may incur charges.
4. Try “Build a playable hilltop observatory with a sheltered entrance and a path that bends into the control room.” Review the floor plan. Ask for a change such as “Lower the ridge and soften the lights without moving the building.”
5. **Save revision** keeps your draft locally. **Compile** needs your installed Garry’s Mod folder with stock tools and assets. Stop lets the running stage finish.
6. **Test in GMod** needs PowerShell 7 in its standard Program Files location, Steam and no running game. Confirm the folder and script. The single-player test installs a uniquely named map and temporary Lua probe. For authored walks, leave input idle while Borealis moves the player and records local views. The game stays open. Recompile after reopening if Borealis needs the installation path again.

Draft checks do not guarantee a successful build or walk. Terrain supports gentle hills and flat pads. Routes use cardinal segments at a common base grade. A game result covers only the tested revision and route. Older editor experiments are for disposable documents only.

Keep your artifacts and .local folders private. They may contain conversations, maps, paths and screenshots. No game assets, model weights or accounts are supplied.

## Build from source

Use PowerShell 7 and the .NET 10 SDK. Run `./scripts/Package.ps1` from the project root. It runs the regression suite and publishes the desktop and CLI together. First restore needs access to the Microsoft Windows SDK reference package on NuGet.

## License

[MIT License](LICENSE) · Copyright (c) 2026 Laurent. Third-party runtime components retain their respective licenses.
