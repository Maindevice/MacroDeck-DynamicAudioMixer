<p align="center"><img src="src/DynamicAudioMixer/Assets/icon.svg" width="88" height="88" alt=""></p>

# Dynamic Audio Mixer

**English** · [Русский](README.ru.md)

Turn a Macro Deck folder into a touch mixer for Windows. Lower the game volume, mute your browser or bring a voice chat back up from your phone. Apps get a slider when they play audio on the default Windows output. You don't need to set up a button for each one.

![Duckov at 64%, Chrome at 76%, Steam muted at 47%, and one empty channel](docs/screenshots/mixer.png)

## Install and open the mixer

You'll need **Windows x64**, **Macro Deck 3.1.2 or later** on the PC and a client that supports custom folder views. The plugin uses the x64 .NET 10 and ASP.NET Core 10 runtimes. If either is missing, see [Microsoft's .NET 10 downloads](https://dotnet.microsoft.com/download/dotnet/10.0).

1. Open [Releases](https://github.com/Maindevice/MacroDeck-DynamicAudioMixer/releases). If a `.macroDeckPlugin` file is attached, download it and open it with Macro Deck. Only confirm an unverified package if you trust its source. You can also [build from source](#build-from-source).
2. On the PC, open **Integrations → Dynamic Audio Mixer**. Optionally customize **Mixer settings**. You can leave the numeric fields blank to keep the defaults.
3. In the deck editor, create a folder and select **Dynamic Audio Mixer** as its [folder view](https://docs.macro-deck.app/ui/views/folder-views/). For an existing folder, use its context menu. The mixer takes over the folder's contents, so a dedicated folder works best.
4. Open the folder on your phone and play something on the PC. The app should appear in the first free channel.

**Can't find a mixer action?** The plugin provides a folder view. Set a button to open that folder if you want a shortcut on your main panel.

## Using the mixer

| Control | What it does |
| --- | --- |
| Vertical slider | Drag up or down from the current level. A tap alone leaves the volume unchanged. By default the mixer applies the level when you release the slider. |
| Speaker and percentage | Tap to mute or unmute the app. Red means muted. The number shows the saved level, so you can see how loud it will be when you unmute. Moving the slider keeps mute in place. |
| App icon and name | Identify the channel. The icon ignores taps. While dragging, the name can show the percentage above your finger. |
| Arrows on the right | Switch pages when there are more channels than fit on one screen. Empty slots stay visible to keep the layout stable. |

**Switching outputs** cancels a drag in progress. Lift your finger and start a new drag to adjust the app on the new output.

**Multiple sessions** with the same process name share a channel, so browser tabs generally share a slider. The display shows the highest session level. Moving the slider sets all sessions to the same level.

## Settings

Open **Mixer settings** on the PC. If an open view still shows the previous layout, close and reopen the folder.

![Mixer settings with four channels per page, a 30-second hold and a 350 ms refresh interval](docs/screenshots/settings.png)

*This example has **Adjust volume while dragging** enabled. The default is off.*

| Setting | Default | Range or behavior |
| --- | --- | --- |
| Channels per page | 4 | 1–12 |
| Keep paused channels visible | 30 s | 0–3600 s. A channel disappears once its sessions are gone. Muted or zero-volume channels can stay available so you can restore them. |
| Refresh interval | 350 ms | 100–10000 ms |
| Adjust volume while dragging | Off | Enable to hear changes before you lift your finger. |
| Show app names | On | Display the process name below the icon. |
| Show percentage in place of the name while dragging | On | Requires app names to be visible. |
| App filter | Empty blocklist | Hide selected apps, show only selected apps, or show all. |

Filters apply to every output and only affect visibility. Both lists are saved separately. Select apps from the list or enter process names such as `ExampleApp; ExamplePlayer.exe`. Names ignore case and the optional `.exe` suffix. Paths and wildcards are unsupported.

For a custom build, edit the slider colors in [mixer.theme.json](src/DynamicAudioMixer/mixer.theme.json) before packaging.

## Troubleshooting

- **An app is missing.** Check the filter and the app's output in the Windows volume mixer. Only apps on the default multimedia output are eligible. Windows system sounds are excluded.
- **A silent utility keeps appearing.** Some utilities keep an audio session active. Add the process to the blocklist to hide it.
- **The folder keeps loading after Wi-Fi reconnects.** This is a known issue in the web app launched from the phone's home screen. Go back one level and reopen the mixer folder.

## Build from source

Install the [.NET 10 SDK](https://dotnet.microsoft.com/download/dotnet/10.0) on Windows x64. Run these commands in PowerShell from the repository root. The test project is a console application.

```powershell
dotnet tool restore
dotnet build .\DynamicAudioMixer.slnx -c Release -m:1 -warnaserror
dotnet run --project .\tests\DynamicAudioMixer.Tests -c Release --no-build
```

To build a local package and check its publication metadata, run the following commands. The [Macro Deck CLI](https://docs.macro-deck.app/cli/build/) writes an unsigned package to `artifacts`. Use an empty output directory for a fresh build.

```powershell
dotnet tool run macrodeck-plugin -- build --source .\src\DynamicAudioMixer --output .\artifacts
$package = Get-ChildItem .\artifacts -Filter '*.macroDeckPlugin' -File
if ($package.Count -ne 1) { throw 'Expected one plugin package.' }
dotnet tool run macrodeck-plugin -- validate --artifact $package.FullName --level Publication
```

CLI 3.1.2 may report `file-not-packaged` for the two JSON files in the project root. The plugin reads `mixer.settings.json` and `mixer.theme.json` next to its DLL. Check that both are in `runtimes/win-x64/` inside the package.

## AI disclosure

OpenAI Codex helped write the code and create the plugin logo and speaker icons. The mixer runs without AI and sends no data to AI services.

## License

[MIT](LICENSE) · [Dependencies and third-party licenses](DEPENDENCIES.md)
