<div align="center">

<img src="design/logo/DreamFlow.svg" width="88" alt="DreamFlow">

# DreamFlow

**Let your characters live their own lives.**

[简体中文](README.md) · English

[**Download v0.2.0 · Windows x64**](https://github.com/inrowhite/DreamFlow/releases/download/v0.2.0/DreamFlow-0.2.0-win-x64.zip)　·　[Quick start](#quick-start)　·　[Release notes](https://github.com/inrowhite/DreamFlow/releases/tag/v0.2.0)　·　[Roadmap](docs/Roadmap.md)

</div>

DreamFlow is a desktop app for fiction writers who want to try out a scene in conversation. Start with a character idea, add a portrait and relationships, then talk one-on-one or bring a cast together across worlds.

**The app interface is in Simplified Chinese.** No API key is needed for manual editing and local simulations. Simulated replies are scripted. To generate new dialogue, connect an online model of your choice.

![A private conversation with Qing Shuang and her portrait](docs/images/private-chat.png)

## Quick start

1. Download the Windows x64 ZIP above, extract **all files** to a new folder, and run `DreamFlow.exe`. The .NET runtime is included. Windows also needs the [Microsoft Edge WebView2 Runtime](https://developer.microsoft.com/microsoft-edge/webview2/).
2. Open **世界** (Worlds), choose **体验『九州仙途』** (Try the sample) and confirm the import. Alternatively, open **角色** (Characters) to create someone from scratch.
3. Enter **听雨阁**. The bridge will be submerged by morning. Three people need a boat to carry medicine and a lantern across the river. Ask **明天谁先过河？** (Who crosses first tomorrow?). Send your line, then choose **模拟回应** and confirm to see local replies. Open a member's card to continue in private.
4. Use the system tray menu to quit completely. Closing the window can leave the app running.

| Worlds and branches | Characters and portraits |
| --- | --- |
| ![World library](docs/images/worlds.png) | ![Character profile](docs/images/character.png) |
| Keep different settings and periods distinct. | Edit a profile, switch appearances and review suggestions before accepting them. |

| Group dialogue | Cross-world conversations |
| --- | --- |
| ![A group responds](docs/images/group.png) | ![Characters from different worlds meet](docs/images/cross-world.png) |
| Invite replies, interrupt, or stop. Delivered messages stay in place. | Reuse an existing character instance or start an independent copy. |

The screenshots above show the Windows v0.1.0 app with fictional data and simulated responses. [More screenshots and steps in Chinese](docs/Getting-Started.md)

## Let characters start a conversation

![Qing Shuang starts a conversation in the sample group using local simulation](docs/images/automatic-local.png)

Give a character a routine and a reason to speak. Select a real-time life branch, set a local simulation budget and a daily background request limit, then open **分支生活 → 作者管理 → 自动互动**. Choose which conversations to include and how often to check them.

Automatic interaction is off by default and uses scripted local simulation only. No online model is called. A character may speak or stay silent. Closing the window keeps the app in the tray. Pause or revoke access at any time. Quitting ends the authorization.

## Data and online models

- **Back up before upgrading.** Use 设置 → 数据与备份, then exit from the tray. The default library is `%LOCALAPPDATA%\DreamFlow`. Opening an older library can migrate it to schema 28. Older versions cannot reopen an upgraded library. Keep a separate pre-upgrade backup. The app does not yet have a full-library restore screen.
- To try a separate library, open PowerShell in the extracted folder and run the following commands. Choose a new absolute directory outside the app folder.

```powershell
$env:DREAMFLOW_DATA = Join-Path $env:LOCALAPPDATA 'DreamFlow.Example'
.\DreamFlow.exe
```

- Use **设置 → 模型供应商** to configure a provider. Enter keys in the native credential dialog. Review the recipient, permitted context and cost before sending. Provider requests may incur charges. Local simulations and online charges use separate ledgers. Check the provider's bill before retrying an interrupted request.
- Protect local files and backups. Credentials, temporary reply fragments and receipt files are excluded from app backups. Never attach your library, API keys or private conversations to an issue.

Online requests require manual approval. See the [roadmap](docs/Roadmap.md) for the writing workspace, long-term memory and story checkpoints.

## Development

On Windows x64, install .NET SDK 10.0.405, Node.js 24, npm 11 and WebView2. Run in PowerShell from the repository root.

```powershell
npm.cmd --prefix Web ci
npm.cmd --prefix Web run build
dotnet restore --locked-mode
dotnet build -c Release --no-restore
. ./example.ps1
dotnet run --project Desktop -c Release --no-build
```

[Build and test guide](docs/Development.md) · [Changelog](CHANGELOG.md) · [Contributing](CONTRIBUTING.md) · [Issues](https://github.com/inrowhite/DreamFlow/issues/new/choose) · [Security](SECURITY.md)

## License

DreamFlow is licensed under the [GNU General Public License, version 3 only](LICENSE) (GPL-3.0-only). See [third-party notices](THIRD-PARTY-NOTICES.md) for dependency licenses.
