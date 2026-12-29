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
Before distributing binaries, check the published files against this list and include the
applicable license texts, copyright notices and third-party notices with the package.
This inventory is for source review only.

[MIT](https://opensource.org/license/mit) · [Apache License 2.0](https://www.apache.org/licenses/LICENSE-2.0)
