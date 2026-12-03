# Contributing

Thanks for helping. Bug reports and ideas: [GitHub Issues](https://github.com/bigPowder1/swassistant/issues)
(in the app: the gear → *Report a problem*).

Code changes:
- Build and layout: [BUILDING.md](BUILDING.md). `dotnet build SwAssistant.sln -c Release` must pass, and no
  SolidWorks interop DLLs may end up in `out/app` (CI checks both).
- Try SolidWorks-facing changes on a test part, never on someone's real model. SwAssistant must never save a
  user's files, and the AI may only propose changes the user applies.
- Don't add personal information (names, emails, home paths), secrets, or files you don't have the right to
  publish, such as SolidWorks models or course material.
- No new network calls, analytics or telemetry without discussing it in an issue first.
- The UI follows the existing look (black, white, one soft panel tone, the Geist font, pill buttons).
