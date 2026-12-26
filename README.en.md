<div align="center">

[![Today's Verse](https://v2.jinrishici.com/one.svg?font-size=20&spacing=2&color=Chocolate)](https://v2.jinrishici.com/one.svg?font-size=20&spacing=2&color=Chocolate)

<img src="assets/brand/learnfast-icon-256.png" alt="LearnFast icon" width="128" />

# LearnFast (学得快)

[简体中文](README.md) · **English**

</div>

LearnFast cooks (做熟) raw study materials — handouts, slides, whiteboard photos, PDFs and lecture recordings — into course packs that are ready to study the moment you open them: lessons you can click through, exercises you can answer, flashcards you can drill and mock exams you can sit, with every block traceable to a page or a second of the source.

LearnFast is a local-first desktop app. Courses, progress and keys stay on your machine.

- **Runtime and UI**: C#, .NET 11, AwAUI, AwA.Arc, NativeAOT
- **Agents and orchestration**: Harness and Workflows from Microsoft Agent Framework
- **Local capabilities**: Sdcb.SimdPaddleOCR, local embedding and reranking, voice input, grading, FSRS-6 scheduling
- **Hard constraint**: every feature works with nothing but a text model, local capabilities and SVG generation. Vision, image-generation and online speech models are opt-in enhancements. Without them a feature loses quality or automation, never availability

LearnFast started with a book: its author wanted to study *AI Agents in Depth* by Li Bojie ([open source, Apache-2.0](https://github.com/bojieli/ai-agent-book)), and that is what set the app in motion.

> **Status (2026-12-26)**: M0 technical verification and the code of all three phases (Phase 1 M1.1–M1.7, Phase 2 M2.1–M2.4, Phase 3 M3.1–M3.2) are complete, each with a verification report. The project is still early: the real desktop window, online models, local models once they are wired into the app and a real learning-platform account have not yet been accepted on a real machine, and the Android package has not been built yet. See [Current status](#current-status).

## Current status

| Phase | Scope | Status | Verification report |
|---|---|---|---|
| M0 | Technical verification V1–V15 | Complete. V1 partly passed: the launch of the real desktop window awaits manual confirmation | [M0](docs/verification/m0-report.md) |
| Phase 1, M1.1–M1.7 | Import, read check, cooking, study, exercises, review, mock exams, today, search, voice input, settings | Complete | [M1.1/M1.2](docs/verification/m1-1-m1-2-report.md) · [M1.3](docs/verification/m1-3-report.md) · [M1.4](docs/verification/m1-4-report.md) · [M1.5](docs/verification/m1-5-report.md) · [M1.6](docs/verification/m1-6-report.md) · [M1.7](docs/verification/m1-7-report.md) |
| Phase 2, M2.1 | Tutor chat, side questions, lightweight learning memory | Complete | [M2.1](docs/verification/m2-1-report.md) |
| Phase 2, M2.2 | Incremental course editing, three-way merge undo, course version history, multi-line inputs, global shortcuts | Complete | [M2.2](docs/verification/m2-2-report.md) |
| Phase 2, M2.3–M2.4 | Mistake book, study statistics, five more exercise types and exercise templates, local read-aloud, offline recording transcription, enhancement models, `.lfpack` course pack sharing | Complete | [M2.3/M2.4](docs/verification/m2-3-m2-4-report.md) |
| UI languages | 简体中文, 日本語, 한국어 and English, following the system or switched by hand. All UI copy lives in the language catalogs | Complete | [Localization](docs/verification/i18n-cjk-en-report.md) · [Full externalization](docs/verification/m3-1-m3-2-report.md) |
| Phase 3, M3.1–M3.2 | Read-only Moodle and Canvas integration, study calendar, note and exam-paper export, CSV and Anki export, FSRS parameter fitting | Complete. Testing against a real Moodle or Canvas account is still to do | [M3.1/M3.2](docs/verification/m3-1-m3-2-report.md) |
| Android base and responsive layout | Phone, tablet and desktop layouts from one rule source; back stack, swipe review, automatic saving when the app goes to the background; snapshot-based course history without LibGit2Sharp | Code complete. The Android workload is not installed on the development machine, so the APK has not been built or tested on a device | [Android](docs/verification/android-responsive-report.md) |
| Engineering close-out | GitHub Actions CI, AVX2 and no-AVX2 distribution packages, licence manifest with embedded licence texts, localized diagnostics, native Windows file dialogs | Complete | [Automated close-out](docs/verification/automated-completion-report.md) · [Offline hardening](docs/verification/offline-hardening-report.md) |
| Full-repository review and optimization | One address check for all outbound requests, path sandboxing, concurrency and atomic-write fixes, performance work on hot paths | Complete | [Code review](docs/verification/code-review-and-optimization-report.md) |
| Local models | Six kinds of model downloaded to `models/` and verified file by file; the embedding model passes with its real weights | Models ready, not wired into the app yet | [Local models](docs/verification/local-models-report.md) |

**Verified (2026-12-26, on one machine; figures come from the reports above)**

- Build: 8 projects, 0 warnings, 0 errors
- Tests: 239 passed (127 unit, 112 integration)
- Baseline regression G7: its automated tests pass as part of the full test run. The configuration switches off every enhancement model and offers only the simulated text model
- Most recent run (code review report): Release win-x64 NativeAOT publish passed verification, without IL trimming or dynamic-code warnings, `--smoke-test` 5/5

**Not verified yet**

- Launch and interaction of the real desktop window. UI acceptance so far is entirely under `AwAUI.Headless`
- API keys of real online providers. The five protocols are verified only for encoding, blocking and simulated models
- Local models end to end once they are wired into the app. The weights are downloaded and verified on their own, but embedding and reranking are switched off in code and the speech engines are not wired in
- Character error rate of local speech recognition on real dictation. The recognition engine is not shipped with the core package yet
- Local read-aloud and recording transcription have not been run with real models; audio quality and latency are unmeasured
- OCR accuracy on real handouts and whiteboard photos
- Bit-for-bit parity with the official FSRS-6 JSON test vectors
- Cooking time and cost of a 200-page real handout
- Full licence texts for some runtime packages. The manifest embeds 14 texts; the other packages carry none in the NuGet cache
- Building and testing the Android package. The Android workload is not installed on the development machine
- A real Moodle or Canvas account. The read-only integration is tested only against simulated data
- Error and diagnostic messages from the service layer are still Chinese. After switching the UI language, the window title follows only after a restart

## Quick start

Requires .NET SDK 11.0.100 (pinned by `global.json`, no roll-forward) and Windows x64.

```bash
git clone https://github.com/devhxj/LearnFast.git
cd LearnFast
dotnet restore LearnFast.slnx
dotnet build LearnFast.slnx --no-restore
dotnet test --solution LearnFast.slnx --no-build
dotnet run --project src/LearnFast.App
```

- The first launch opens a wizard: data directory, text model, dictation setup, sample course
- Without a model key, set `LEARNFAST_FAKE_AI=1` and the whole app switches to a scripted simulated model
- Command-line arguments: `--software` forces the software renderer, `--smoke-test` runs a windowless self-check (exit code 0 on success), `--ingest-worker` is the reader subprocess
- The default configuration directory is `%APPDATA%\LearnFast` and the default data directory is `%LOCALAPPDATA%\LearnFast`

NativeAOT publish and self-check:

```bash
dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot
dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log
artifacts/win-x64-aot/LearnFast.exe --smoke-test
```

## Local models

Vector embedding, reranking, speech recognition, silence detection and read-aloud synthesis all use local ONNX models. They are not committed: in development they live in `models/` at the repository root (already in `.gitignore`), about 936 MB in total.

| Directory | Used for | Upstream licence |
|---|---|---|
| `bge-small-zh-v1.5-int8/` | local vector embedding | upstream BAAI declares MIT |
| `bge-reranker-base-int8/` | local reranking | upstream BAAI declares MIT |
| `sherpa-onnx-streaming-zipformer-bilingual-zh-en-2023-02-20/` | dictation, streaming recognition | Apache-2.0 |
| `sherpa-onnx-sense-voice-zh-en-ja-ko-yue-2024-07-17/` | transcription of recordings, non-streaming recognition | FunASR model licence v1.1: commercial use allowed, attribution required |
| `silero-vad/` | silence detection | MIT |
| `sherpa-onnx-kokoro-int8-multi-lang-v1_1/` | local read-aloud | model and voices Apache-2.0; also contains `espeak-ng-data/` under GPL-3.0 |

Source repositories, pinned revisions, the SHA-256 of every file and the verification results are in the [local models report](docs/verification/local-models-report.md) (Chinese).

**The app does not read these models yet.** Embedding and reranking are switched off in the composition root, and the speech engines and the `sherpa-onnx` runtime are not wired in. Downloading the models does not change what the app does today: retrieval is lexical only for now.

## Features

| Area | What exists | Phase |
|---|---|---|
| Import and reading | PDF (text layer and scanned pages), PPTX, DOCX, images, subtitles, plain text. Reading runs in a separate subprocess | Phase 1 |
| Read check | Page images overlaid with recognition boxes, low-confidence outlines, LaTeX for formulas, captions, page reordering, exclusion, re-recognition. Only confirmed pages enter cooking | Phase 1 |
| Retrieval | One `index.sqlite` per course. Lexical (FTS5) and vector (sqlite-vec) search fused by reciprocal rank fusion, with optional reranking | Phase 1 |
| Cooking | Planning, outline confirmation, writing (lessons and exercises split), question review and refereeing, assembly, finalisation. Resumes by content hash, with a budget ledger and a cook monitor | Phase 1 |
| Watercolour lessons | Three ways to study: step by step, free browsing, plain reading. Eight block types: heading, text, formula, diagram, function plot, callout, ask (guess first), watercolour animation. Citation sidebar | Phase 1 |
| Exercises and grading | Six Phase 1 exercise types: single choice, multiple choice, true/false, short answer, numeric, expression. Graded locally, with graded hints and common-mistake diagnosis | Phase 1 |
| Flashcards and mock exams | FSRS-6 scheduling. Mock exams draw questions from a template and produce a scored report by topic | Phase 1 |
| Today and search | A cross-course plan for today. Global search | Phase 1 |
| Voice input | A dictation button beside every input box, with hot-word correction for terms. Recognition engine not wired in yet | Phase 1 |
| Tutor chat | Tool mode, no-tool mode, ephemeral side questions. Answers carry citations. Three layers of learning memory. Every write is approved item by item | Phase 2, M2.1 |
| Incremental course editing | Plans, item-by-item approval, three-way merge undo, browsing course version history | Phase 2, M2.2 |
| Mistake book and statistics | Mistakes come back after 1, 3, 7, 16 and 35 days and restart from day one when missed again. Study time, streak days, accuracy, mastery by topic and a heatmap | Phase 2, M2.3 |
| More exercise types | Ordering, matching, diagram labelling, curve prediction and open-ended questions on top of the six Phase 1 types. Parameterised exercise templates generate questions from a fixed seed without a model | Phase 2, M2.3 |
| Read-aloud and transcription | Local read-aloud with a cache. Recordings are transcribed offline into source pages awaiting confirmation | Phase 2, M2.4 |
| Enhancement models and sharing | Vision, image generation and online speech are each opt-in; without them the baseline path is used. `.lfpack` course pack import and export; imported content is always treated as external material | Phase 2, M2.4 |
| UI languages | 简体中文, 日本語, 한국어 and English, following the system or switched by hand. The Chinese UI is named 学得快; the others use LearnFast | Phase 2 |
| Learning platforms and calendar | Read-only Moodle and Canvas integration: files are fetched, writes such as submitting, answering and posting are blocked. The study calendar exports to `.ics` | Phase 3, M3.1 |
| Export and parameter fitting | Export course notes, printable exam papers, CSV and Anki decks. Fit FSRS-6 parameters to your own review history | Phase 3, M3.2 |

## Project structure

```
LearnFast.slnx
src/
  LearnFast.Contracts/        cross-layer requests, results, event payloads, domain constants
  LearnFast.Core/             service interfaces and pure domain logic: grading, FSRS-6, mastery, daily plan, course validation, chunking
  LearnFast.Infrastructure/   files, SQLite, Git, model clients, reading, OCR, retrieval, cook orchestration
  LearnFast.Agent/            MAF Harness factory, tool registry, per-role runners, workflows
  LearnFast.UI/               shared UI layer: composition root, language catalogs, UI state, platform seams, used by desktop and Android
  LearnFast.App/              Windows desktop entry: windows, pages, event dispatch, NativeAOT publish
tests/
  LearnFast.Tests/            unit tests of the domain and contracts
  LearnFast.IntegrationTests/ files, SQLite, Git, checkpoints, end-to-end runs on simulated models, AwAUI.Headless UI tests
scripts/                      single-file C#: licence manifest, publish verification, release packaging
assets/brand/                 application icon: 1024 and 256 pixel PNG, multi-size ICO
models/                       local ONNX models, not committed
docs/                         architecture docs, verification reports, workshop record, reference-project analysis
```

Reference rules: Contracts references nothing. Core references Contracts only, never AwAUI or MAF. Agent references Contracts, Core and the three MAF packages. Infrastructure references Contracts and Core, and reaches agents through interfaces in Core. UI references the four projects above it. App references all five.

## Tech stack

| Component | Version | Used for | Licence |
|---|---|---|---|
| .NET SDK | 11.0.100 | runtime and NativeAOT | — |
| AwAUI | 0.3.20 | self-drawn UI, offscreen backend, SVG | MIT |
| AwA.Arc | 0.3.9 | Markdown, Mermaid, formulas | MIT |
| RaTeX | 1.0.0 | native library for formula typesetting | MIT |
| Microsoft Agent Framework | 1.29.0 | Harness, Workflows, checkpoints | MIT |
| Sdcb.SimdPaddleOCR | 3.0.0 | local OCR | Apache-2.0 |
| bblanchon.PDFium.Win32 | 162.0.8230 | PDF rendering and text layer | MIT / BSD-3-Clause |
| Microsoft.Data.Sqlite, sqlite-vec | 11.0.1, 0.1.7-alpha.2.1 | index and vectors | MIT, Apache-2.0 |
| Microsoft.ML.OnnxRuntime, Microsoft.ML.Tokenizers | 1.32.0, 2.0.0 | local embedding and reranking | MIT |
| LibGit2Sharp | 0.32.0 | course pack version history | MIT |

The full dependency list and licence caveats are in [05 · 第三方许可](docs/architecture/05-data-contracts-and-engineering-standards.md#第三方许可) (Chinese).

## Documentation

The documents are written in Chinese, with English technical terms and exact symbol names.

- [Architecture docs](docs/architecture/README.md): reading order, fact baseline, what to take from each reference project
- [01 Product goals and seven invariants](docs/architecture/01-product-design-and-principles.md)
- [02 Feature specification](docs/architecture/02-feature-specification.md)
- [03 User flows and UI](docs/architecture/03-ux-and-watercolor-course.md)
- [04 Module boundaries and runtime](docs/architecture/04-module-architecture-and-boundaries.md)
- [05 Data contracts and engineering standards](docs/architecture/05-data-contracts-and-engineering-standards.md)
- [06 Verification, roadmap and acceptance gates](docs/architecture/06-verification-roadmap-and-acceptance-gates.md)
- [Verification reports](docs/verification/): what was actually run for M0 and each milestone
- [Product planning workshop](docs/workshop/2026-12-25-product-planning-workshop.md): how the plan was discussed
- [aula analysis](docs/research/2026-12-25-aula-analysis.md): the design, data model and engineering practice of a comparable product
- [AGENTS.md](AGENTS.md): repository conventions for coding agents

## Verification

Before every merge and release, work passes the [seven gates in 06](docs/architecture/06-verification-roadmap-and-acceptance-gates.md#验收闸门): build, full tests, business and security, UI, performance, docs, baseline regression. Baseline regression is a hard constraint: with every enhancement model and online vector service switched off and only the simulated text model available, every feature of the current phase must be usable.

## Licence

The source code is licensed under the [GNU Affero General Public License v3.0](LICENSE) (AGPL-3.0-only): anyone may use, modify and redistribute it, but distributed copies must come with their complete source code under the same licence, and if you modify it and let users interact with it over a network, you must offer those users the source of your version.

If those obligations do not fit your use, for example inside a closed-source product, a separate commercial licence is available. Contact the author through GitHub [@devhxj](https://github.com/devhxj).

Two additional terms permitted by section 7 of the AGPL also apply: a modified version must use a different name and a different icon, and must say that it is modified. See [NOTICE.md](NOTICE.md).

For third-party licences see [05 · 第三方许可](docs/architecture/05-data-contracts-and-engineering-standards.md#第三方许可) (Chinese).

## Reference projects

| Project | What is taken | What is not |
|---|---|---|
| [aula](https://github.com/luumlabs/aula) | Product shape, the division of roles in cooking, the data-driven design of the watercolour animations, the spacing for bringing mistakes back. See the [aula analysis](docs/research/2026-12-25-aula-analysis.md) | Code, prompts, assets, name and icons |
| [novelist](https://github.com/devhxj/novelist) | Layering, use of the MAF Harness, multi-protocol model clients, embedding and reranking, event bus, acceptance and release process | Novel-writing logic |
| [AwA.Code](https://github.com/AwAUI/AwA.Code) | The idea of keeping Git and Markdown in a core layer that does not depend on the UI | Code |
