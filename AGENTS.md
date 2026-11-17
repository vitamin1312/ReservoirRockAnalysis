# Repository Guidelines

## Project Overview

Reservoir-rock image analysis: manage core-sample images and masks, run ONNX segmentation, measure porosity, and export results. The repository includes a web application, notebook-based model training, and a standalone Telegram inference bot.

**Next implementation step:** follow `PLAN.md`. The agreed scope is a launchable specialist utility: Windows-only portable ZIP, SQLite for local/small-group use, existing browser UI, and minimal changes. Do not add an installer, admin UI, auto-updates, or production infrastructure. Minimal scope must preserve every agreed user workflow. The architecture below describes current code, not completed plan changes.

## Architecture & Data Flow

- **Web path:** React/TypeScript UI → Axios `/api/` client → ASP.NET Core controllers → EF Core/SQL Server. Image records reference files stored on disk; uploads/deletes can affect both database state and files.
- **Inference path:** `CoreSampleImagesController` → singleton `INetworkManager`/`NetworkManager` → overlapping image tiles → ONNX inference → reconstructed masks. `PorosityAnalyzer` extracts pore regions for measurements and spreadsheet exports. Preserve preprocessing/inference semaphore limits when changing this path.
- **Hosting/auth:** backend `Program.cs` registers services, JWT authentication, CORS, metadata loading, and static hosting of the built frontend. Frontend API requests attach the stored JWT; HTTP 401 opens the auth modal.
- **Training path:** mask statistics → balanced dataset spreadsheets → offline augmentation → self-supervised/segmentation training and fine-tuning → model artifacts in `resources/`. Notebooks depend on external data and the `BlissLearn` submodule.
- **Bot:** Aiogram polls Telegram and invokes its own ONNX wrapper, not the web API. Its model input/output contract differs from the backend's; do not assume models are interchangeable.

## Key Directories

- `src/CsharpBackend/`: backend solution, application, EF migrations, and `TestBackend` project. Application code is one level deeper in `CsharpBackend/`.
- `src/ReactFrontend/react-frontend/`: active Vite application. The parent `src/ReactFrontend/` also has a dependency manifest and lockfile; it is not the app command directory.
- `src/NeuralNetwork/`: data-preparation/training notebooks and the `BlissLearn` submodule, empty in this checkout.
- `src/TelegramBot/`: independent bot, inference wrapper, and manual inference script.
- `src/metadata/`: shared class/color JSON and mask-statistics spreadsheet. Coordinate class indices, mask colors, model outputs, and porosity calculations when changing these files.

## Development Commands

Backend commands, from repository root; runtime prerequisites are below:

```sh
dotnet build src/CsharpBackend/CsharpBackend.sln
dotnet run --project src/CsharpBackend/CsharpBackend/CsharpBackend.csproj --launch-profile http
dotnet test src/CsharpBackend/TestBackend/TestBackend.csproj
```

Frontend, starting at repository root. Install both manifests: the nested app imports Axios, which is declared only in the parent manifest/lockfile.

```sh
npm --prefix src/ReactFrontend ci
cd src/ReactFrontend/react-frontend
npm ci
npm run dev    # Vite development server
npm run build  # TypeScript build, then Vite build
npm run lint   # ESLint
```

Bot: install `src/TelegramBot/requirements.txt` in an isolated Python environment, provide its configuration/model, then run `(cd src/TelegramBot && python bot.py)` from repository root. ML dependencies are separate in `src/NeuralNetwork/requirements.txt`; there is no reproducible notebook execution command.

## Code Conventions & Common Patterns

- Match surrounding formatting; styles are mixed. Frontend ESLint uses TypeScript recommended rules, React Hooks rules, and React Refresh checks. Avoid unrelated reformatting.
- C# uses PascalCase types/methods, attribute-routed controllers, constructor injection, and repository interfaces. `IImageRepository` is scoped; `INetworkManager` is singleton. Follow existing async `Task`/EF query patterns for I/O and respect service lifetimes.
- React uses functional components, hooks, local state, and prop callbacks. Auth-modal state uses context; JWT and view preferences use `localStorage`. Keep web API calls in `RestAPI/RestAPI.ts`, including shared auth/error interception.
- Error handling is not uniform: frontend API helpers generally log and rethrow; controllers return status responses; the bot catches handler failures and sends a generic message. Check the caller's contract before changing error responses.
- Python handlers are async, but model inference is synchronous. Bot configuration and model initialization happen at import time; importing the module requires runtime assets.

## Important Files

- `src/CsharpBackend/CsharpBackend/Program.cs`: startup, DI, middleware, and frontend hosting.
- `src/CsharpBackend/CsharpBackend/appsettings.json` and `src/CsharpBackend/CsharpBackend/Config/AppConfig.cs`: database connection, model/storage/metadata/frontend paths, tile size, overlap, and concurrency settings.
- Within the backend application: `Controllers/CoreSampleImagesController.cs`, `Repository/ImageRepository.cs`, `NeuralNetwork/NetworkManager.cs`, and `Utils/PorosityAnalyzer.cs` govern image lifecycle, persistence, inference, and measurements.
- `src/ReactFrontend/react-frontend/src/App.tsx` and `src/ReactFrontend/react-frontend/src/RestAPI/RestAPI.ts`: UI routing/auth composition and API integration.
- `src/metadata/porosty_info.json` and `src/metadata/rgb_colors.json`: class definitions and colors. Preserve the existing `porosty_info.json` spelling in paths.
- `.gitmodules`, `data.dvc`, and `.dvc/config`: external training-code/data configuration.

## Runtime/Tooling Preferences

- Backend targets **.NET 8**; no SDK version is pinned by `global.json`. Use **npm** and the checked-in lockfiles for the frontend; no Node version is pinned and no Bun workflow is configured.
- Backend defaults require SQL Server LocalDB and machine-specific Windows paths. Configure `ConnectionStrings:CsharpBackendContext` and `AppConfig` paths before running; startup needs metadata and model files. GPU ONNX and Windows Emgu CV dependencies mean the Linux Dockerfile is not proof of a working Linux runtime.
- The backend HTTP profile uses `localhost:5014`; CORS allows Vite's `localhost:5173`. The frontend uses relative `/api/` URLs; `vite.config.ts` proxies `/api` to `http://localhost:5014` in development. Integrated hosting uses the built frontend directory configured by `PathToWebDist`.
- Python versions are unpinned and requirements are not locked. ML requirements reference the PyTorch CUDA 11.6 wheel index; the bot explicitly uses ONNX CUDA. Bot-local `config.json` is absent and must provide `bot_token` and `path_to_model`; keep credentials out of commits.
- `data/` is DVC-tracked, but no remote is configured; do not assume `dvc pull` works. Models are ignored by Git and have no documented download source. Initialize the training submodule with `git submodule update --init --recursive` before using notebooks that import it.
- Notebooks contain absolute Windows paths and partially commented-out generation steps. Inspect paths, prerequisites, active cells, and overwrite destinations before execution; they write datasets, spreadsheets, metadata, and model artifacts.

## Testing & QA

- `TestBackend` uses xUnit and references Coverlet, but its sole test is an environment-dependent inference workflow: external model/image/configuration, hard-coded Windows paths, output files, and GUI windows. Do not treat it as portable unit-test coverage.
- No frontend or Python automated test suite, CI workflow, or coverage threshold is configured. `src/TelegramBot/test.py` is a manual inference/display script, not a test suite.
- For frontend changes, run lint and build; these are not tests. For image-workflow changes, exercise upload, prediction, mask display/editing, and porosity/export against a configured backend, checking both persisted records and disk outputs.
