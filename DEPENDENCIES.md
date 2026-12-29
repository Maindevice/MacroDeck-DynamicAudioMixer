# Dependencies

The mixer is based on the MIT-licensed Macro Deck template. See [LICENSE](LICENSE).
These entries describe the resolved .NET package graph for version 1.0.0 on win-x64.
The build tool and analyzers are development dependencies.

| Package | Version | License reported by NuGet |
| --- | --- | --- |
| MacroDeck.Localization, MacroDeck.Plugin.Hosting, MacroDeck.Plugin.Protocol, MacroDeck.Plugin.Serilog, MacroDeck.Sdk, MacroDeck.Ui, MacroDeck.Ui.Model | 3.1.2 | Apache-2.0 |
| MacroDeck.Plugin.Analyzers (build only) | 3.1.2 | Apache-2.0 |
| NAudio.Core, NAudio.Wasapi | 2.2.1 | MIT |
| System.Drawing.Common, Microsoft.Win32.SystemEvents | 10.0.16 | MIT |
| Serilog | 4.4.0 | Apache-2.0 |
| Serilog.Extensions.Hosting, Serilog.Extensions.Logging | 10.0.0 | Apache-2.0 |

The local CLI is MacroDeck.Plugin.Cli 3.1.2. It is restored separately.

The Windows package includes [third-party notices](src/DynamicAudioMixer/licenses/THIRD-PARTY-NOTICES.txt)
and license texts in its top-level `licenses/` directory. The project's own MIT license
sits next to the plugin DLL. System.Drawing.Common also supplies System.Private.Windows.Core.dll
and System.Private.Windows.GdiPlus.dll. When updating dependencies, check the published
DLLs and refresh the notices for the versions being distributed.

[MIT](https://opensource.org/license/mit) · [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0)
