# SPT Check Mods

A .NET 9 console application that validates Single Player Tarkov (SPT) mod compatibility using the Forge API.

<img width="1013" height="314" alt="image" src="https://github.com/user-attachments/assets/00878387-024c-4961-b66f-b977f4e550c0" />

## Features

- **Forge API Integration**: Verifies mods against the official SPT Forge database
- **Version Compatibility**: Checks installed mod versions against SPT version requirements
- **Update Detection**: Identifies mods with available updates and provides download links
- **Bulk Update Pages**: Opens every out-of-date mod's Forge page in your browser from the end-of-run menu
- **Dependency Analysis**: Builds dependency trees, identifies missing dependencies, and detects conflicts
- **Dependency Change Notices**: When an update is available, shows the dependencies it adds or removes, flagging ones you'll need to download or update
- **Installation Checks**: Detects mods installed in the wrong folder and excludes them from the rest of the run
- **Dismissable Update Prompts**: Lets you ignore false-positive "update available" prompts for mods whose files are already current, with an optional shared community list
- **SPT Update Checking**: Notifies you when a new SPT version is available
- **Self-Update Checking**: Notifies you when a newer version of Check Mods is available
- **Saved Forge Results**: Keeps the Forge's answers for 120 minutes and asks whether to use them or fetch fresh ones on the next run
- **Forge Request Limits**: Batches its lookups and paces itself to stay within the Forge's limits of 100 requests a minute and 2,500 a day

## Requirements

- A valid SPT 4.0, 4.1 or 5.0 installation
- The .NET runtime your SPT version already requires (.NET 9 for SPT 4.0, .NET 10 for SPT 4.1 and 5.0)

## Installation

### Option 1: Download Release
Download the archive for your SPT version and system from the [Releases](https://github.com/refringe/spt-check-mods/releases) page, then extract it into the root of your SPT installation directory:

| SPT version | Windows | Linux |
|---|---|---|
| 4.0 and 4.1 | `CheckMods-SPT4-win-x64.zip` | `CheckMods-SPT4-linux-x64.tar.gz` |
| 5.0 | `CheckMods-SPT5-win-x64.zip` | `CheckMods-SPT5-linux-x64.tar.gz` |

Each archive holds the Check Mods executable (`CheckMods-win-x64.exe` or `CheckMods-linux-x64`). Running it from the root of an SPT installation checks the mods in that installation. The SPT 5.0 archives also hold the [Check Mods Export](#check-mods-export-spt-50) mod.

### Option 2: Build from Source
```bash
git clone https://github.com/refringe/spt-check-mods.git
cd spt-check-mods
dotnet build
```

## Usage

If you downloaded the release executable and placed it in your SPT installation directory, run it from there:

```bash
CheckMods-win-x64.exe
```

It checks the mods in the current directory. You can also point it at an SPT installation elsewhere by passing the path:

```bash
CheckMods-win-x64.exe "C:\path\to\spt"
```

If you built from source, use `dotnet run` instead. The `--` passes the path through to the application rather than to the .NET CLI:

```bash
# Run from your SPT installation directory
dotnet run

# Or specify the SPT path as an argument
dotnet run -- /path/to/spt
```

## Check Mods Export (SPT 5.0)

Check Mods normally finds your mods by scanning the mod folders on disk. The Check Mods Export mod records what SPT loaded, so Check Mods can read that list directly:

- **Server mod** (`SPT_Runtime/user/mods/Refringe-CheckModsExport`): writes `server-export.json` with every server mod the SPT server loaded, each time the server starts.
- **Client plugin** (`BepInEx/plugins/CheckModsExport`): writes `client-export.json` with every plugin BepInEx loaded, each time the game starts.

When Check Mods finds an export it shows when it was made and asks whether to use it or make a fresh scan. A side with no export is scanned from disk. Mods installed since SPT last ran are not in the export, so choose a fresh scan after installing or removing mods. Check Mods always makes a fresh scan when it is not run interactively.

It is installed along with Check Mods when you extract an SPT 5.0 release archive into the root of your SPT install. Start the server and the game once afterwards so each writes its export.

### Fika

Check Mods and the export mod work on [Fika](https://github.com/project-fika) installs.

- **Each machine exports its own list.** The server mod writes its export on the machine that runs the SPT server, and the client plugin writes its export on each machine that runs the game.
- **Players:** a player who connects to a remote server has no server mods on their own machine, so Check Mods run there only checks their client plugins.
- **Headless client:** it is a game install like any other. Install the client plugin there and run Check Mods in that install to check its plugins.
- **Fika mod lists:** if your Fika server config lists required or optional client mods, add `com.refringe.checkmods` to the optional list, or Fika will reject players who have the plugin.

To build the export mod from source, run `Exporter/build.ps1` with the .NET 10 SDK installed. It creates `Exporter/CheckModsExport-<version>.zip`, holding both the server mod and the client plugin.

## Configuration

### Local Storage
Check Mods keeps its data under `%APPDATA%\SptCheckMods`:

- **Logs**: `%APPDATA%\SptCheckMods\logs\checkmod.log`
- **Ignored updates**: `%APPDATA%\SptCheckMods\ignored-updates.json`
- **Saved Forge results**: `%APPDATA%\SptCheckMods\forge-cache.json`
- **Forge request history**: `%APPDATA%\SptCheckMods\forge-requests.log`

### Supported Mod Formats
- **Server Mods**: SPT mods with `IModMetadata` in `SPT_Runtime/user/mods` (SPT 4.1 and 5.0), or with `AbstractModMetadata` in `SPT/user/mods` (SPT 4.0)
- **Client Mods**: BepInEx plugins with `BepInPlugin` attribute in `BepInEx/plugins`

## Community Ignore List

Some mods are published to the Forge with a new version number while their files still report the old one, so the
"update available" prompt never clears. Check Mods can pull a shared list of these known false positives from
[`ignored-updates.json`](https://github.com/refringe/spt-check-mods/blob/ignore-list/ignored-updates.json) on the
`ignore-list` branch, which holds only that file.

1. **Suggest**: use the report option inside Check Mods, which opens a pre-filled issue on this repository.
2. **Review**: a workflow checks each entry against the Forge listing and comments with the result. Other new issues
   are also scanned for suggestions that were filed without the form.
3. **Publish**: a maintainer adds the `ignore-approved` label, which adds the valid entries to the list and closes the
   issue.

The workflows need three repository settings: an `ANTHROPIC_API_KEY` secret, a `DISCORD_WEBHOOK_URL` secret, and
optionally an `IGNORE_TRIAGE_MODEL` variable (defaults to `claude-haiku-5-5`).

## Contributing

Please read [CONTRIBUTING.md](CONTRIBUTING.md) for details on our code of conduct and the process for submitting pull requests.

## Security

For security concerns, please review our [Security Policy](SECURITY.md).

## License

This project is licensed under the MIT License - see the [LICENSE](../LICENSE) file for details.
