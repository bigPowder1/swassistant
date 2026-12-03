# Product

<!-- impeccable:product-schema 1 -->

## Platform

web

## Users

SolidWorks engineers at large: engineers who keep parametric parts and assemblies in SolidWorks and want an AI that can read, check and drive those models. The developer, a mechanical engineer, is user zero and uses it on real parts and assemblies.

The job is changing and understanding a model without breaking it: knowing which dimensions drive what, keeping design intent written down, and letting an AI help without losing control of the model.

## Product Purpose

SwAssistant sits next to SolidWorks and connects the engineer's own AI to the open model. It reads the model (dimensions, global variables, configurations, features, mates), keeps a parameter sheet of the values that matter with their bounds and rules, shows the model live in 3D, and turns requests made in words into checked changes the engineer can apply.

Success means the engineer changes a model through SwAssistant and it rebuilds as intended, with the design intent visible and the AI's work traceable.

## Positioning

- **Uses your own AI plan.** The engineer's ChatGPT or Claude subscription, with no API key; passwords never pass through SwAssistant.
- **Design intent on paper.** A parameter sheet with named parameters, bounds, plain-word rules and datums replaces the Excel parameter file, and the AI reads and follows it before suggesting anything.
- **Sees the real model.** A live 3D view of the open SolidWorks model, with what the AI is reading and doing shown as it happens.

## Operating Context

- Runs on the engineer's Windows PC beside a running SolidWorks (today the 2026 3DEXPERIENCE R2026x build), as a local web app on localhost. A SolidWorks add-in that hosts the same page in a task pane exists but is not registered yet.
- Chat happens inside SwAssistant through the engineer's signed-in Claude Code or ChatGPT; Claude Desktop or a Claude Code terminal can also drive it as an MCP connector.
- Models live wherever the engineer keeps them (local folders, OneDrive); parameter sheets are stored per model file on the PC.

## Capabilities and Constraints

- AI changes are proposals: each is checked against the sheet's bounds and rules, shown as a card, and applied only when the engineer presses Apply. Applied changes can be undone. SwAssistant never saves the engineer's files; the engineer saves in SolidWorks.
- No API keys, ever, for the engineer or anyone they share the product with. Provider passwords are never collected.
- The server answers only localhost requests carrying the page's session token.
- Parameter sheet: rows linked to a dimension, a global variable, a distance between two datums, or nothing; roles input, derived (formula) or fixed; bounds; rules in plain words with optional checks; Excel/CSV import.
- Terminology: parameter sheet, parameter, rule, datum (fixed or not), proposal / change card, Apply, Undo, "what the AI can see".
- Undecided: whether and how the add-in is distributed and licensed; how other engineers install it.

## Brand Commitments

- Name: SwAssistant.
- `ui_design.md` (repository root) is the binding look-and-feel guide for every screen. The user chose its options for this product: a sidebar with one sheet holding the 3D view beside the panel, a view-cube logo as the single living detail, and light/dark following Windows with a toggle.

## Evidence on Hand

- Real models in use: a fully defined part driven by about 36 global variables, and a multi-body part with many sketches.
- No customers, testimonials, usage numbers, pricing or benchmarks exist yet; none may be invented.

## Product Principles

1. The engineer stays in control: the AI proposes, the engineer applies, and nothing is saved behind their back.
2. Design intent is explicit: bounds, rules and datums are written down where both the engineer and the AI can see them.
3. Show the real model and the real work: what the AI reads, does and changes is visible as it happens.
4. Bring your own AI: work with the subscription the engineer already pays for.
