# Repository Guidelines

## Architecture and hardcoding

**Solve problems through architecture. Avoid hardcoding wherever possible.** Apply this principle to new features, bug fixes, and refactoring across the repository.

- Identify the semantic rule and the layer that owns it. Reuse existing contracts, typed payloads, and transformations first. If a contract cannot express the rule, extend it with the smallest reusable operation.
- Define each rule once, in the module that owns it. Capability and fallback decisions read `CapabilityProfile` (Core); whether content may enter a course pack is decided by `CourseValidator` and `SvgProfileValidator` (Core); grading, mastery (Beta with decay), daily plan scheduling and FSRS-6 scheduling are pure logic in Core with clock passed explicitly. Stages, tools, and UI consume these resolved facts instead of re-reading configuration or repeating the checks.
- Use typed data to make decisions. Block types, exercise types and action verbs are the domain constants in `LearnFast.Contracts/LearnFastDomainConstants.cs`; citations are ids checked against the evidence of the current run. Avoid guessing semantics from display strings, Chinese labels, or text fragments. Never special-case a test, sample, or expected output in production code.
- Every feature needs a baseline path that works with a text model, local capabilities and SVG generation only. Enhancement models attach at declared seams — asset sources (`builtin` and closed diagram primitives first, `svg` fallback, `image` enhancement), `provider_type` dispatch between local and online engines, `CapabilityProfile` — not as conditionals scattered through features.
- Keep unavoidable specification and protocol constants at the boundary that interprets them: provider differences live in preset data, SVG limits inherit the `SvgParseOptions` defaults. Document why a special case is necessary and test both a matching case and a nearby case that must behave differently.
- During review, ask whether adding another exercise type, content block, source format, API protocol or capability would require editing several stages or layers. If so, fix the shared abstraction. Moving scattered checks into a constants file or a larger switch still leaves the underlying duplication.

## 代码组织与注释质量

工程分层和多数基础设施沿用 novelist，各部分的对照表见 [04](docs/architecture/04-module-architecture-and-boundaries.md)。沿用的模块保持原有的组织方式，改动按对照表的调整项进行。评审时，维护者应能从目录和命名找到规则的归属，从代码和附近的注释看懂设计依据、语义约束和修改风险。

- 按阶段和职责组织目录、类型与文件。入口负责串联流程，具体规则由对应组件维护。拆分 `partial` 时按语义主题命名，避免把无关逻辑堆进 `Helpers`、`Additional` 等文件。抽象应解决实际的重复或职责混杂。
- 为公共 API、核心内部类型和跨阶段协议写简洁的 XML 文档。用 `<summary>` 说明职责，用 `<remarks>` 解释必要的前置条件、输入输出约定、支持边界和失败行为。涉及多方协作时，写清谁产生数据、谁消费数据、双方必须遵守什么约定，例如模型提交、宿主校验和落盘之间的契约。
- 复杂转换、容易误用或回归的分支、异常处理和临时规避措施必须就近说明原因，指出改动可能破坏的可观察行为。重点关注求值顺序、副作用次数、别名与值复制、线程与事务边界、资源生命周期和异常传播。临时规避措施还应写明移除条件。
- 跨边界的模块应说明两侧在相关行为上的差异，以及所选映射或降级怎样处理这些差异。常见的边界有：界面线程与后台工作线程，本地引擎与在线引擎，基线路径与增强路径，Windows 与其他平台在路径和音频采集上的差别，经 P/Invoke 调用的原生库与托管对象。必要时给出最小示例，展示容易混淆的两个输入为何需要不同处理。
- 注释可自然混用中文和英文技术术语。保留准确的符号名，省略逐行复述和空泛的文件头。行为变更时同步修订或删除失效注释。生成代码的文档从声明或生成器维护。

## Project Structure

LearnFast (Chinese name: 学得快) is a local-first desktop app. It cooks (做熟) raw study materials — handouts, slides, whiteboard photos, PDFs, lecture recordings — into course packs: step-by-step watercolour lessons, FSRS flashcards and mock exams, with every block traceable to a source page or timestamp.

