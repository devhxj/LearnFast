<div align="center">

<img src="assets/brand/learnfast-icon-256.png" alt="LearnFast" width="112" />

# LearnFast · 学得快

<p>Turn handouts, slides, whiteboard photos, and lecture recordings into local course packs ready to study.</p>

<p>
  <a href="https://github.com/devhxj/LearnFast/actions/workflows/linux.yml"><img src="https://github.com/devhxj/LearnFast/actions/workflows/linux.yml/badge.svg" alt="CI" /></a>
  <img src="https://img.shields.io/badge/.NET-11.0%20NativeAOT-4A6B82?style=flat" alt=".NET 11 NativeAOT" />
  <img src="https://img.shields.io/badge/Platform-Linux%20x64-5B7A3B?style=flat" alt="Linux x64" />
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
> **v0.1.0 targets Linux x64.** Try the sample course offline. Configure a text model to generate courses from your materials. Speech and vector search weights are separate downloads. See [Quick Start](#quick-start).

The features below describe `main`. If v0.1.0 flickers or pauses while scrolling, use the [source build](#from-source) for the Linux display fixes. The signed December 27 release is unchanged. See the [development report](docs/verification/linux-development-2026-12-28.md) for the measurements.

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
- **Check columns and handwriting.** Fast OCR detects parallel columns and uses page layout to order the lines. Use document mode to extract tables, formula regions and figures. Check handwritten notes against the original photo.
- **Resume a review.** Once the reader finishes importing materials for a new course, LearnFast saves your corrections, page order and confirmations locally. Choose **Resume review** in the library to return to the page you last selected. Discarding a draft requires confirmation and leaves your original files in place.
- **Structured generation that resumes cleanly.** Orchestrated with Microsoft Agent Framework Harness and Workflows through planning, outline confirmation, separate lesson and exercise writing, independent answer verification, assembly, and finalization. Each step caches progress by content hash so interrupted runs pick up right where they left off, with live progress and spend limits visible throughout.
- **Built-in hybrid search per course.** Each course maintains its own `index.sqlite` combining full-text keyword search (FTS5) and vector search (`sqlite-vec`), merged into a single ranked list (RRF) with an optional reranking stage.

### Learning, Practice, Review, and Exams

- **Watercolor interactive lessons.** Switch smoothly between step-by-step guided study, free browsing, and plain reading. Lessons are built from eight content blocks (headings, prose, formulas, diagrams, function plots, callouts, guess-first prompts, and data-driven watercolor animations) alongside a source-citation sidebar.
- **Eleven exercise types with local grading.** Phase 1 covers single choice, multiple choice, true/false, short answer, numeric, and math expressions. Phase 2 adds ordering, matching, diagram labeling, curve prediction, and open-ended questions, plus reusable question templates that generate fresh numbers from a fixed seed without calling a model. For open-ended questions, compare your work with a reference answer or ask a text model to score each criterion and explain its decision. Exams save unfinished self-assessments and completed scores. All other questions are graded locally, with tiered hints and feedback on common mistakes.
- **Mock exams and past papers.** Each attempt is saved separately. Resume an unfinished exam or a rubric assessment, review your answers alongside explanations and sources, and practice the topics where you lost points.
- **Long-term memory and daily planning.** Flashcards use FSRS-6 scheduling and can fit personal parameters from your own review history. The mistake book brings missed questions back at 1, 3, 7, 16, and 35 days, restarting from day one if you miss one again. Template-driven mock exams, per-topic reports, a cross-course Today plan, global search, and study heatmaps keep daily review organized without manual scheduling.

### Tutor Chat, Course Editing, and Voice

- **Ask questions right where you get stuck.** Open a quick question beside any lesson step or switch to a full tutor conversation (with or without material search). Answers cite source pages, learning memory is kept in three layers, and anything written back to a course or memory requires item-by-item approval.
- **Reversible course edits.** Incremental edits present a clear plan and ask for item-by-item confirmation before saving. You can undo changes cleanly via three-way merge and browse the course's version history at any time.
- **Local dictation and transcription.** Install the speech models, hold `F9` to talk and release to finish. Automatic language detection uses Zipformer for live previews and SenseVoice for a final pass when available. Choose speed over accuracy to skip the second pass. You can also transcribe recordings offline and review the timestamped text.
- **Continuous narration.** Local playback prepares the next passage while you listen and caches the audio. Vision, image generation and online speech each require separate consent.

### Integrations, Exports, and Languages

- **Course materials from Moodle and Canvas.** Linux opens the school site in the system browser. Sign in, download a file and select it for import. LearnFast does not read browser sessions. Study schedules export to `.ics` calendars.
- **Exports and course-pack sharing.** Export Markdown notes, printable exam papers, CSV files, and Anki decks, or share entire courses as `.lfpack` bundles (imported packs are always quarantined as untrusted external data).
- **Four UI languages.** Built-in Simplified Chinese (简体中文), Japanese (日本語), Korean (한국어), and English, following the system locale or switched manually. The Chinese UI displays as「学得快」; other locales use LearnFast.

## Quick Start

Download the Linux x64 archive, checksums and signature from the [GitHub release](https://github.com/devhxj/LearnFast/releases/tag/v0.1.0). The Ubuntu 24.04 build runs without a separate .NET installation. [Verify the signature](docs/verification/linux-0.1.0.md#验证下载包) before extracting it.

```bash
sudo apt install zenity libsecret-1-0 gnome-keyring xdg-utils fonts-noto-cjk alsa-utils ffmpeg
mkdir -p LearnFast-0.1.0
sha256sum -c LearnFast-linux-x64.tar.gz.sha256
tar -xzf LearnFast-linux-x64.tar.gz -C LearnFast-0.1.0
cd LearnFast-0.1.0
sha256sum -c SHA256SUMS.txt
./LearnFast --smoke-test
LEARNFAST_FAKE_AI=1 ./LearnFast
```

Run `./LearnFast` for normal use. File selection uses Zenity. Key storage needs an unlocked Secret Service. Audio capture and playback use `alsa-utils`. Compressed media transcription uses FFmpeg. Configuration defaults to `~/.config/LearnFast`, and data to `~/.local/share/LearnFast`, respecting XDG overrides.

### From Source

Install **.NET SDK 11.0.101**. For NativeAOT publishing, also install `clang` and `zlib1g-dev`.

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
- **Desktop diagnostics** include `--trace-frames` for page changes and `--trace-timings` for frame construction, layout, paint and rasterization. Software rendering reduces background motion by default. After installing local speech models, run `./LearnFast --speech-test` to check the worker.

### NativeAOT Publish and Self-Check

```bash
dotnet publish src/LearnFast.SpeechWorker -c Release -r linux-x64 -o artifacts/linux-x64/speech -warnaserror
dotnet publish src/LearnFast.App -c Release -r linux-x64 -o artifacts/linux-x64 -warnaserror
dotnet run --file scripts/generate_notices.cs -- artifacts/notices-linux.txt linux-x64
dotnet run --file scripts/package_release.cs -- artifacts/linux-x64 artifacts/dist-linux-x64 artifacts/notices-linux.txt
dotnet run --file scripts/verify_publish.cs -- artifacts/dist-linux-x64 --dist
artifacts/dist-linux-x64/speech/LearnFast.SpeechWorker --smoke-test
artifacts/dist-linux-x64/LearnFast --smoke-test
```

## Current Status

On December 28, 2026, all nine projects built on Ubuntu with zero warnings or errors. All 861 tests passed (234 unit and 627 integration). The Linux NativeAOT package includes a separate speech process and seven offline application checks. See the [development report](docs/verification/linux-development-2026-12-28.md), [signed release verification](docs/verification/linux-0.1.0.md) and [G1–G7](docs/architecture/06-verification-roadmap-and-acceptance-gates.md#验收闸门).

Desktop tests covered shortcuts, scrolling and window closure on isolated Wayland, XWayland and X11 displays. Local model checks covered retrieval, narration and 50 recorded utterances each in Mandarin and English. OCR checks used two multicolumn scans and eight handwritten whiteboards in English. Classroom handouts, physical microphones and cameras, human listening tests, school accounts, paid APIs and a paid 200-page course run remain unverified. The reports below describe individual milestones.

### Milestones and Verification Reports

| Phase | Scope | Status | Verification Report |
|---|---|---|---|
| M0 | Technical verification V1–V15 | See Linux verification above | [M0](docs/verification/m0-report.md) |
| Phase 1, M1.1–M1.7 | Import, read check, course generation, study, exercises, review, mock exams, today, search, dictation, settings | Complete | [M1.1/M1.2](docs/verification/m1-1-m1-2-report.md) · [M1.3](docs/verification/m1-3-report.md) · [M1.4](docs/verification/m1-4-report.md) · [M1.5](docs/verification/m1-5-report.md) · [M1.6](docs/verification/m1-6-report.md) · [M1.7](docs/verification/m1-7-report.md) |
| Phase 2, M2.1 | Tutor chat, in-lesson questions, lightweight learning memory | Complete | [M2.1](docs/verification/m2-1-report.md) |
| Phase 2, M2.2 | Incremental course edits, three-way merge undo, version history, multi-line inputs, global shortcuts | Complete | [M2.2](docs/verification/m2-2-report.md) |
| Phase 2, M2.3–M2.4 | Mistake book, study stats, five new exercise types and templates, local read-aloud, offline transcription, enhancers, `.lfpack` sharing | Complete | [M2.3/M2.4](docs/verification/m2-3-m2-4-report.md) |
| UI languages | 简体中文, 日本語, 한국어, English; all UI copy moved into language catalogs | Complete | [Localization](docs/verification/i18n-cjk-en-report.md) · [Catalog audit](docs/verification/m3-1-m3-2-report.md) |
| Phase 3, M3.1–M3.2 | Manual import from Moodle and Canvas via the system browser on Linux, study calendar, note/exam export, CSV and Anki export, FSRS parameter fitting | Complete (real account testing pending) | [M3.1/M3.2](docs/verification/m3-1-m3-2-report.md) |
| Android and responsive layout | Phone, tablet, and desktop adaptive layouts; back stack, swipe review, background autosave; snapshot course history without LibGit2Sharp | Code complete (no Android workload installed, APK unbuilt) | [Android](docs/verification/android-responsive-report.md) |
| CI and release packaging | GitHub Actions CI, AVX2 and no-AVX2 bundles, license manifest with embedded texts, localized diagnostics, native Windows file dialogs | Complete | [Automated checks](docs/verification/automated-completion-report.md) · [Offline hardening](docs/verification/offline-hardening-report.md) |
| Full-repo review and hardening | Unified outbound URL validation, path sandboxing, concurrency and atomic-write fixes, performance work on critical paths | Complete | [Code review](docs/verification/code-review-and-optimization-report.md) |
| Desktop UI and motion | Two illustrated themes, animated backgrounds, watercolor lessons and long document lists | Verified key frames and window scrolling with Intel GPU and software rendering | [UI design](docs/verification/ui-alignment-redesign-report.md) · [Linux measurements](docs/verification/linux-development-2026-12-28.md) |
| Local models | Six model sets downloaded to `models/` and checksum-verified; embedding, reranking, and Silero VAD wired and verified with real weights | Retrieval, VAD and speech connected | [Local models](docs/verification/local-models-report.md) |

## Local Models

On `main`, Settings lets you download models individually or import a local model directory. The installer checks the pinned revision and file hashes. The directory layout below also works for manual installation.

> [!NOTE]
> **Local BGE embedding (`bge-small-zh-v1.5-int8`), BGE reranking (`bge-reranker-base-int8`), and Silero VAD are now wired into the app and Settings UI.** Embedding and reranking stay off by default to preserve the G7 lexical FTS5 baseline, and can be switched on live in Settings whenever the local `models/` weights are present. The `speech/` directory includes a separate `sherpa-onnx` worker for Zipformer, SenseVoice and Kokoro. Place the model folders under `models/` in the data directory.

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
  LearnFast.App/              Desktop entry point, file dialogs and NativeAOT publishing
  LearnFast.SpeechWorker/     Isolated NativeAOT speech recognition and synthesis process
tests/
  LearnFast.Tests/            Domain and contract unit tests
  LearnFast.IntegrationTests/ Files, SQLite, Git, checkpoints, simulated end-to-end flows, and AwAUI.Headless UI tests
scripts/                      Single-file C# scripts (license notices, publish checks, release packaging)
assets/brand/                 App icons (1024 and 256 px PNG, multi-size ICO)
models/                       Local ONNX models (git-ignored)
docs/                         Architecture docs, verification reports, workshop notes, reference analysis
```

Project dependencies stay strictly one-way, moving along `Contracts ← Core ← Agent / Infrastructure ← UI ← App`. `Contracts` references nothing. `Core` references `Contracts` alone, keeping UI and agent frameworks out of business logic. `Agent` adds the three Microsoft Agent Framework packages. `Infrastructure` communicates with agents through interfaces in `Core`. `UI` brings those four layers together, and `App` references all five as the desktop entry point.

| Component | Version | Role | License |
|---|---|---|---|
| .NET SDK | 11.0.101 | Runtime and NativeAOT | Toolchain |
| AwAUI | 0.3.29 | Self-drawn UI, offscreen backend, SVG | MIT |
| AwA.Arc | 0.3.11 | Markdown, Mermaid, formulas | MIT |
| RaTeX | 1.0.0 | Native formula typesetting | MIT |
| Microsoft Agent Framework | 1.29.0 | Harness, Workflows, checkpoints | MIT |
| Sdcb.SimdPaddleOCR | 3.0.0 | Local OCR | Apache-2.0 |
| bblanchon.PDFium.Linux | 162.0.8230 | PDF rendering and text extraction | MIT / BSD-3-Clause |
| Microsoft.Data.Sqlite / sqlite-vec | 11.0.1 / 0.1.7-alpha.2.1 | Indexing and vector search | MIT / Apache-2.0 |
| Microsoft.ML.OnnxRuntime / Tokenizers | 1.32.0 / 3.0.0 | Local embedding and reranking | MIT |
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
