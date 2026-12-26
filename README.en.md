<div align="center">

<img src="assets/brand/learnfast-icon-256.png" alt="LearnFast" width="112" />

# LearnFast · 学得快

<p>Turn handouts, slides, whiteboard photos, and lecture recordings into local course packs ready to study.</p>

<p>
  <a href="https://github.com/devhxj/LearnFast/actions/workflows/ci.yml"><img src="https://github.com/devhxj/LearnFast/actions/workflows/ci.yml/badge.svg" alt="CI" /></a>
  <img src="https://img.shields.io/badge/.NET-11.0%20NativeAOT-4A6B82?style=flat" alt=".NET 11 NativeAOT" />
  <img src="https://img.shields.io/badge/Platform-Windows%20x64-5B7A3B?style=flat" alt="Windows x64" />
  <a href="LICENSE"><img src="https://img.shields.io/badge/License-AGPL--3.0--only-C68B2C?style=flat" alt="AGPL-3.0-only" /></a>
</p>

<p><a href="README.md">简体中文</a> · <b>English</b></p>

<p>
  <a href="https://v2.jinrishici.com/one.svg?font-size=16&spacing=2&color=Chocolate"><img src="https://v2.jinrishici.com/one.svg?font-size=16&spacing=2&color=Chocolate" alt="Today's Verse" /></a>
</p>

</div>

---

LearnFast began with a single book. Wanting to properly study Li Bojie's open-source *[AI Agents in Depth](https://github.com/bojieli/ai-agent-book)* (Apache-2.0) highlighted a familiar gap: raw study materials are rarely built for active learning. A PDF never pauses to ask whether you truly followed an explanation, a long lecture recording makes it hard to jump straight to the point you missed, and finishing a chapter still leaves you unsure which ideas actually stuck.

That is what led to this local-first desktop app. You bring in your handouts, slides, whiteboard photos, PDFs, or lecture recordings, check that the local reader extracted them accurately, and let the app organize them into a course pack stored right on your machine. Inside, you get step-by-step interactive lessons with watercolor illustrations, locally graded exercises, FSRS-6 spaced-repetition flashcards, and mock exams. Every explanation and question links back to the exact page or timestamp it came from, while your courses, study progress, and encrypted keys stay local.

From the start, the design followed one clear principle: **every feature must work with nothing more than a standard text model, built-in local capabilities, and local SVG drawing.** Vision models, image generation, and cloud speech are strictly optional upgrades you turn on one by one. Leaving them off may make visuals simpler or reduce automation, yet no feature ever stops working because of it.