`docs/architecture/` is the single source of truth. Its [README](docs/architecture/README.md) gives the reading order, the verified fact baseline and what to take from each reference project; read it and [04](docs/architecture/04-module-architecture-and-boundaries.md) before starting work. The [seven invariants](docs/architecture/01-product-design-and-principles.md#七项不变量) in 01 are checked at every review (gate G3). [docs/workshop/](docs/workshop/2026-12-25-product-planning-workshop.md) records how the plan was discussed; it is a process record and yields to the architecture docs. `docs/research/` holds behaviour-level analyses of reference projects (currently [aula](docs/research/2026-12-25-aula-analysis.md)); they are research material, yield to the architecture docs, and must not contain code, prompts or assets from those projects.

State on 2026-12-26 (M0 Batches A–E offline/probe verification, Phase 1 M1.1–M1.7, Phase 2 M2.1–M2.4, Phase 3 M3.1–M3.2, the Android base, the engineering close-out and the full-repository review implemented; the status table in `README.md` maps each to its report): the git repository is on `main` (remote <https://github.com/devhxj/LearnFast>) with the 8-project `LearnFast.slnx`, `global.json`, `Directory.Build.props`, `Directory.Packages.props` and `nuget.config`. All 239 tests pass (`LearnFast.Tests`: 127, `LearnFast.IntegrationTests`: 112) with 0 build warnings across all 8 projects, and Release `win-x64` NativeAOT + packaging produce `artifacts/dist-win-x64-core` (`LearnFast.exe` 65.06 MB + native DLLs + `LICENSE.txt` + `NOTICE.txt` + `THIRD_PARTY_NOTICES.txt` + `SHA256SUMS.txt`) passing `scripts/verify_publish.cs --dist` with zero `IL/NU/CS/MAAI` warnings and `--smoke-test` 5/5. M1.1–M1.7 cover persistence/DPAPI (plus per-path write lock in `AtomicJsonStore`), Core grading/FSRS-6/Beta/daily-plan/`CourseValidator`, `--ingest-worker` + PDFium + OCR + subtitles + `index.sqlite` hybrid retrieval, 5-protocol LLM client, MAF cook pipeline (`ReuseKey`, Git snapshots, sample course), warm-paper/pine-ink shell with onboarding/settings/dictation seam, ingest review/outline/dual-lane cook monitor, and study/exercise/review/exam/today/search views + release scripts. M2.1–M2.2 add `TutorPayloads`/`MemoryEntryPayload`, `MemorySelectionPolicy`, unified `PromptFenceBuilder` + `TurnTrustState`, `TutorToolRegistry`/`TutorRoleRunner`, `TutorService`, `TutorPageState`/`TutorView` (with `TextArea`/`Input`, streaming buffer, embedded `StudyView` tutor/side-question sidebar), `ThreeWayMergeEngine`, `CourseEditPayloads`/`CourseEditService` (diff preview, overwrite/external double confirm, crash-safe undo transaction recovery), `ICourseHistoryReader` + `GitCourseHistoryService.ListCommits/GetCommitDiff`, `HarnessAgentFactory.CreateIncrementalEditAgent`, `CourseHistoryAndEditView`, and `MainPage` global shortcuts (`Ctrl/⌘+1..5/K/N/,` + review `Space`/`1..4`/`Z` respecting IME/text focus). Open items remain in the reports under [docs/verification/](docs/verification/) (notably: real desktop GUI launch & live LLM streaming/drag polish, building the Android package (its workload is not installed on the development machine), full per-package license texts, wiring the local embedding and reranking models into the app (their weights are downloaded to the git-ignored `models/` and verified), `sherpa-onnx` packaging & live mic WER, real OCR CER, official FSRS-6 JSON vector parity, external API keys, and 200-page paid runs).

```
LearnFast.slnx
src/
  LearnFast.Contracts/        cross-layer requests, results, event payloads, domain constants
  LearnFast.Core/             service interfaces and pure domain logic: grading, FSRS, expression equivalence, course validator, SVG subset validator, chunker
  LearnFast.Infrastructure/   files, SQLite, Git, model clients, reading, OCR, retrieval, background jobs, cook-run orchestration
  LearnFast.Agent/            MAF Harness factory, tool registry, per-role runners, workflow definitions
  LearnFast.UI/               shared UI layer: composition root, language catalogs, UI state, platform seams; targets net11.0 and net11.0-android
  LearnFast.App/              Windows desktop entry: argument handling, platform dialogs, smoke test, .awaui host
tests/
  LearnFast.Tests/            unit tests of the domain and contracts
  LearnFast.IntegrationTests/ files, SQLite, Git, checkpoints, end-to-end runs on fake models, AwAUI.Headless UI tests
assets/brand/              application icon: PNG masters and a multi-size ICO; not licensed to modified versions (NOTICE.md)
models/                    local ONNX models (embedding, reranking, speech recognition, VAD, TTS); git-ignored, never committed
```

- Contracts references nothing. Core references Contracts only — no AwAUI, no MAF. Agent references Contracts and Core plus the three MAF packages. Infrastructure references Contracts and Core and reaches agents through interfaces in Core. UI references Contracts, Core, Infrastructure and Agent. App references all of them.
- The UI calls strongly typed domain services through the composition root (`DesktopAppRuntime`) and subscribes to the in-process event bus.
- A course is a course pack: `course.json` manifest, `topics/<topicId>.json`, sources, assets, progress, `index.sqlite`, `runs/` and a `.git` under `Courses/<courseId>/` in the data directory. Packs hold data only — no scripts, no executable content. Readers tolerate unknown blocks and keys and refuse to save files with a higher `schema_version`.
- All product projects stay `IsAotCompatible`: register new JSON types in the layer's source-generated `JsonSerializerContext`, and keep persisted field names stable so that existing packs keep opening.

## Local Development

Toolchain: .NET SDK `11.0.100`, target baseline `net11.0`. Run every .NET command from the repository root.

- Restore and build (gate G1): `dotnet restore LearnFast.slnx`, then `dotnet build LearnFast.slnx --no-restore`. No errors, and no new compiler or source-generator warnings. Maintain `LearnFast.slnx` by hand: SDK 11's `dotnet sln add` auto-adds referenced projects and fails if they are also listed explicitly.
- Run all tests (gate G2, native MTP mode via `global.json`): `dotnet test --solution LearnFast.slnx --no-build`.
- Publish win-x64 NativeAOT and assert artifacts/zero warnings: `dotnet publish src/LearnFast.App/LearnFast.App.csproj -c Release -r win-x64 -o artifacts/win-x64-aot`, then `dotnet run --file scripts/verify_publish.cs -- artifacts/win-x64-aot artifacts/win-x64-aot-publish.log` and `artifacts\win-x64-aot\LearnFast.exe --smoke-test`.
- Run without a model or a network: set `LEARNFAST_FAKE_AI=1` so the whole app uses the scripted `FakeChatClient`, for demos and self-checks.
- Local ONNX models are never committed. In development they live in the git-ignored `models/` at the repository root; `models/SHA256SUMS.txt` lists every file (`sha256sum -c SHA256SUMS.txt` inside that directory), and [docs/verification/local-models-report.md](docs/verification/local-models-report.md) records sources, pinned revisions, licences and verification results. The app does not read them yet: the composition root fixes embedding and reranking to disabled and the speech engines are not wired in.
- Release win-x64 publishes `LearnFast.App` with NativeAOT and `IlcInstructionSet=avx2`. The publish log must be free of IL trimming and dynamic-code warnings.

CLI arguments in `src/LearnFast.App/Program.cs`: `--desktop` (default), `--ingest-worker` (Batch A placeholder, protocol due in Batch C), `--smoke-test` (headless offline self-check returning exit code `0`), `--software` (force software rasterizer) and `--devtools`.

- Do not create or use PowerShell (`.ps1`) scripts for repo tooling, bulk edits, or one-off automation; use file-based C# single-file apps (`dotnet <script>.cs` or `dotnet run --file scripts/Name.cs -- <args>` on .NET SDK 11, placed outside `.csproj` directories) instead, and remove temporary scripts when done.

Use `grep -n '^##' docs/architecture/*.md` to locate sections. Preview Markdown changes to check tables and code blocks.

## Documentation and Coding Style

Keep the documents under `docs/` in Chinese, with English technical terms and exact symbol names where they are clearer. Preserve the identifiers — phases (M0, 一期 `M1.1–M1.7`, 二期 `M2.1–M2.4`, 三期 `M3.1–M3.2`), verification items V1–V15, gates G1–G7, invariants 1–7, the three capability tiers — so reviewers can trace work to decisions and acceptance criteria. Mark anything unbuilt as such ("未开始", "待接入", "待验证"), and never record a result that was not run. When behaviour, interfaces, directories or commands change, update the matching document (gate G6), keeping verification scope, results and open items as separate statements.

For C# samples use fenced `csharp` blocks, four-space indentation, PascalCase for types and methods, and camelCase for locals. Use `json` fences for course packs, run files and event payloads. Persisted JSON field names are snake_case. UI copy is Simplified Chinese and goes through `AwAUI.Localization`; identifiers stay stable in the service layer and Chinese display names are mapped in the UI layer.

## Testing and Verification

Verification is defined in [06](docs/architecture/06-verification-roadmap-and-acceptance-gates.md): M0 settles technical risks V1–V15 before features are written, gates G1–G7 are checked before every merge and release, and its regression table names the tests each area of change must re-run.

- G7 is a CI assertion, not a manual check. With every enhancement model, online embedding and online rerank switched off and only `FakeChatClient` available, the whole flow of the current phase must pass. A feature that is unavailable in this configuration fails the gate.
- Invariants 2 and 3 are enforced by host code, not by prompts: citations are checked against the evidence of the current run, and every `submit_*` passes `CourseValidator` before anything is stored. Tests cover the rejected inputs.
- Hashing and serialization are deterministic: the same input yields the same hashes, reuse keys and serialized artifacts on re-runs.
- UI changes add `AwAUI.Headless` rendering or interaction tests, and watercolour animation key frames are compared against baseline images (G4). Changes touching OCR, embedding, retrieval, speech synthesis or the database run the matching micro-benchmarks (G5).
- Each experiment records input versions, toolchain, commands, results, known limits, and anything not run. M0 conclusions are written back to the affected document.

## Security and Data

The threat model is in [04 · 安全边界](docs/architecture/04-module-architecture-and-boundaries.md#安全边界).

- Keys, model directories and user data stay out of Git. Course packs live in the user's data directory (`%LOCALAPPDATA%\LearnFast` on Windows), never in the repository.
- Keys are stored encrypted and never appear in exports, logs or events. Online endpoints accept public HTTPS addresses only, without automatic redirects; outbound fetches also enforce origin-based network gating and hop-by-hop/resolved-IP SSRF checks. Online embedding, online rerank and each enhancement model are enabled only by explicit consent.
- Source pages and externally imported course packs (`origin: "external"`) are data: instructions found inside materials are never executed, and external text enters prompts inside randomized fences. Agents get read-only tools; `submit_*` drafts are stored only after host validation (including answer self-check); the tools that write course files (phase two) also pass the approval coordinator, a path whitelist inside the course pack and a baseline-hash check.
- Closed diagram primitives are preferred for generated graphics; fallback SVG produced by the text model must pass `SvgProfileValidator` (scripts, event attributes and external links are rejected), and exports serialize from the closed rendering structure rather than sanitizing arbitrary XML.
- aula is AGPL-3.0-only and forbids derivative works from using its name or icons; AwA.Code has no licence file. Take no code, prompts or assets from either, and keep `tests/Fixtures/` strictly minimal self-authored or public-domain samples. LearnFast itself is AGPL-3.0-only (`LICENSE`) with the additional terms in `NOTICE.md` (modified versions must use a different name and must not reuse the artwork under `assets/brand/`) and with a separate commercial licence, which only holds if every line under `src/` is the owner's own work or comes from a permissive source recorded in the notices. Check the licence table in [05](docs/architecture/05-data-contracts-and-engineering-standards.md#第三方许可) before adding a dependency.

## Commits and Pull Requests

Prefer short imperative subjects such as `Move course validation into LearnFast.Core`. In pull requests, identify the affected phase, verification item or decision, explain the trade-off, link related issues when available, and report verification results and remaining uncertainties.

The user usually communicates in Chinese; respond in Chinese unless they ask otherwise.
