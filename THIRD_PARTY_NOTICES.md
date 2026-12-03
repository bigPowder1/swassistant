# Third-party notices

SwAssistant includes or uses the following. Their licences apply to those parts.

| Component | Used for | Licence |
|---|---|---|
| [three.js](https://github.com/mrdoob/three.js) r160 (`three.module.js`, `OrbitControls.js`, `CSS2DRenderer.js`) | the 3D view | MIT, Copyright 2010-2023 Three.js Authors |
| [Geist and Geist Mono](https://github.com/vercel/geist-font) fonts | the interface text and the download site (`docs-site/fonts`) | SIL Open Font License 1.1 |
| [Newtonsoft.Json](https://www.newtonsoft.com/json) 13.0.3 | JSON | MIT, Copyright (c) 2007 James Newton-King |
| [Microsoft Edge WebView2 SDK](https://www.nuget.org/packages/Microsoft.Web.WebView2) 1.0.2903.40 | the SolidWorks task pane | Microsoft WebView2 SDK licence (BSD-style), Copyright (C) Microsoft Corporation |

SolidWorks' API is reached through Dassault Systèmes' interop assemblies, which are not included in this
repository or in the installer: the few interface definitions SwAssistant calls are compiled into its own files
(.NET "embedded interop types"), and the API itself comes from the SolidWorks you have installed.

## Trademarks

SwAssistant is an independent project. It is not affiliated with, endorsed by or sponsored by Dassault
Systèmes, Anthropic or OpenAI. SOLIDWORKS is a registered trademark of Dassault Systèmes SolidWorks
Corporation. Claude is a trademark of Anthropic, PBC. ChatGPT is a trademark of OpenAI. Windows and
WebView2 are trademarks of Microsoft Corporation.