> [!NOTE]
> **Early-stage notice (2026-12-26).** M0 technical verification and the main codebase for Phases 1–3 are written, with a clean build and 258 passing automated tests on one development machine (including end-to-end real-weight verification for local BGE embedding, BGE reranking, and Silero VAD). However, live desktop window manual review, real online API keys, `sherpa-onnx` ASR/TTS decoding engines, real LMS accounts, and Android APK builds have not been tested on real hardware yet. See [Current Status](#current-status) for details.

## Interface Preview

Designed around **modern Chinese watermark woodblock prints and serene open-canvas composition**, LearnFast ships two living `AwA.Arc`-animated full-canvas themes — **Warm Paper** (*Birch Sky & Misty Lake*) and **Pine Ink** (*Snowy Night Clocktower*) — where translucent xuan-paper veils and hairline editorial layouts merge organically with the artwork (all screenshots rendered directly via `AwAUI.Headless`):

| Warm Paper · Today Workspace | Pine Ink · Today Workspace |
| :---: | :---: |
| ![Warm Paper Today Workspace](docs/assets/screenshots/today-warm.png) | ![Pine Ink Today Workspace](docs/assets/screenshots/today-pine.png) |
| **Interactive Watercolor Study · Borderless Diagrams & Owl Tutor** | **FSRS-6 Review Plaque · Snowy Night Lantern Glow** |
| ![Watercolor Study View](docs/assets/screenshots/study-warm.png) | ![Pine Ink Review View](docs/assets/screenshots/review-pine.png) |

<details>
<summary>Show adaptive tablet landscape & phone portrait renders</summary>

| Tablet Landscape (1024×768 · Frosted Rail) | Phone Portrait (390×844 · Bottom Bar) |
| :---: | :---: |
| <img src="docs/assets/screenshots/tablet-study-warm.png" alt="Tablet Study View" width="520" /> | <img src="docs/assets/screenshots/phone-today-warm.png" alt="Phone Today View" width="210" /> |

</details>

## What It Does

### From Scattered Files to a Structured Course

- **Review extracted content first.** Imports PDFs (both text layers and scanned pages), PPTX, DOCX, images, subtitles, and plain text inside an isolated reader subprocess. Before course generation begins, a review screen overlays recognition boxes and highlights low-confidence areas so you can fill in LaTeX formulas, add figure captions, reorder or exclude pages, or re-run OCR on a single page. Only confirmed pages are used to build the course.
- **Structured generation that resumes cleanly.** Orchestrated with Microsoft Agent Framework Harness and Workflows through planning, outline confirmation, separate lesson and exercise writing, independent answer verification, assembly, and finalization. Each step caches progress by content hash so interrupted runs pick up right where they left off, with live progress and spend limits visible throughout.
- **Built-in hybrid search per course.** Each course maintains its own `index.sqlite` combining full-text keyword search (FTS5) and vector search (`sqlite-vec`), merged into a single ranked list (RRF) with an optional reranking stage.

### Learning, Practice, Review, and Exams

- **Watercolor interactive lessons.** Switch smoothly between step-by-step guided study, free browsing, and plain reading. Lessons are built from eight content blocks (headings, prose, formulas, diagrams, function plots, callouts, guess-first prompts, and data-driven watercolor animations) alongside a source-citation sidebar.
- **Eleven exercise types with local grading.** Phase 1 covers single choice, multiple choice, true/false, short answer, numeric, and math expressions. Phase 2 adds ordering, matching, diagram labeling, curve prediction, and open-ended questions, plus reusable question templates that generate fresh numbers from a fixed seed without calling a model. Everything except rubric-graded open-ended questions is graded locally, with tiered hints and common-mistake feedback.
- **Long-term memory and daily planning.** Flashcards use FSRS-6 scheduling and can fit personal parameters from your own review history. The mistake book brings missed questions back at 1, 3, 7, 16, and 35 days, restarting from day one if you miss one again. Template-driven mock exams, per-topic reports, a cross-course Today plan, global search, and study heatmaps keep daily review organized without manual scheduling.

### Tutor Chat, Course Editing, and Voice

- **Ask questions right where you get stuck.** Open a quick question beside any lesson step or switch to a full tutor conversation (with or without material search). Answers cite source pages, learning memory is kept in three layers, and anything written back to a course or memory requires item-by-item approval.
- **Reversible course edits.** Incremental edits present a clear plan and ask for item-by-item confirmation before saving. You can undo changes cleanly via three-way merge and browse the course's version history at any time.
- **Voice input, read-aloud, and optional enhancers.** Input boxes include a dictation button backed by course-term correction, alongside cached local read-aloud and offline recording transcription into reviewable pages (speech engines are not wired in yet). Vision, image generation, and cloud speech each require explicit opt-in and fall back to the text-model and local-rendering path when disabled.

### Integrations, Exports, and Languages

- **Read-only LMS sync.** Connects to Moodle and Canvas strictly to fetch course files while blocking every write request such as submitting assignments, answering quizzes, or posting. Study schedules export to `.ics` calendars.
- **Exports and course-pack sharing.** Export Markdown notes, printable exam papers, CSV files, and Anki decks, or share entire courses as `.lfpack` bundles (imported packs are always quarantined as untrusted external data).
- **Four UI languages.** Built-in Simplified Chinese (简体中文), Japanese (日本語), Korean (한국어), and English, following the system locale or switched manually. The Chinese UI displays as「学得快」; other locales use LearnFast.

## Quick Start

Building locally requires **.NET SDK 11.0.100** (exact version pinned in `global.json`) on **Windows x64**.

```bash
git clone https://github.com/devhxj/LearnFast.git
cd LearnFast
dotnet restore LearnFast.slnx
dotnet build LearnFast.slnx --no-restore
dotnet test --solution LearnFast.slnx --no-build
dotnet run --project src/LearnFast.App
```

- **First launch** opens a setup wizard to pick a data folder, configure a text model and dictation settings, and load a built-in sample course.
- **Try it without an API key.** Set `LEARNFAST_FAKE_AI=1` to switch the entire app to a built-in simulated model so you can explore the full flow offline.
- **Useful CLI flags** include `--software` (force software rendering), `--smoke-test` (windowless self-check exiting `0` on pass), and `--ingest-worker` (internal reader subprocess).
- **Default folders** on Windows are `%APPDATA%\LearnFast` for configuration and `%LOCALAPPDATA%\LearnFast` for courses and study data.

### NativeAOT Publish and Self-Check

```bash
dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot
dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log
artifacts/win-x64-aot/LearnFast.exe --smoke-test
```

## Current Status

As of **2026-12-26**, local verification on one development machine passes across all 8 projects with zero warnings and zero errors, 258 passing automated tests (128 unit, 130 integration), baseline regression gate G7 (all enhancement models off, simulated text model only), and real-weight end-to-end tests for local BGE embedding, BGE reranking, and Silero VAD. The latest Release `win-x64` NativeAOT publish (`65.64 MB`) also passes verification with zero IL trimming or dynamic-code warnings and 5/5 on `--smoke-test`.

Every merge and release checks the [seven acceptance gates in 06](docs/architecture/06-verification-roadmap-and-acceptance-gates.md#验收闸门) (G1–G7 covering build, full tests, domain and security, UI, performance, docs, and baseline regression). Several areas have **not yet been verified in real-world use**, laid out clearly below so you can judge whether it fits your needs today.

- **Desktop window and Android builds.** All UI tests so far run on the windowless `AwAUI.Headless` backend, so live desktop rendering, typography, and interaction details still need manual review. The Android workload is not installed on the development machine yet, so the APK has not been built or tested on a device.
- **Live API keys and real LMS accounts.** All five LLM protocols have only been tested for request encoding, safety checks, and simulated responses, with no live paid API calls or real 200-page course-generation time and cost measurements yet. Read-only Moodle and Canvas sync has likewise been tested only against mocked data.
- **Speech engines and real-hardware accuracy.** Local BGE vector embedding, BGE cross-encoder reranking, and Silero VAD are now wired into the composition root and Settings UI and verified end-to-end against real weights (off by default to preserve the G7 lexical baseline). However, `sherpa-onnx` is not yet bundled with the core package, and local read-aloud (Kokoro) and transcription (Zipformer / SenseVoice) are not connected to real decoders yet. Real dictation error rates, speech quality and latency, and OCR accuracy on real handouts and whiteboard photos remain unmeasured.
- **License texts and localization details.** The third-party notice file embeds 14 full license texts while remaining packages carried none in the NuGet cache. Some internal service-layer exception messages are still in Chinese. Switching the UI language now updates the host window title immediately without restarting.

### Milestones and Verification Reports

| Phase | Scope | Status | Verification Report |
|---|---|---|---|
| M0 | Technical verification V1–V15 | Complete (V1 live desktop launch awaits manual check) | [M0](docs/verification/m0-report.md) |
| Phase 1, M1.1–M1.7 | Import, read check, course generation, study, exercises, review, mock exams, today, search, dictation, settings | Complete | [M1.1/M1.2](docs/verification/m1-1-m1-2-report.md) · [M1.3](docs/verification/m1-3-report.md) · [M1.4](docs/verification/m1-4-report.md) · [M1.5](docs/verification/m1-5-report.md) · [M1.6](docs/verification/m1-6-report.md) · [M1.7](docs/verification/m1-7-report.md) |
| Phase 2, M2.1 | Tutor chat, in-lesson questions, lightweight learning memory | Complete | [M2.1](docs/verification/m2-1-report.md) |
| Phase 2, M2.2 | Incremental course edits, three-way merge undo, version history, multi-line inputs, global shortcuts | Complete | [M2.2](docs/verification/m2-2-report.md) |
| Phase 2, M2.3–M2.4 | Mistake book, study stats, five new exercise types and templates, local read-aloud, offline transcription, enhancers, `.lfpack` sharing | Complete | [M2.3/M2.4](docs/verification/m2-3-m2-4-report.md) |
| UI languages | 简体中文, 日本語, 한국어, English; all UI copy moved into language catalogs | Complete | [Localization](docs/verification/i18n-cjk-en-report.md) · [Catalog audit](docs/verification/m3-1-m3-2-report.md) |
| Phase 3, M3.1–M3.2 | Read-only Moodle and Canvas sync, study calendar, note/exam export, CSV and Anki export, FSRS parameter fitting | Complete (real account testing pending) | [M3.1/M3.2](docs/verification/m3-1-m3-2-report.md) |
| Android and responsive layout | Phone, tablet, and desktop adaptive layouts; back stack, swipe review, background autosave; snapshot course history without LibGit2Sharp | Code complete (no Android workload installed, APK unbuilt) | [Android](docs/verification/android-responsive-report.md) |
| CI and release packaging | GitHub Actions CI, AVX2 and no-AVX2 bundles, license manifest with embedded texts, localized diagnostics, native Windows file dialogs | Complete | [Automated checks](docs/verification/automated-completion-report.md) · [Offline hardening](docs/verification/offline-hardening-report.md) |
| Full-repo review and hardening | Unified outbound URL validation, path sandboxing, concurrency and atomic-write fixes, performance work on critical paths | Complete | [Code review](docs/verification/code-review-and-optimization-report.md) |
| Watermark woodblock UI & Arc motion | Dual-theme animated full-canvas art, frameless translucent xuan-paper layouts, original vector illustrations, and `AwA.Arc` spring/ambient motion | Complete (headless renders & live motion verified; live GPU window check pending) | [UI design](docs/verification/ui-alignment-redesign-report.md) |
| Local models | Six model sets downloaded to `models/` and checksum-verified; embedding, reranking, and Silero VAD wired and verified with real weights | Embedding/rerank/VAD wired (off by default for G7); `sherpa-onnx` ASR/TTS pending | [Local models](docs/verification/local-models-report.md) |

## Local Models

> [!NOTE]
> **Local BGE embedding (`bge-small-zh-v1.5-int8`), BGE reranking (`bge-reranker-base-int8`), and Silero VAD are now wired into the app and Settings UI.** Embedding and reranking stay off by default to preserve the G7 lexical FTS5 baseline, and can be switched on live in Settings whenever the local `models/` weights are present. The `sherpa-onnx` runtime and decoders for streaming/offline ASR (Zipformer / SenseVoice) and local read-aloud (Kokoro) are still pending.

Vector embedding, reranking, speech recognition, silence detection, and local read-aloud are designed to run on local ONNX models. These weight files stay out of Git and live under `models/` at the repository root (listed in `.gitignore`), totaling roughly 936 MB. Source repositories, pinned revisions, SHA-256 digests, and standalone test notes are collected in the [local models report](docs/verification/local-models-report.md) (Chinese).

<details>
<summary>Show all 6 local model directories and upstream licenses</summary>

| Directory | Purpose | Upstream License |
|---|---|---|
| `bge-small-zh-v1.5-int8/` | Local vector embedding | Upstream BAAI declares MIT |
| `bge-reranker-base-int8/` | Local reranking | Upstream BAAI declares MIT |
| `sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/` | Dictation (streaming ASR) | Apache-2.0 |
| `sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/` | Full-audio transcription (offline ASR) | FunASR Model License v1.1 (commercial use allowed, attribution required) |
| `silero-vad/` | Voice activity detection | MIT |
| `sherpa-onnx-kokoro-int8-multi-lang-v1_1/` | Local read-aloud | Model and voices Apache-2.0; also bundles `espeak-ng-data/` under GPL-3.0 |

</details>

## Architecture and Tech Stack

```text
LearnFast.slnx
src/
  LearnFast.Contracts/        Shared requests, results, event messages, and domain constants
  LearnFast.Core/             Service interfaces and pure domain logic (grading, FSRS-6, mastery, daily plan, validation, chunking)
  LearnFast.Infrastructure/   Files, SQLite, Git, model clients, document parsing, OCR, search, and course-generation pipeline
  LearnFast.Agent/            MAF Harness factory, tool registry, per-role runners, and workflows
  LearnFast.UI/               Shared UI layer (service wiring, language catalogs, UI state, and platform adapters for desktop and Android)
  LearnFast.App/              Windows desktop entry point (windows, pages, event dispatch, and NativeAOT publish)
tests/
  LearnFast.Tests/            Domain and contract unit tests
  LearnFast.IntegrationTests/ Files, SQLite, Git, checkpoints, simulated end-to-end flows, and AwAUI.Headless UI tests
scripts/                      Single-file C# scripts (license notices, publish checks, release packaging)
assets/brand/                 App icons (1024 and 256 px PNG, multi-size ICO)
models/                       Local ONNX models (git-ignored)
docs/                         Architecture docs, verification reports, workshop notes, reference analysis
```

Project dependencies stay strictly one-way, moving along `Contracts ← Core ← Agent / Infrastructure ← UI ← App`. `Contracts` references nothing. `Core` references `Contracts` alone, keeping UI and agent frameworks out of business logic. `Agent` adds the three Microsoft Agent Framework packages. `Infrastructure` communicates with agents through interfaces in `Core`. `UI` brings those four layers together, and `App` references all five as the Windows desktop entry point.

| Component | Version | Role | License |
|---|---|---|---|
| .NET SDK | 11.0.100 | Runtime and NativeAOT | Toolchain |
| AwAUI | 0.3.20 | Self-drawn UI, offscreen backend, SVG | MIT |
| AwA.Arc | 0.3.9 | Markdown, Mermaid, formulas | MIT |
| RaTeX | 1.0.0 | Native formula typesetting | MIT |
| Microsoft Agent Framework | 1.29.0 | Harness, Workflows, checkpoints | MIT |
| Sdcb.SimdPaddleOCR | 3.0.0 | Local OCR | Apache-2.0 |
| bblanchon.PDFium.Win32 | 162.0.8230 | PDF rendering and text extraction | MIT / BSD-3-Clause |
| Microsoft.Data.Sqlite / sqlite-vec | 11.0.1 / 0.1.7-alpha.2.1 | Indexing and vector search | MIT / Apache-2.0 |
| Microsoft.ML.OnnxRuntime / Tokenizers | 1.32.0 / 2.0.0 | Local embedding and reranking | MIT |
| LibGit2Sharp | 0.32.0 | Course pack version history | MIT |

For the complete dependency list and license notes, see [05 · Third-Party Licenses](docs/architecture/05-data-contracts-and-engineering-standards.md#第三方许可) (Chinese).

## Documentation

Most documents under `docs/` are written in Chinese with English technical terms and exact symbol names.

**Architecture**

- [Architecture docs index](docs/architecture/README.md) (reading order, verified baseline, reference boundaries)
- [01 Product goals and seven invariants](docs/architecture/01-product-design-and-principles.md)
- [02 Feature specification](docs/architecture/02-feature-specification.md)
- [03 User flows and UI](docs/architecture/03-ux-and-watercolor-course.md)
- [04 Module boundaries and runtime](docs/architecture/04-module-architecture-and-boundaries.md)
- [05 Data contracts and engineering standards](docs/architecture/05-data-contracts-and-engineering-standards.md)
- [06 Verification, roadmap, and acceptance gates](docs/architecture/06-verification-roadmap-and-acceptance-gates.md)

**Records and Conventions**

- [Verification reports](docs/verification/) (actual run logs for M0 and each milestone)
- [Product planning workshop](docs/workshop/2026-12-25-product-planning-workshop.md) (how the design evolved)
- [aula analysis](docs/research/2026-12-25-aula-analysis.md) (design, data model, and engineering notes on a comparable app)
- [AGENTS.md](AGENTS.md) (repository guidelines for coding agents)

## Inspiration and Boundaries

- **[aula](https://github.com/luumlabs/aula)** shaped the overall product feel, multi-role course generation workflow, data-driven watercolor animations, and mistake-book spacing (see the [aula analysis](docs/research/2026-12-25-aula-analysis.md)). None of its code, prompts, assets, names, or icons are included here.
- **[novelist](https://github.com/devhxj/novelist)** is another open-source project by the same author. LearnFast carries over its project layering, MAF Harness setup, multi-protocol model client, vector search, event bus, and release verification workflow, without any novel-writing logic.
- **[AwA.Code](https://github.com/AwAUI/AwA.Code)** inspired keeping Git and Markdown in a UI-free core layer; no code was reused.

## License

The source code is released under the [GNU Affero General Public License v3.0](LICENSE) (`AGPL-3.0-only`). You are free to use, modify, and redistribute it, provided distributed copies include complete source code under the same license and network-accessible modified versions make their modified source available to users.

If you plan to integrate it into a closed-source product, or if those open-source terms do not fit your use case, a separate commercial license is available. Feel free to reach out to the author via GitHub [@devhxj](https://github.com/devhxj).

Two additional terms permitted under section 7 of the AGPL also apply. Modified versions must use a different name and icon, and clearly state that they are modified. The full notice is in [NOTICE.md](NOTICE.md). For third-party dependencies, see [05 · Third-Party Licenses](docs/architecture/05-data-contracts-and-engineering-standards.md#第三方许可) (Chinese).
